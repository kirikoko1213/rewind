package main

import (
	"bytes"
	"context"
	"crypto/sha256"
	"crypto/subtle"
	"database/sql"
	"embed"
	"encoding/hex"
	"errors"
	"image"
	_ "image/jpeg"
	_ "image/png"
	"io"
	"log"
	"mime/multipart"
	"net"
	"net/http"
	"net/url"
	"strconv"
	"strings"
	"time"
	"unicode/utf8"

	"github.com/aliyun/alibabacloud-oss-go-sdk-v2/oss"
	"github.com/go-sql-driver/mysql"
	_ "golang.org/x/image/webp"
)

//go:embed admin/*
var adminAssets embed.FS

const maxCover = 5 * 1024 * 1024

const (
	adminSessionLifetime = 30 * 24 * time.Hour
	adminSessionCookie   = "rewind_admin_session"
)

func requestIsHTTPS(r *http.Request) bool {
	if r.TLS != nil {
		return true
	}
	proto, _, _ := strings.Cut(r.Header.Get("X-Forwarded-Proto"), ",")
	return strings.EqualFold(strings.TrimSpace(proto), "https")
}

// adminSessionValid checks the server-side session named by the browser cookie.
// Sessions are bound to the current admin password digest so changing the
// password invalidates every previous login.
func (s service) adminSessionValid(r *http.Request) bool {
	cookie, err := r.Cookie(adminSessionCookie)
	if err != nil || !romPattern.MatchString(cookie.Value) {
		return false
	}
	digest := sha256.Sum256([]byte(cookie.Value))
	tokenDigest := sha256.Sum256([]byte(s.adminToken))
	var storedTokenDigest []byte
	var expiresAt int64
	err = s.db.QueryRowContext(r.Context(),
		"SELECT token_digest, expires_at FROM admin_sessions WHERE digest = ?", digest[:]).
		Scan(&storedTokenDigest, &expiresAt)
	if errors.Is(err, sql.ErrNoRows) {
		return false
	}
	if err != nil {
		log.Printf("could not verify admin session: %T", err)
		return false
	}
	return expiresAt > time.Now().UnixMilli() &&
		subtle.ConstantTimeCompare(storedTokenDigest, tokenDigest[:]) == 1
}

func (s service) startAdminSession(w http.ResponseWriter, r *http.Request) {
	token := hex.EncodeToString(newRandomBytes(32))
	digest := sha256.Sum256([]byte(token))
	tokenDigest := sha256.Sum256([]byte(s.adminToken))
	now := time.Now()
	expiresAt := now.Add(adminSessionLifetime)
	if _, err := s.db.ExecContext(r.Context(),
		"INSERT INTO admin_sessions(digest, token_digest, expires_at) VALUES(?, ?, ?)",
		digest[:], tokenDigest[:], expiresAt.UnixMilli()); err != nil {
		log.Printf("could not save admin session: %T", err)
		return
	}
	_, _ = s.db.ExecContext(r.Context(), "DELETE FROM admin_sessions WHERE expires_at <= ?", now.UnixMilli())
	http.SetCookie(w, &http.Cookie{
		Name:     adminSessionCookie,
		Value:    token,
		Path:     "/admin",
		Expires:  expiresAt,
		MaxAge:   int(adminSessionLifetime / time.Second),
		HttpOnly: true,
		Secure:   requestIsHTTPS(r),
		SameSite: http.SameSiteLaxMode,
	})
}

func (s service) adminAuth(next http.HandlerFunc) http.HandlerFunc {
	return func(w http.ResponseWriter, r *http.Request) {
		if s.managed == nil || s.adminToken == "" {
			http.NotFound(w, r)
			return
		}
		w.Header().Set("Cache-Control", "no-store")
		w.Header().Set("X-Content-Type-Options", "nosniff")
		w.Header().Set("Referrer-Policy", "no-referrer")
		w.Header().Set("Content-Security-Policy", "default-src 'none'; script-src 'self'; style-src 'self'; img-src 'self' http: https: blob:; connect-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'self'")
		if !s.adminSessionValid(r) {
			user, password, ok := r.BasicAuth()
			expected, actual := sha256.Sum256([]byte(s.adminToken)), sha256.Sum256([]byte(password))
			if !ok || user != "admin" || subtle.ConstantTimeCompare(expected[:], actual[:]) != 1 {
				w.Header().Set("WWW-Authenticate", `Basic realm="FC catalog", charset="UTF-8"`)
				fail(w, 401, "需要管理员身份")
				return
			}
			// Keep the browser signed in across restarts for 30 days.
			s.startAdminSession(w, r)
		}
		if r.Method != http.MethodGet && r.Method != http.MethodHead && r.Header.Get("X-FC-Admin") != "1" {
			fail(w, 403, "该请求只能从管理页提交")
			return
		}
		next(w, r)
	}
}

func adminAsset(name, contentType string) http.HandlerFunc {
	return func(w http.ResponseWriter, r *http.Request) {
		data, err := adminAssets.ReadFile("admin/" + name)
		if err != nil {
			http.NotFound(w, r)
			return
		}
		w.Header().Set("Content-Type", contentType)
		w.Write(data)
	}
}

func (s service) registerAdmin(mux *http.ServeMux) {
	mux.HandleFunc("GET /admin", s.adminAuth(adminAsset("index.html", "text/html; charset=utf-8")))
	mux.HandleFunc("GET /admin/style.css", s.adminAuth(adminAsset("style.css", "text/css; charset=utf-8")))
	mux.HandleFunc("GET /admin/app.js", s.adminAuth(adminAsset("app.js", "text/javascript; charset=utf-8")))
	mux.HandleFunc("GET /admin/api/games", s.adminAuth(func(w http.ResponseWriter, r *http.Request) {
		retryCtx, cancel := context.WithTimeout(r.Context(), 10*time.Second)
		if err := s.managed.retryObjectCleanups(retryCtx); err != nil {
			log.Printf("catalog OSS cleanup retry incomplete: %v", err)
		}
		cancel()
		games, err := s.managed.list(r.Context(), false)
		if err != nil {
			catalogFailure(w, err)
			return
		}
		writeJSON(w, 200, map[string][]managedGame{"games": games})
	}))
	mux.HandleFunc("POST /admin/api/games", s.adminAuth(s.adminSave))
	mux.HandleFunc("DELETE /admin/api/games/{id}", s.adminAuth(s.adminDelete))
	mux.HandleFunc("POST /admin/api/cheats/preview", s.adminAuth(adminPreview))
	mux.HandleFunc("GET /admin/api/games/{id}/cover", s.adminAuth(func(w http.ResponseWriter, r *http.Request) {
		if !gameIDPattern.MatchString(r.PathValue("id")) {
			fail(w, 404, "cover not found")
			return
		}
		var key string
		err := s.managed.db.QueryRowContext(r.Context(), "SELECT cover_key FROM fc_catalog_games WHERE id=?", r.PathValue("id")).Scan(&key)
		s.redirectCatalogAsset(w, r, key, err)
	}))
}

func (s service) adminDelete(w http.ResponseWriter, r *http.Request) {
	id := r.PathValue("id")
	revision, err := strconv.ParseUint(r.URL.Query().Get("revision"), 10, 64)
	if !gameIDPattern.MatchString(id) || err != nil {
		fail(w, 400, "游戏版本无效")
		return
	}
	ctx, cancel := context.WithTimeout(r.Context(), 60*time.Second)
	defer cancel()
	retryCtx, retryCancel := context.WithTimeout(ctx, 5*time.Second)
	if err := s.managed.retryObjectCleanups(retryCtx); err != nil {
		log.Printf("catalog OSS cleanup retry incomplete before delete: %v", err)
	}
	retryCancel()
	err = s.managed.delete(ctx, id, revision)
	switch {
	case errors.Is(err, sql.ErrNoRows):
		fail(w, 404, "游戏不存在")
	case errors.Is(err, errCatalogConflict):
		fail(w, 409, err.Error())
	case errors.Is(err, errObjectCleanup):
		log.Printf("catalog game %s deleted but OSS cleanup is incomplete: %v", id, err)
		fail(w, 502, "游戏已删除，但部分 OSS 文件删除失败，刷新列表后会重试")
	case err != nil:
		catalogFailure(w, err)
	default:
		writeJSON(w, 200, map[string]string{"gameId": id})
	}
}

func catalogFailure(w http.ResponseWriter, err error) {
	var storageErr *oss.ServiceError
	var dbErr *mysql.MySQLError
	var operationErr *oss.OperationError
	var dnsErr *net.DNSError
	var urlErr *url.Error
	switch {
	case errors.As(err, &storageErr):
		log.Printf("catalog OSS request failed: HTTP %d, code %q, request %q", storageErr.StatusCode, storageErr.Code, storageErr.RequestID)
	case errors.As(err, &operationErr) && errors.As(err, &dnsErr):
		log.Printf("catalog OSS operation %s failed: DNS lookup for %q: %s", operationErr.Operation(), dnsErr.Name, dnsErr.Err)
	case errors.As(err, &operationErr) && errors.As(err, &urlErr):
		log.Printf("catalog OSS operation %s failed: transport error %T (timeout: %t)", operationErr.Operation(), urlErr.Unwrap(), urlErr.Timeout())
	case errors.As(err, &operationErr):
		log.Printf("catalog OSS operation %s failed: %T", operationErr.Operation(), operationErr.Unwrap())
	case errors.As(err, &dbErr):
		log.Printf("catalog MySQL operation failed: error %d", dbErr.Number)
	default:
		log.Printf("catalog request failed: %T", err)
	}
	fail(w, 500, "目录服务操作失败，请检查 MySQL 或 OSS 配置")
}

func uploadFormFile(form *multipart.Form, key string, limit int) ([]byte, string, error) {
	files := form.File[key]
	if len(files) == 0 {
		return nil, "", nil
	}
	if len(files) != 1 || files[0].Size == 0 || files[0].Size > int64(limit) {
		return nil, "", errors.New("文件为空、重复上传或超过大小限制")
	}
	file, err := files[0].Open()
	if err != nil {
		return nil, "", err
	}
	defer file.Close()
	data, err := io.ReadAll(io.LimitReader(file, int64(limit)+1))
	if err != nil {
		return nil, "", err
	}
	if len(data) > limit {
		return nil, "", errors.New("文件超过大小限制")
	}
	return data, files[0].Filename, nil
}

func uploadBytes(form *multipart.Form, key string, limit int) ([]byte, error) {
	data, _, err := uploadFormFile(form, key, limit)
	return data, err
}

func validateNES(data []byte) bool {
	if len(data) < 16 || len(data) > maxROM || !bytes.HasPrefix(data, []byte("NES\x1a")) {
		return false
	}
	prg, chr := uint64(data[4])*16384, uint64(data[5])*8192
	if data[7]&12 == 8 {
		size := func(low, high byte, unit uint64) uint64 {
			if high != 15 {
				return (uint64(high)<<8 | uint64(low)) * unit
			}
			if low>>2 >= 26 {
				return maxROM + 1
			}
			return uint64(2*(low&3)+1) << (low >> 2)
		}
		prg, chr = size(data[4], data[9]&15, 16384), size(data[5], data[9]>>4, 8192)
	}
	extra := uint64(16)
	if data[6]&4 != 0 {
		extra += 512
	}
	return prg > 0 && prg+chr+extra <= uint64(len(data))
}

func coverFormat(data []byte) (string, string, error) {
	cfg, name, err := image.DecodeConfig(bytes.NewReader(data))
	if err != nil || cfg.Width < 1 || cfg.Height < 1 || cfg.Width > 4096 || cfg.Height > 4096 {
		return "", "", errors.New("封面需使用尺寸不超过 4096×4096 的 PNG、JPEG 或 WebP")
	}
	if _, _, err := image.Decode(bytes.NewReader(data)); err != nil {
		return "", "", errors.New("封面图片无法解码")
	}
	switch name {
	case "png":
		return ".png", "image/png", nil
	case "jpeg":
		return ".jpg", "image/jpeg", nil
	case "webp":
		return ".webp", "image/webp", nil
	default:
		return "", "", errors.New("不支持的封面格式")
	}
}

func adminPreview(w http.ResponseWriter, r *http.Request) {
	r.Body = http.MaxBytesReader(w, r.Body, maxCHT)
	data, err := io.ReadAll(r.Body)
	if err != nil {
		fail(w, 400, "金手指文件超过 128 KiB")
		return
	}
	preview, err := parseCHT(data)
	if err != nil {
		fail(w, 400, err.Error())
		return
	}
	writeJSON(w, 200, preview)
}

func (s service) adminSave(w http.ResponseWriter, r *http.Request) {
	// Arcade ROM sets include the Neo Geo BIOS and can be well over the
	// original 32 MiB NES limit. Give one large upload enough time to finish
	// without increasing timeouts for the rest of the API.
	controller := http.NewResponseController(w)
	_ = controller.SetReadDeadline(time.Now().Add(10 * time.Minute))
	_ = controller.SetWriteDeadline(time.Now().Add(10 * time.Minute))
	r.Body = http.MaxBytesReader(w, r.Body, int64(maxArcadeROM+maxPlatformBIOS+maxCover+maxCHT+256*1024))
	if err := r.ParseMultipartForm(1024 * 1024); err != nil {
		fail(w, 400, "上传数据无效或超过大小限制")
		return
	}
	defer r.MultipartForm.RemoveAll()
	edit := managedEdit{
		id: r.PostForm.Get("id"), title: strings.TrimSpace(r.PostForm.Get("title")),
		action: r.PostForm.Get("action"), platform: strings.ToLower(strings.TrimSpace(r.PostForm.Get("platform"))),
	}
	if edit.title == "" || !utf8.ValidString(edit.title) || utf8.RuneCountInString(edit.title) > 160 ||
		(edit.action != "save" && edit.action != "publish" && edit.action != "unpublish") {
		fail(w, 400, "游戏名称或发布操作无效")
		return
	}
	if edit.id != "" {
		var err error
		edit.revision, err = strconv.ParseUint(r.PostForm.Get("revision"), 10, 64)
		if !gameIDPattern.MatchString(edit.id) || err != nil {
			fail(w, 400, "游戏版本无效")
			return
		}
	}
	if edit.platform == "" {
		if edit.id == "" {
			edit.platform = platformFC
		} else {
			err := s.managed.db.QueryRowContext(r.Context(), "SELECT platform FROM fc_catalog_games WHERE id=?", edit.id).Scan(&edit.platform)
			if errors.Is(err, sql.ErrNoRows) {
				fail(w, 404, "游戏不存在")
				return
			}
			if err != nil {
				catalogFailure(w, err)
				return
			}
			if edit.platform == "" {
				edit.platform = platformFC
			}
		}
	}
	definition, ok := catalogPlatformByKey[edit.platform]
	if !ok {
		fail(w, 400, "请选择有效的游戏机种")
		return
	}
	var err error
	edit.rom, edit.romFileName, err = uploadFormFile(r.MultipartForm, "rom", definition.MaxROM)
	if err != nil {
		fail(w, 400, err.Error())
		return
	}
	if len(edit.rom) > 0 {
		fileName, validationErr := validateManagedROM(edit.platform, edit.romFileName, edit.rom)
		if validationErr != nil {
			fail(w, 400, validationErr.Error())
			return
		}
		edit.romFileName = fileName
	}
	edit.bios, edit.biosFileName, err = uploadFormFile(r.MultipartForm, "bios", maxPlatformBIOS)
	if err != nil {
		fail(w, 400, err.Error())
		return
	}
	if len(edit.bios) > 0 {
		fileName, validationErr := validateManagedBIOS(edit.platform, edit.biosFileName, edit.bios)
		if validationErr != nil {
			fail(w, 400, validationErr.Error())
			return
		}
		edit.biosFileName = fileName
	} else {
		edit.biosFileName = ""
	}
	if len(edit.bios) > 0 && !definition.RequiresBIOS {
		fail(w, 400, "只有 Neo Geo 游戏需要上传 BIOS")
		return
	}
	edit.cover, err = uploadBytes(r.MultipartForm, "cover", maxCover)
	if err != nil {
		fail(w, 400, err.Error())
		return
	}
	if len(edit.cover) > 0 {
		edit.coverExt, edit.coverType, err = coverFormat(edit.cover)
		if err != nil {
			fail(w, 400, err.Error())
			return
		}
	}
	cht, err := uploadBytes(r.MultipartForm, "cht", maxCHT)
	if err != nil {
		fail(w, 400, err.Error())
		return
	}
	if len(cht) > 0 {
		if edit.platform != platformFC {
			fail(w, 400, "当前仅 FC 游戏支持 EmuCheat 金手指")
			return
		}
		value, err := parseCHT(cht)
		if err != nil {
			fail(w, 400, err.Error())
			return
		}
		edit.cheats = &value
	}
	ctx, cancel := context.WithTimeout(r.Context(), 5*time.Minute)
	defer cancel()
	id, err := s.managed.save(ctx, edit)
	switch {
	case errors.Is(err, errCatalogConflict), errors.Is(err, errDuplicateROM), errors.Is(err, errPlatformLocked):
		fail(w, 409, err.Error())
	case errors.Is(err, errMissingROM), errors.Is(err, errMissingBIOS):
		fail(w, 400, err.Error())
	case errors.Is(err, sql.ErrNoRows):
		fail(w, 404, "游戏不存在")
	case err != nil:
		catalogFailure(w, err)
	default:
		writeJSON(w, 200, map[string]string{"gameId": id})
	}
}
