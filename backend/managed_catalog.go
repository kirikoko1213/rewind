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
	"log"
	"net/http"
	"net/url"
	"os"
	"regexp"
	"strings"
	"time"

	"github.com/aliyun/alibabacloud-oss-go-sdk-v2/oss"
	"github.com/aliyun/alibabacloud-oss-go-sdk-v2/oss/credentials"
)

const managedGamesSchema = `
CREATE TABLE IF NOT EXISTS fc_catalog_games (
  id CHAR(32) CHARACTER SET ascii PRIMARY KEY,
  title VARCHAR(160) NOT NULL,
  platform VARCHAR(16) CHARACTER SET ascii NOT NULL DEFAULT 'fc',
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
  file_name VARCHAR(128) NOT NULL DEFAULT '',
  cheats JSON NOT NULL,
  cheat_revision CHAR(64) CHARACTER SET ascii NOT NULL DEFAULT '',
  CONSTRAINT fk_fc_catalog_game FOREIGN KEY (game_id) REFERENCES fc_catalog_games(id)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4`

const managedPlatformAssetsSchema = `
CREATE TABLE IF NOT EXISTS catalog_platform_assets (
  platform VARCHAR(16) CHARACTER SET ascii NOT NULL,
  kind VARCHAR(16) CHARACTER SET ascii NOT NULL,
  sha CHAR(64) CHARACTER SET ascii NOT NULL,
  object_key VARCHAR(255) NOT NULL,
  file_name VARCHAR(128) NOT NULL,
  size INT UNSIGNED NOT NULL,
  PRIMARY KEY (platform, kind)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4`

const managedObjectCleanupSchema = `
CREATE TABLE IF NOT EXISTS fc_catalog_object_cleanup (
  object_key VARCHAR(255) CHARACTER SET ascii PRIMARY KEY,
  queued_at TIMESTAMP(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4`

var (
	gameIDPattern      = regexp.MustCompile(`^[0-9a-f]{32}$`)
	errCatalogConflict = errors.New("游戏已被修改，请刷新后重试")
	errDuplicateROM    = errors.New("该 ROM 已属于另一款游戏")
	errMissingROM      = errors.New("请先上传 ROM 文件")
	errMissingBIOS     = errors.New("请先上传 Neo Geo BIOS（neogeo.zip）")
	errPlatformLocked  = errors.New("游戏机种创建后不能修改")
	errObjectCleanup   = errors.New("部分 OSS 文件删除失败")
)

type catalogObjects interface {
	put(ctx context.Context, key, contentType string, data []byte) error
	downloadURL(ctx context.Context, key string) (string, error)
	remove(ctx context.Context, key string) error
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

func (o ossCatalogObjects) remove(ctx context.Context, key string) error {
	_, err := o.upload.DeleteObject(ctx, &oss.DeleteObjectRequest{
		Bucket: oss.Ptr(o.bucket), Key: oss.Ptr(key),
	})
	return err
}

type managedCatalog struct {
	db      *sql.DB
	objects catalogObjects
}

func loadManagedCatalog(ctx context.Context, db *sql.DB) (*managedCatalog, error) {
	bucket := os.Getenv("REWIND_OSS_BUCKET")
	region := strings.TrimPrefix(strings.TrimSpace(os.Getenv("REWIND_OSS_REGION")), "oss-")
	if bucket == "" || region == "" {
		return nil, errors.New("configure REWIND_OSS_BUCKET and REWIND_OSS_REGION for the managed catalog")
	}
	provider := credentials.NewEnvironmentVariableCredentialsProvider()
	if _, err := provider.GetCredentials(ctx); err != nil {
		return nil, errors.New("configure OSS credentials in the server environment")
	}
	newClient := func(endpoint, cname string) (*oss.Client, error) {
		config := oss.LoadDefaultConfig().WithRegion(region).WithCredentialsProvider(provider)
		if endpoint != "" {
			parsed, err := url.Parse(endpoint)
			if err != nil || (parsed.Scheme != "http" && parsed.Scheme != "https") || parsed.Hostname() == "" ||
				parsed.User != nil || parsed.RawQuery != "" || parsed.Fragment != "" ||
				(parsed.Path != "" && parsed.Path != "/") {
				return nil, errors.New("OSS endpoints must use an HTTP or HTTPS origin")
			}
			config.WithEndpoint(endpoint).WithUseCName(cname == "1")
		}
		return oss.NewClient(config), nil
	}
	upload, err := newClient(os.Getenv("REWIND_OSS_ENDPOINT"), os.Getenv("REWIND_OSS_USE_CNAME"))
	if err != nil {
		return nil, err
	}
	download := upload
	if endpoint := os.Getenv("REWIND_OSS_DOWNLOAD_ENDPOINT"); endpoint != "" {
		download, err = newClient(endpoint, os.Getenv("REWIND_OSS_DOWNLOAD_USE_CNAME"))
		if err != nil {
			return nil, err
		}
	}

	managed := &managedCatalog{db, ossCatalogObjects{upload, download, bucket}}
	if err := managed.init(ctx); err != nil {
		return nil, err
	}
	return managed, nil
}

func (m *managedCatalog) init(ctx context.Context) error {
	if err := m.db.PingContext(ctx); err != nil {
		return fmt.Errorf("connect catalog MySQL: %w", err)
	}
	for _, schema := range []string{managedGamesSchema, managedROMsSchema, managedObjectCleanupSchema, managedPlatformAssetsSchema} {
		if _, err := m.db.ExecContext(ctx, schema); err != nil {
			return fmt.Errorf("initialize catalog schema: %w", err)
		}
	}
	// Existing deployments predate per-machine categories and arcade ROMs.
	// MySQL has no portable ADD COLUMN IF NOT EXISTS, so check the catalog
	// before applying the two additive migrations.
	for _, column := range []struct{ table, name, definition string }{
		{"fc_catalog_games", "platform", "platform VARCHAR(16) CHARACTER SET ascii NOT NULL DEFAULT 'fc' AFTER title"},
		{"fc_catalog_roms", "file_name", "file_name VARCHAR(128) NOT NULL DEFAULT '' AFTER size"},
	} {
		var count int
		if err := m.db.QueryRowContext(ctx, `SELECT COUNT(*) FROM information_schema.COLUMNS
			WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME=? AND COLUMN_NAME=?`, column.table, column.name).Scan(&count); err != nil {
			return fmt.Errorf("check catalog schema: %w", err)
		}
		if count == 0 {
			if _, err := m.db.ExecContext(ctx, "ALTER TABLE "+column.table+" ADD COLUMN "+column.definition); err != nil {
				return fmt.Errorf("migrate catalog schema: %w", err)
			}
		}
	}
	return nil
}

type managedGame struct {
	ID            string `json:"gameId"`
	Title         string `json:"title"`
	Platform      string `json:"platform"`
	CoverSHA      string `json:"coverSha256"`
	ROM           string `json:"romSha256"`
	FileName      string `json:"fileName"`
	Size          int    `json:"size"`
	CheatRevision string `json:"cheatRevision"`
	CheatCount    int    `json:"cheatCount"`
	BiosSHA       string `json:"biosSha256,omitempty"`
	BiosFileName  string `json:"biosFileName,omitempty"`
	BiosSize      int    `json:"biosSize,omitempty"`
	Published     bool   `json:"published"`
	Revision      uint64 `json:"revision"`
}

func (m *managedCatalog) list(ctx context.Context, published bool) ([]managedGame, error) {
	query := `SELECT g.id, g.title, g.platform, g.cover_sha, g.current_rom, COALESCE(r.size, 0),
		COALESCE(r.file_name, ''), COALESCE(r.cheat_revision, ''), COALESCE(JSON_LENGTH(r.cheats), 0),
		COALESCE(b.sha, ''), COALESCE(b.file_name, ''), COALESCE(b.size, 0), g.published, g.revision
		FROM fc_catalog_games g
		LEFT JOIN fc_catalog_roms r ON g.current_rom = r.sha
		LEFT JOIN catalog_platform_assets b ON b.platform = g.platform AND b.kind = 'bios'`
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
		if err := rows.Scan(&game.ID, &game.Title, &game.Platform, &game.CoverSHA, &game.ROM, &game.Size,
			&game.FileName, &game.CheatRevision, &game.CheatCount, &game.BiosSHA, &game.BiosFileName, &game.BiosSize,
			&game.Published, &game.Revision); err != nil {
			return nil, err
		}
		if game.Platform == "" {
			game.Platform = platformFC
		}
		if game.FileName == "" && game.Platform == platformFC {
			game.FileName = "game.nes"
		}
		result = append(result, game)
	}
	return result, rows.Err()
}

type managedEdit struct {
	id, title, action   string
	platform            string
	revision            uint64
	rom, cover, bios    []byte
	romFileName         string
	biosFileName        string
	coverExt, coverType string
	cheats              *cheatImport
}

func (m *managedCatalog) save(ctx context.Context, edit managedEdit) (string, error) {
	platform := edit.platform
	if edit.id == "" {
		if platform == "" {
			platform = platformFC
		}
	} else {
		var stored string
		if err := m.db.QueryRowContext(ctx, "SELECT platform FROM fc_catalog_games WHERE id=?", edit.id).Scan(&stored); err != nil {
			return "", err
		}
		if stored == "" {
			stored = platformFC
		}
		if platform != "" && platform != stored {
			return "", errPlatformLocked
		}
		platform = stored
	}
	definition, ok := catalogPlatformByKey[platform]
	if !ok {
		return "", errors.New("请选择有效的游戏机种")
	}
	var romSHA, romKey, coverSHA, coverKey, biosSHA, biosKey string
	// Immutable object names make concurrent uploads and retries safe for existing releases.
	if len(edit.rom) > 0 {
		romSHA = romID(edit.rom)
		romKey = platformROMKey(platform, romSHA, edit.romFileName)
		if err := m.objects.put(ctx, romKey, "application/octet-stream", edit.rom); err != nil {
			return "", fmt.Errorf("upload ROM to OSS: %w", err)
		}
	}
	if len(edit.cover) > 0 {
		coverSHA = romID(edit.cover)
		coverKey = platformCoverKey(platform, coverSHA, edit.coverExt)
		if err := m.objects.put(ctx, coverKey, edit.coverType, edit.cover); err != nil {
			return "", fmt.Errorf("upload cover to OSS: %w", err)
		}
	}
	if len(edit.bios) > 0 {
		if !definition.RequiresBIOS {
			return "", errors.New("只有 Neo Geo 游戏需要上传 BIOS")
		}
		biosSHA = romID(edit.bios)
		biosKey = platformBIOSKey(platform, biosSHA)
		if err := m.objects.put(ctx, biosKey, "application/octet-stream", edit.bios); err != nil {
			return "", fmt.Errorf("upload BIOS to OSS: %w", err)
		}
	}
	if edit.cheats != nil && platform != platformFC {
		return "", errors.New("当前仅 FC 游戏支持 EmuCheat 金手指")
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
		if _, err := tx.ExecContext(ctx, "INSERT INTO fc_catalog_games(id,title,platform) VALUES(?,?,?)", id, edit.title, platform); err != nil {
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
		_, err := tx.ExecContext(ctx, `INSERT INTO fc_catalog_roms(sha,game_id,object_key,size,file_name,cheats)
			VALUES(?,?,?,?,?,JSON_ARRAY()) ON DUPLICATE KEY UPDATE sha=sha`, romSHA, id, romKey, len(edit.rom), edit.romFileName)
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
	var staleBiosKey string
	if len(edit.bios) > 0 {
		err := tx.QueryRowContext(ctx, `SELECT object_key FROM catalog_platform_assets
			WHERE platform=? AND kind=? FOR UPDATE`, platform, platformAssetBio).Scan(&staleBiosKey)
		if err != nil && !errors.Is(err, sql.ErrNoRows) {
			return "", err
		}
		if _, err := tx.ExecContext(ctx, `INSERT INTO catalog_platform_assets
			(platform,kind,sha,object_key,file_name,size) VALUES(?,?,?,?,?,?)
			ON DUPLICATE KEY UPDATE sha=?,object_key=?,file_name=?,size=?`,
			platform, platformAssetBio, biosSHA, biosKey, edit.biosFileName, len(edit.bios),
			biosSHA, biosKey, edit.biosFileName, len(edit.bios)); err != nil {
			return "", err
		}
		if staleBiosKey == biosKey {
			staleBiosKey = ""
		}
		if staleBiosKey != "" {
			if _, err := tx.ExecContext(ctx, `INSERT INTO fc_catalog_object_cleanup(object_key) VALUES(?)
				ON DUPLICATE KEY UPDATE object_key=object_key`, staleBiosKey); err != nil {
				return "", err
			}
		}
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
		if definition.RequiresBIOS {
			var biosCount int
			if err := tx.QueryRowContext(ctx, `SELECT COUNT(*) FROM catalog_platform_assets
				WHERE platform=? AND kind=?`, platform, platformAssetBio).Scan(&biosCount); err != nil {
				return "", err
			}
			if biosCount == 0 {
				return "", errMissingBIOS
			}
		}
		published = true
	case "unpublish":
		published = false
	}
	if _, err := tx.ExecContext(ctx, `UPDATE fc_catalog_games SET title=?,cover_key=?,cover_sha=?,current_rom=?,
		published=?,revision=revision+1 WHERE id=?`, edit.title, coverKey, coverSHA, currentROM, published, id); err != nil {
		return "", err
	}
	if err := tx.Commit(); err != nil {
		return "", err
	}
	if staleBiosKey != "" {
		cleanupCtx, cancel := context.WithTimeout(context.WithoutCancel(ctx), 25*time.Second)
		defer cancel()
		if err := m.removeUnreferencedObjects(cleanupCtx, []string{staleBiosKey}); err != nil {
			log.Printf("catalog BIOS cleanup queued: %v", err)
		}
	}
	return id, nil
}

// delete removes a game and its ROMs from MySQL, then synchronously removes the
// corresponding OSS objects. Objects whose deletion fails are kept in an
// outbox table so a later admin refresh or deletion can retry them.
func (m *managedCatalog) delete(ctx context.Context, id string, revision uint64) error {
	tx, err := m.db.BeginTx(ctx, nil)
	if err != nil {
		return err
	}
	defer tx.Rollback()
	var coverKey string
	var currentRevision uint64
	err = tx.QueryRowContext(ctx, `SELECT cover_key,revision FROM fc_catalog_games WHERE id=? FOR UPDATE`, id).
		Scan(&coverKey, &currentRevision)
	if err != nil {
		return err
	}
	if currentRevision != revision {
		return errCatalogConflict
	}
	rows, err := tx.QueryContext(ctx, `SELECT object_key FROM fc_catalog_roms WHERE game_id=?`, id)
	if err != nil {
		return err
	}
	var keys []string
	for rows.Next() {
		var key string
		if err := rows.Scan(&key); err != nil {
			rows.Close()
			return err
		}
		if key != "" {
			keys = append(keys, key)
		}
	}
	if err := rows.Err(); err != nil {
		rows.Close()
		return err
	}
	rows.Close()
	if coverKey != "" {
		var shared int
		if err := tx.QueryRowContext(ctx, `SELECT COUNT(*) FROM fc_catalog_games WHERE cover_key=? AND id<>?`,
			coverKey, id).Scan(&shared); err != nil {
			return err
		}
		if shared == 0 {
			keys = append(keys, coverKey)
		}
	}
	if _, err := tx.ExecContext(ctx, `DELETE FROM fc_catalog_roms WHERE game_id=?`, id); err != nil {
		return err
	}
	if _, err := tx.ExecContext(ctx, `DELETE FROM fc_catalog_games WHERE id=?`, id); err != nil {
		return err
	}
	for _, key := range keys {
		if _, err := tx.ExecContext(ctx, `INSERT INTO fc_catalog_object_cleanup(object_key) VALUES(?)
			ON DUPLICATE KEY UPDATE object_key=object_key`, key); err != nil {
			return err
		}
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	if len(keys) == 0 {
		return nil
	}
	cleanupCtx, cancel := context.WithTimeout(context.WithoutCancel(ctx), 25*time.Second)
	defer cancel()
	if err := m.removeUnreferencedObjects(cleanupCtx, keys); err != nil {
		return errors.Join(errObjectCleanup, err)
	}
	return nil
}

// retryObjectCleanups retries OSS deletions left in the outbox by an earlier
// failed delete. It is called by the admin API so a refresh can finish cleanup.
func (m *managedCatalog) retryObjectCleanups(ctx context.Context) error {
	rows, err := m.db.QueryContext(ctx, `SELECT object_key FROM fc_catalog_object_cleanup ORDER BY queued_at`)
	if err != nil {
		return err
	}
	var keys []string
	for rows.Next() {
		var key string
		if err := rows.Scan(&key); err != nil {
			rows.Close()
			return err
		}
		keys = append(keys, key)
	}
	if err := rows.Err(); err != nil {
		rows.Close()
		return err
	}
	rows.Close()
	if len(keys) == 0 {
		return nil
	}
	return m.removeUnreferencedObjects(ctx, keys)
}

func (m *managedCatalog) removeUnreferencedObjects(ctx context.Context, keys []string) error {
	var errs []error
	for _, key := range keys {
		var references int
		if err := m.db.QueryRowContext(ctx, `SELECT
			(SELECT COUNT(*) FROM fc_catalog_games WHERE cover_key=?) +
			(SELECT COUNT(*) FROM fc_catalog_roms WHERE object_key=?) +
			(SELECT COUNT(*) FROM catalog_platform_assets WHERE object_key=?)`, key, key, key).Scan(&references); err != nil {
			errs = append(errs, fmt.Errorf("check references for %s: %w", key, err))
			continue
		}
		if references == 0 {
			if err := m.objects.remove(ctx, key); err != nil {
				errs = append(errs, fmt.Errorf("delete OSS object %s: %w", key, err))
				continue
			}
		}
		if _, err := m.db.ExecContext(ctx, `DELETE FROM fc_catalog_object_cleanup WHERE object_key=?`, key); err != nil {
			log.Printf("catalog OSS cleanup: could not clear queued object: %v", err)
		}
	}
	return errors.Join(errs...)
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
