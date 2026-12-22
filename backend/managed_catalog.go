package main

import (
	"bytes"
	"context"
	"crypto/rand"
	"database/sql"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"net/http"
	"net/url"
	"os"
	"regexp"
	"time"

	"github.com/aliyun/alibabacloud-oss-go-sdk-v2/oss"
	"github.com/aliyun/alibabacloud-oss-go-sdk-v2/oss/credentials"
	"github.com/go-sql-driver/mysql"
)

const managedGamesSchema = `
CREATE TABLE IF NOT EXISTS fc_catalog_games (
  id CHAR(32) CHARACTER SET ascii PRIMARY KEY,
  title VARCHAR(160) NOT NULL,
  cover_key VARCHAR(255) NOT NULL DEFAULT '',
  cover_sha CHAR(64) CHARACTER SET ascii NOT NULL DEFAULT '',
  current_rom CHAR(64) CHARACTER SET ascii NOT NULL DEFAULT '',
  published BOOLEAN NOT NULL DEFAULT FALSE,
  revision BIGINT UNSIGNED NOT NULL DEFAULT 1,
  updated_at TIMESTAMP(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6) ON UPDATE CURRENT_TIMESTAMP(6)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4`

const managedROMsSchema = `
CREATE TABLE IF NOT EXISTS fc_catalog_roms (
  sha CHAR(64) CHARACTER SET ascii PRIMARY KEY,
  game_id CHAR(32) CHARACTER SET ascii NOT NULL,
  object_key VARCHAR(255) NOT NULL,
  size INT UNSIGNED NOT NULL,
  cheats JSON NOT NULL,
  cheat_revision CHAR(64) CHARACTER SET ascii NOT NULL DEFAULT '',
  CONSTRAINT fk_fc_catalog_game FOREIGN KEY (game_id) REFERENCES fc_catalog_games(id)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4`

var (
	gameIDPattern      = regexp.MustCompile(`^[0-9a-f]{32}$`)
	errCatalogConflict = errors.New("游戏已被修改，请刷新后重试")
	errDuplicateROM    = errors.New("该 ROM 已属于另一款游戏")
	errMissingROM      = errors.New("请先上传 NES 文件")
)

type catalogObjects interface {
	put(ctx context.Context, key, contentType string, data []byte) error
	downloadURL(ctx context.Context, key string) (string, error)
}

type ossCatalogObjects struct {
	upload, download *oss.Client
	bucket           string
}

func (o ossCatalogObjects) put(ctx context.Context, key, contentType string, data []byte) error {
	_, err := o.upload.PutObject(ctx, &oss.PutObjectRequest{
		Bucket: oss.Ptr(o.bucket), Key: oss.Ptr(key), ContentType: oss.Ptr(contentType),
		ContentLength: oss.Ptr(int64(len(data))), Body: bytes.NewReader(data),
	})
	return err
}

func (o ossCatalogObjects) downloadURL(ctx context.Context, key string) (string, error) {
	signed, err := o.download.Presign(ctx, &oss.GetObjectRequest{
		Bucket: oss.Ptr(o.bucket), Key: oss.Ptr(key),
	}, oss.PresignExpires(5*time.Minute))
	if err != nil {
		return "", err
	}
	return signed.URL, nil
}

type managedCatalog struct {
	db      *sql.DB
	objects catalogObjects
}

func loadManagedCatalog(ctx context.Context, dsn string) (*managedCatalog, error) {
	bucket, region := os.Getenv("FC_OSS_BUCKET"), os.Getenv("FC_OSS_REGION")
	if bucket == "" || region == "" || os.Getenv("FC_ADMIN_TOKEN") == "" {
		return nil, errors.New("configure FC_OSS_BUCKET, FC_OSS_REGION and FC_ADMIN_TOKEN with FC_CATALOG_MYSQL_DSN")
	}
	if !tokenPattern.MatchString(os.Getenv("FC_ADMIN_TOKEN")) {
		return nil, errors.New("FC_ADMIN_TOKEN must be 32–128 letters, digits, underscores or hyphens")
	}
	provider := credentials.NewEnvironmentVariableCredentialsProvider()
	if _, err := provider.GetCredentials(ctx); err != nil {
		return nil, errors.New("configure OSS credentials in the server environment")
	}
	newClient := func(endpoint, cname string) (*oss.Client, error) {
		config := oss.LoadDefaultConfig().WithRegion(region).WithCredentialsProvider(provider)
		if endpoint != "" {
			parsed, err := url.Parse(endpoint)
			if err != nil || parsed.Scheme != "https" || parsed.Host == "" ||
				parsed.User != nil || parsed.RawQuery != "" || parsed.Fragment != "" ||
				(parsed.Path != "" && parsed.Path != "/") {
				return nil, errors.New("OSS endpoints must use a plain HTTPS origin")
			}
			config.WithEndpoint(endpoint).WithUseCName(cname == "1")
		}
		return oss.NewClient(config), nil
	}
	upload, err := newClient(os.Getenv("FC_OSS_ENDPOINT"), os.Getenv("FC_OSS_USE_CNAME"))
	if err != nil {
		return nil, err
	}
	download := upload
	if endpoint := os.Getenv("FC_OSS_DOWNLOAD_ENDPOINT"); endpoint != "" {
		download, err = newClient(endpoint, os.Getenv("FC_OSS_DOWNLOAD_USE_CNAME"))
		if err != nil {
			return nil, err
		}
	}

	config, err := mysql.ParseDSN(dsn)
	if err != nil {
		return nil, errors.New("FC_CATALOG_MYSQL_DSN is invalid")
	}
	config.Timeout, config.ReadTimeout, config.WriteTimeout = 5*time.Second, 10*time.Second, 10*time.Second
	if config.Params == nil {
		config.Params = map[string]string{}
	}
	config.Params["charset"] = "utf8mb4"
	db, err := sql.Open("mysql", config.FormatDSN())
	if err != nil {
		return nil, errors.New("could not open catalog MySQL")
	}
	db.SetMaxOpenConns(10)
	db.SetConnMaxLifetime(3 * time.Minute)
	managed := &managedCatalog{db, ossCatalogObjects{upload, download, bucket}}
	if err := managed.init(ctx); err != nil {
		db.Close()
		return nil, err
	}
	return managed, nil
}

func (m *managedCatalog) init(ctx context.Context) error {
	if err := m.db.PingContext(ctx); err != nil {
		return fmt.Errorf("connect catalog MySQL: %w", err)
	}
	for _, schema := range []string{managedGamesSchema, managedROMsSchema} {
		if _, err := m.db.ExecContext(ctx, schema); err != nil {
			return fmt.Errorf("initialize catalog schema: %w", err)
		}
	}
	return nil
}

type managedGame struct {
	ID            string `json:"gameId"`
	Title         string `json:"title"`
	CoverSHA      string `json:"coverSha256"`
	ROM           string `json:"romSha256"`
	Size          int    `json:"size"`
	CheatRevision string `json:"cheatRevision"`
	CheatCount    int    `json:"cheatCount"`
	Published     bool   `json:"published"`
	Revision      uint64 `json:"revision"`
}

func (m *managedCatalog) list(ctx context.Context, published bool) ([]managedGame, error) {
	query := `SELECT g.id, g.title, g.cover_sha, g.current_rom, COALESCE(r.size, 0),
		COALESCE(r.cheat_revision, ''), COALESCE(JSON_LENGTH(r.cheats), 0), g.published, g.revision
		FROM fc_catalog_games g LEFT JOIN fc_catalog_roms r ON g.current_rom = r.sha`
	if published {
		query += " WHERE g.published AND r.sha IS NOT NULL"
	}
	query += " ORDER BY g.updated_at DESC, g.id"
	rows, err := m.db.QueryContext(ctx, query)
	if err != nil {
		return nil, err
	}
	defer rows.Close()
	result := []managedGame{}
	for rows.Next() {
		var game managedGame
		if err := rows.Scan(&game.ID, &game.Title, &game.CoverSHA, &game.ROM, &game.Size,
			&game.CheatRevision, &game.CheatCount, &game.Published, &game.Revision); err != nil {
			return nil, err
		}
		result = append(result, game)
	}
	return result, rows.Err()
}

type managedEdit struct {
	id, title, action   string
	revision            uint64
	rom, cover          []byte
	coverExt, coverType string
	cheats              *cheatImport
}

func (m *managedCatalog) save(ctx context.Context, edit managedEdit) (string, error) {
	var romSHA, romKey, coverSHA, coverKey string
	// Immutable object names make concurrent uploads and retries safe for existing releases.
	if len(edit.rom) > 0 {
		romSHA = romID(edit.rom)
		romKey = "fc/roms/" + romSHA + ".nes"
		if err := m.objects.put(ctx, romKey, "application/octet-stream", edit.rom); err != nil {
			return "", fmt.Errorf("upload ROM to OSS: %w", err)
		}
	}
	if len(edit.cover) > 0 {
		coverSHA = romID(edit.cover)
		coverKey = "fc/covers/" + coverSHA + edit.coverExt
		if err := m.objects.put(ctx, coverKey, edit.coverType, edit.cover); err != nil {
			return "", fmt.Errorf("upload cover to OSS: %w", err)
		}
	}

	tx, err := m.db.BeginTx(ctx, nil)
	if err != nil {
		return "", err
	}
	defer tx.Rollback()
	id := edit.id
	var currentROM string
	var published bool
	if id == "" {
		var random [16]byte
		if _, err := rand.Read(random[:]); err != nil {
			return "", err
		}
		id = hex.EncodeToString(random[:])
		if _, err := tx.ExecContext(ctx, "INSERT INTO fc_catalog_games(id,title) VALUES(?,?)", id, edit.title); err != nil {
			return "", err
		}
	} else {
		var currentRevision uint64
		var previousCoverKey, previousCoverSHA string
		err := tx.QueryRowContext(ctx, `SELECT current_rom,cover_key,cover_sha,published,revision
			FROM fc_catalog_games WHERE id=? FOR UPDATE`, id).
			Scan(&currentROM, &previousCoverKey, &previousCoverSHA, &published, &currentRevision)
		if err != nil {
			return "", err
		}
		if currentRevision != edit.revision {
			return "", errCatalogConflict
		}
		if coverKey == "" {
			coverKey, coverSHA = previousCoverKey, previousCoverSHA
		}
	}
	if romSHA != "" && romSHA != currentROM {
		_, err := tx.ExecContext(ctx, `INSERT INTO fc_catalog_roms(sha,game_id,object_key,size,cheats)
			VALUES(?,?,?,?,JSON_ARRAY()) ON DUPLICATE KEY UPDATE sha=sha`, romSHA, id, romKey, len(edit.rom))
		if err != nil {
			return "", err
		}
		var owner string
		if err := tx.QueryRowContext(ctx, "SELECT game_id FROM fc_catalog_roms WHERE sha=? FOR UPDATE", romSHA).Scan(&owner); err != nil {
			return "", err
		}
		if owner != id {
			return "", errDuplicateROM
		}
		currentROM, published = romSHA, false
	}
	if edit.cheats != nil {
		if currentROM == "" {
			return "", errMissingROM
		}
		raw, err := json.Marshal(edit.cheats.Entries)
		if err != nil {
			return "", err
		}
		if _, err := tx.ExecContext(ctx, "UPDATE fc_catalog_roms SET cheats=?,cheat_revision=? WHERE sha=?",
			string(raw), romID(raw), currentROM); err != nil {
			return "", err
		}
	}
	switch edit.action {
	case "publish":
		if currentROM == "" {
			return "", errMissingROM
		}
		published = true
	case "unpublish":
		published = false
	}
	if _, err := tx.ExecContext(ctx, `UPDATE fc_catalog_games SET title=?,cover_key=?,cover_sha=?,current_rom=?,
		published=?,revision=revision+1 WHERE id=?`, edit.title, coverKey, coverSHA, currentROM, published, id); err != nil {
		return "", err
	}
	return id, tx.Commit()
}

func (s service) redirectCatalogAsset(w http.ResponseWriter, r *http.Request, key string, err error) {
	if errors.Is(err, sql.ErrNoRows) || (err == nil && key == "") {
		fail(w, 404, "asset not found")
		return
	}
	if err != nil {
		catalogFailure(w, err)
		return
	}
	target, err := s.managed.objects.downloadURL(r.Context(), key)
	if err != nil {
		catalogFailure(w, err)
		return
	}
	http.Redirect(w, r, target, http.StatusTemporaryRedirect)
}

func (s service) managedCover(w http.ResponseWriter, r *http.Request, _ string) {
	if s.managed == nil || !romPattern.MatchString(r.PathValue("id")) {
		fail(w, 404, "cover not found")
		return
	}
	var key string
	err := s.managed.db.QueryRowContext(r.Context(), `SELECT cover_key FROM fc_catalog_games
		WHERE current_rom=? AND published`, r.PathValue("id")).Scan(&key)
	s.redirectCatalogAsset(w, r, key, err)
}

func (s service) managedCheats(w http.ResponseWriter, r *http.Request, _ string) {
	if s.managed == nil || !romPattern.MatchString(r.PathValue("id")) {
		fail(w, 404, "game not found")
		return
	}
	var revision string
	var data []byte
	err := s.managed.db.QueryRowContext(r.Context(), `SELECT r.cheat_revision,r.cheats
		FROM fc_catalog_games g JOIN fc_catalog_roms r ON r.sha=g.current_rom
		WHERE r.sha=? AND g.published`, r.PathValue("id")).Scan(&revision, &data)
	if errors.Is(err, sql.ErrNoRows) {
		fail(w, 404, "game not found")
		return
	}
	if err != nil {
		catalogFailure(w, err)
		return
	}
	writeJSON(w, 200, struct {
		Revision string          `json:"revision"`
		Entries  json.RawMessage `json:"entries"`
	}{revision, data})
}
