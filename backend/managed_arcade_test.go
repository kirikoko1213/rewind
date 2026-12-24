package main

import (
	"archive/zip"
	"bytes"
	"context"
	"encoding/json"
	"mime/multipart"
	"net/http"
	"net/http/httptest"
	"strconv"
	"strings"
	"sync"
	"testing"

	"gamesimulation/backend/internal/testmysql"
)

type memoryCatalogObjects struct {
	mu      sync.Mutex
	objects map[string][]byte
}

func (o *memoryCatalogObjects) put(_ context.Context, key, _ string, data []byte) error {
	o.mu.Lock()
	defer o.mu.Unlock()
	o.objects[key] = append([]byte(nil), data...)
	return nil
}

func (o *memoryCatalogObjects) downloadURL(_ context.Context, key string) (string, error) {
	return "https://objects.test/" + key, nil
}

func (o *memoryCatalogObjects) remove(_ context.Context, key string) error {
	o.mu.Lock()
	defer o.mu.Unlock()
	delete(o.objects, key)
	return nil
}

func (o *memoryCatalogObjects) has(key string) bool {
	o.mu.Lock()
	defer o.mu.Unlock()
	_, ok := o.objects[key]
	return ok
}

func testZipArchive(t *testing.T, name, content string) []byte {
	t.Helper()
	var output bytes.Buffer
	writer := zip.NewWriter(&output)
	entry, err := writer.Create(name)
	if err != nil {
		t.Fatal(err)
	}
	if _, err := entry.Write([]byte(content)); err != nil {
		t.Fatal(err)
	}
	if err := writer.Close(); err != nil {
		t.Fatal(err)
	}
	return output.Bytes()
}

func testNESRom(t *testing.T, filler byte) []byte {
	t.Helper()
	rom := make([]byte, 16+16384)
	copy(rom, []byte{'N', 'E', 'S', 0x1a, 1})
	for i := 32; i < len(rom); i++ {
		rom[i] = filler
	}
	return rom
}

// TestManagedCatalogPlatforms covers the category boundary end to end: ROM
// validation, OSS prefixes, public listing filters, and Neo Geo BIOS delivery.
func TestManagedCatalogPlatforms(t *testing.T) {
	db := testmysql.Open(t)
	objects := &memoryCatalogObjects{objects: map[string][]byte{}}
	managed := &managedCatalog{db: db, objects: objects}
	if err := managed.init(context.Background()); err != nil {
		t.Fatal(err)
	}
	const adminToken = "platform-integration-admin-token-01"
	handler := service{db: db, managed: managed, adminToken: adminToken}.handler()
	playerToken := authRequest(t, handler, "register", "platformplayer", "test-password", 201).Session

	handle := func(req *http.Request, status int) *httptest.ResponseRecorder {
		t.Helper()
		recorder := httptest.NewRecorder()
		handler.ServeHTTP(recorder, req)
		if recorder.Code != status {
			t.Fatalf("%s %s = %d, want %d: %s", req.Method, req.URL, recorder.Code, status, recorder.Body.String())
		}
		return recorder
	}
	admin := func(req *http.Request) *http.Request {
		req.SetBasicAuth("admin", adminToken)
		req.Header.Set("X-FC-Admin", "1")
		return req
	}
	playerGet := func(path string, status int) *httptest.ResponseRecorder {
		req := httptest.NewRequest("GET", path, nil)
		req.Header.Set("Authorization", "Bearer "+playerToken)
		return handle(req, status)
	}

	type uploadFile struct {
		name string
		data []byte
	}
	upload := func(fields map[string]string, files map[string]uploadFile) *http.Request {
		var body bytes.Buffer
		form := multipart.NewWriter(&body)
		for key, value := range fields {
			if err := form.WriteField(key, value); err != nil {
				t.Fatal(err)
			}
		}
		for key, file := range files {
			part, err := form.CreateFormFile(key, file.name)
			if err != nil {
				t.Fatal(err)
			}
			if _, err := part.Write(file.data); err != nil {
				t.Fatal(err)
			}
		}
		if err := form.Close(); err != nil {
			t.Fatal(err)
		}
		req := admin(httptest.NewRequest("POST", "/admin/api/games", &body))
		req.Header.Set("Content-Type", form.FormDataContentType())
		return req
	}
	adminGame := func(id string) managedGame {
		t.Helper()
		var result struct{ Games []managedGame }
		if err := json.Unmarshal(handle(admin(httptest.NewRequest("GET", "/admin/api/games", nil)), 200).Body.Bytes(), &result); err != nil {
			t.Fatal(err)
		}
		for _, game := range result.Games {
			if game.ID == id {
				return game
			}
		}
		t.Fatal("game missing from admin")
		return managedGame{}
	}
	savedID := func(recorder *httptest.ResponseRecorder) string {
		t.Helper()
		var result struct {
			GameID string `json:"gameId"`
		}
		if err := json.Unmarshal(recorder.Body.Bytes(), &result); err != nil || !gameIDPattern.MatchString(result.GameID) {
			t.Fatalf("invalid saved game: %s", recorder.Body.String())
		}
		return result.GameID
	}
	listGames := func(query string, status int) map[string]catalogGame {
		t.Helper()
		var result struct{ Games []catalogGame }
		if err := json.Unmarshal(playerGet("/v1/games"+query, status).Body.Bytes(), &result); err != nil {
			t.Fatal(err)
		}
		games := map[string]catalogGame{}
		for _, game := range result.Games {
			games[game.ID] = game
		}
		return games
	}
	if classifyMachine(platformArcade, "wof.zip") != machineArcade ||
		classifyMachine(platformArcade, "mslug3.zip") != machineNeoGeo ||
		classifyMachine(platformArcade, "mslugx.7z") != machineNeoGeo {
		t.Fatal("FBNeo set name was not mapped to the expected internal control profile")
	}

	fcROM := testNESRom(t, 0x41)
	fcID := savedID(handle(upload(map[string]string{"title": "FC 测试", "platform": "fc", "action": "publish"},
		map[string]uploadFile{"rom": {name: "fc.nes", data: fcROM}}), 200))
	fc := adminGame(fcID)
	if fc.Platform != platformFC || fc.Machine != machineFC || fc.ROM != romID(fcROM) || !fc.Published {
		t.Fatalf("invalid FC game: %+v", fc)
	}

	arcadeROM := testZipArchive(t, "sf2.zip-member", "arcade")
	arcadeID := savedID(handle(upload(map[string]string{"title": "街机测试", "platform": "arcade", "action": "publish"},
		map[string]uploadFile{"rom": {name: "sf2.zip", data: arcadeROM}}), 200))
	arcade := adminGame(arcadeID)
	if arcade.Platform != platformArcade || arcade.Machine != machineArcade || arcade.FileName != "sf2.zip" || !arcade.Published {
		t.Fatalf("invalid arcade game: %+v", arcade)
	}

	// Neo Geo is no longer an upload category. Uploading an FBNeo arcade ROM
	// with a Neo Geo set filename assigns its internal control profile.
	neogeoROM := testZipArchive(t, "256-pg1.p1", "neogeo")
	handle(upload(map[string]string{"title": "合金弹头3", "platform": "neogeo", "action": "save"},
		map[string]uploadFile{"rom": {name: "mslug3.zip", data: neogeoROM}}), 400)
	neogeoID := savedID(handle(upload(map[string]string{"title": "合金弹头3", "platform": "arcade", "action": "save"},
		map[string]uploadFile{"rom": {name: "mslug3.zip", data: neogeoROM}}), 200))
	draft := adminGame(neogeoID)
	if draft.Platform != platformArcade || draft.Machine != machineNeoGeo || draft.FileName != "mslug3.zip" || draft.Published {
		t.Fatalf("invalid Neo Geo draft: %+v", draft)
	}
	handle(upload(map[string]string{"title": "合金弹头3", "platform": "arcade", "action": "publish",
		"id": neogeoID, "revision": strconv.FormatUint(draft.Revision, 10)}, nil), 200)
	neogeo := adminGame(neogeoID)
	if !neogeo.Published || neogeo.Platform != platformArcade || neogeo.Machine != machineNeoGeo {
		t.Fatalf("invalid published Neo Geo game: %+v", neogeo)
	}

	// Objects are namespaced by visible platform and arcade archives keep their driver filename.
	for _, key := range []string{
		"fc/roms/" + fc.ROM + ".nes",
		"arcade/roms/" + arcade.ROM + "/sf2.zip",
		"arcade/roms/" + neogeo.ROM + "/mslug3.zip",
	} {
		if !objects.has(key) {
			t.Fatalf("missing platform-specific object %q", key)
		}
	}
	if objects.has("neogeo/roms/" + neogeo.ROM + "/mslug3.zip") {
		t.Fatal("Neo Geo game was stored outside the unified arcade namespace")
	}

	// The category is still an upload-format boundary and is immutable after creation.
	handle(upload(map[string]string{"title": "错误分类", "platform": "fc", "action": "save"},
		map[string]uploadFile{"rom": {name: "mslug3.zip", data: neogeoROM}}), 400)
	handle(upload(map[string]string{"title": "错误分类", "platform": "arcade", "action": "save"},
		map[string]uploadFile{"rom": {name: "fc.nes", data: fcROM}}), 400)
	handle(upload(map[string]string{"title": "错误文件名", "platform": "arcade", "action": "save"},
		map[string]uploadFile{"rom": {name: "not-an-archive.rar", data: arcadeROM}}), 400)
	handle(upload(map[string]string{"title": "损坏压缩包", "platform": "arcade", "action": "save"},
		map[string]uploadFile{"rom": {name: "broken.zip", data: []byte("not a zip file")}}), 400)
	handle(upload(map[string]string{"title": "合金弹头3", "platform": "fc", "action": "save",
		"id": neogeoID, "revision": strconv.FormatUint(neogeo.Revision, 10)}, nil), 409)

	// No filter keeps the legacy FC-only contract used by the Android client.
	legacy := listGames("", 200)
	if len(legacy) != 1 {
		t.Fatalf("legacy game list = %d entries, want only FC", len(legacy))
	}
	if _, ok := legacy[fc.ROM]; !ok {
		t.Fatal("legacy game list is missing the FC game")
	}
	if _, ok := legacy[arcade.ROM]; ok {
		t.Fatal("legacy game list leaked an arcade game")
	}
	if _, ok := legacy[neogeo.ROM]; ok {
		t.Fatal("legacy game list leaked a Neo Geo game into FC")
	}

	allArcade := listGames("?platform=arcade", 200)
	if len(allArcade) != 2 || allArcade[arcade.ROM].Platform != platformArcade ||
		allArcade[arcade.ROM].Machine != machineArcade || allArcade[arcade.ROM].FileName != "sf2.zip" {
		t.Fatalf("arcade filter returned %+v", allArcade)
	}
	listedNeo := allArcade[neogeo.ROM]
	if listedNeo.Platform != platformArcade || listedNeo.Machine != machineNeoGeo || listedNeo.FileName != "mslug3.zip" {
		t.Fatalf("Neo Geo entry did not stay in the arcade category: %+v", listedNeo)
	}
	// Old builds still ask for platform=neogeo. Treat it as an alias for the
	// merged FBNeo arcade category rather than returning a mixed-category list.
	oldClients := listGames("?platform=neogeo", 200)
	if len(oldClients) != 2 {
		t.Fatalf("legacy platform=neogeo alias returned %+v", oldClients)
	}
	both := listGames("?platform=fc&platform=arcade", 200)
	if len(both) != 3 || both[fc.ROM].Platform != platformFC || both[neogeo.ROM].Machine != machineNeoGeo {
		t.Fatalf("multi-platform filter returned %+v", both)
	}
	legacyBoth := listGames("?platform=fc&platform=neogeo", 200)
	if len(legacyBoth) != 3 {
		t.Fatalf("legacy clients with fc+neogeo filters received %d games", len(legacyBoth))
	}
	listGames("?platform=unknown", 400)

	assetLocation := func(path string, status int) string {
		t.Helper()
		return playerGet(path, status).Header().Get("Location")
	}
	if location := assetLocation("/v1/games/"+neogeo.ROM+"/rom", 307); !strings.HasSuffix(location, "/arcade/roms/"+neogeo.ROM+"/mslug3.zip") {
		t.Fatalf("unexpected Neo Geo ROM location %q", location)
	}
	if location := assetLocation("/v1/games/"+arcade.ROM+"/rom", 307); !strings.HasSuffix(location, "/arcade/roms/"+arcade.ROM+"/sf2.zip") {
		t.Fatalf("unexpected arcade ROM location %q", location)
	}
	assetLocation("/v1/games/"+neogeo.ROM+"/bios", 404)

	// Arcade ROM sets accept Neo Geo/FBNeo cheat files, previewed per platform.
	arcadeCheat := []byte("[无限时间]\nON=ED79,99\n[GameInfo]\nName=合金弹头3\nSystem=NeoGeo")
	previewRecorder := handle(admin(httptest.NewRequest("POST", "/admin/api/cheats/preview?platform=arcade",
		bytes.NewReader(arcadeCheat))), 200)
	var preview cheatImport
	if err := json.Unmarshal(previewRecorder.Body.Bytes(), &preview); err != nil || len(preview.Entries) != 1 ||
		preview.Entries[0].Writes[0] != 0xED7999 {
		t.Fatalf("unexpected arcade cheat preview: %s (%v)", previewRecorder.Body.String(), err)
	}
	handle(upload(map[string]string{"title": "合金弹头3", "platform": "arcade", "action": "save",
		"id": neogeoID, "revision": strconv.FormatUint(neogeo.Revision, 10)},
		map[string]uploadFile{"cht": {name: "mslug3.cht", data: arcadeCheat}}), 200)
	neogeo = adminGame(neogeoID)
	if neogeo.CheatCount != 1 || neogeo.CheatRevision == "" || !neogeo.Published {
		t.Fatalf("arcade cheat was not saved: %+v", neogeo)
	}
	listedNeo = listGames("?platform=arcade", 200)[neogeo.ROM]
	if listedNeo.CheatRevision != neogeo.CheatRevision {
		t.Fatalf("arcade listing did not expose the cheat revision: %+v", listedNeo)
	}
	cheatPack := playerGet("/v1/games/"+neogeo.ROM+"/cheats", 200)
	var savedPack struct {
		Revision string         `json:"revision"`
		Entries  []catalogCheat `json:"entries"`
	}
	if err := json.Unmarshal(cheatPack.Body.Bytes(), &savedPack); err != nil || savedPack.Revision != neogeo.CheatRevision ||
		len(savedPack.Entries) != 1 || savedPack.Entries[0].Writes[0] != 0xED7999 {
		t.Fatalf("wrong arcade cheat pack: %s (%v)", cheatPack.Body.String(), err)
	}

	handle(admin(httptest.NewRequest("DELETE", "/admin/api/games/"+neogeoID+"?revision="+
		strconv.FormatUint(neogeo.Revision, 10), nil)), 200)
	assetLocation("/v1/games/"+neogeo.ROM+"/rom", 404)
}
func TestManagedCatalogLegacySchemaMigration(t *testing.T) {
	db := testmysql.Open(t)
	for _, statement := range []string{
		`CREATE TABLE fc_catalog_games (
			id CHAR(32) CHARACTER SET ascii PRIMARY KEY,
			title VARCHAR(160) NOT NULL,
			cover_key VARCHAR(255) NOT NULL DEFAULT '',
			cover_sha CHAR(64) CHARACTER SET ascii NOT NULL DEFAULT '',
			current_rom CHAR(64) CHARACTER SET ascii NOT NULL DEFAULT '',
			published BOOLEAN NOT NULL DEFAULT FALSE,
			revision BIGINT UNSIGNED NOT NULL DEFAULT 1,
			updated_at TIMESTAMP(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6) ON UPDATE CURRENT_TIMESTAMP(6)
		) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4`,
		`CREATE TABLE fc_catalog_roms (
			sha CHAR(64) CHARACTER SET ascii PRIMARY KEY,
			game_id CHAR(32) CHARACTER SET ascii NOT NULL,
			object_key VARCHAR(255) NOT NULL,
			size INT UNSIGNED NOT NULL,
			cheats JSON NOT NULL,
			cheat_revision CHAR(64) CHARACTER SET ascii NOT NULL DEFAULT '',
			CONSTRAINT fk_fc_catalog_game FOREIGN KEY (game_id) REFERENCES fc_catalog_games(id)
		) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4`,
	} {
		if _, err := db.Exec(statement); err != nil {
			t.Fatal(err)
		}
	}
	if _, err := db.Exec(`INSERT INTO fc_catalog_games(id,title,cover_sha,current_rom,published)
		VALUES('0123456789abcdef0123456789abcdef','旧版 FC 游戏','',?,TRUE)`, strings.Repeat("a", 64)); err != nil {
		t.Fatal(err)
	}
	if _, err := db.Exec(`INSERT INTO fc_catalog_roms(sha,game_id,object_key,size,cheats)
		VALUES(?, '0123456789abcdef0123456789abcdef', ?, 16384, JSON_ARRAY())`, strings.Repeat("a", 64), "fc/roms/existing.nes"); err != nil {
		t.Fatal(err)
	}
	managed := &managedCatalog{db: db, objects: &memoryCatalogObjects{objects: map[string][]byte{}}}
	if err := managed.init(context.Background()); err != nil {
		t.Fatal(err)
	}
	games, err := managed.list(context.Background(), true)
	if err != nil {
		t.Fatal(err)
	}
	if len(games) != 1 || games[0].Platform != platformFC || games[0].Machine != machineFC || !games[0].Published {
		t.Fatalf("legacy game was not migrated as FC: %+v", games)
	}
	// init is idempotent on a database that has already been migrated.
	if err := managed.init(context.Background()); err != nil {
		t.Fatal(err)
	}
}

func TestManagedCatalogNeoGeoCategoryMergeMigration(t *testing.T) {
	db := testmysql.Open(t)
	for _, statement := range []string{
		`CREATE TABLE fc_catalog_games (
			id CHAR(32) CHARACTER SET ascii PRIMARY KEY,
			title VARCHAR(160) NOT NULL,
			platform VARCHAR(16) CHARACTER SET ascii NOT NULL DEFAULT 'fc',
			cover_key VARCHAR(255) NOT NULL DEFAULT '',
			cover_sha CHAR(64) CHARACTER SET ascii NOT NULL DEFAULT '',
			current_rom CHAR(64) CHARACTER SET ascii NOT NULL DEFAULT '',
			published BOOLEAN NOT NULL DEFAULT FALSE,
			revision BIGINT UNSIGNED NOT NULL DEFAULT 1,
			updated_at TIMESTAMP(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6) ON UPDATE CURRENT_TIMESTAMP(6)
		) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4`,
		`CREATE TABLE fc_catalog_roms (
			sha CHAR(64) CHARACTER SET ascii PRIMARY KEY,
			game_id CHAR(32) CHARACTER SET ascii NOT NULL,
			object_key VARCHAR(255) NOT NULL,
			size INT UNSIGNED NOT NULL,
			file_name VARCHAR(128) NOT NULL DEFAULT '',
			cheats JSON NOT NULL,
			cheat_revision CHAR(64) CHARACTER SET ascii NOT NULL DEFAULT '',
			CONSTRAINT fk_fc_catalog_game FOREIGN KEY (game_id) REFERENCES fc_catalog_games(id)
		) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4`,
		`CREATE TABLE catalog_platform_assets (
			platform VARCHAR(16) CHARACTER SET ascii NOT NULL,
			kind VARCHAR(16) CHARACTER SET ascii NOT NULL,
			sha CHAR(64) CHARACTER SET ascii NOT NULL,
			object_key VARCHAR(255) NOT NULL,
			file_name VARCHAR(128) NOT NULL,
			size INT UNSIGNED NOT NULL,
			PRIMARY KEY (platform, kind)
		) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4`,
	} {
		if _, err := db.Exec(statement); err != nil {
			t.Fatal(err)
		}
	}
	const neoRom = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"
	if _, err := db.Exec(`INSERT INTO fc_catalog_games(id,title,platform,current_rom,published)
		VALUES('11111111111111111111111111111111','合金弹头3','neogeo',?,TRUE)`, neoRom); err != nil {
		t.Fatal(err)
	}
	if _, err := db.Exec(`INSERT INTO fc_catalog_roms(sha,game_id,object_key,size,file_name,cheats)
		VALUES(?, '11111111111111111111111111111111', ?, 1048576, 'mslug3.zip', JSON_ARRAY())`,
		neoRom, "neogeo/roms/"+neoRom+"/mslug3.zip"); err != nil {
		t.Fatal(err)
	}
	if _, err := db.Exec(`INSERT INTO catalog_platform_assets(platform,kind,sha,object_key,file_name,size)
		VALUES('neogeo','bios',?,'neogeo/bios/legacy.zip','neogeo.zip',953500)`, strings.Repeat("c", 64)); err != nil {
		t.Fatal(err)
	}
	managed := &managedCatalog{db: db, objects: &memoryCatalogObjects{objects: map[string][]byte{}}}
	if err := managed.init(context.Background()); err != nil {
		t.Fatal(err)
	}
	games, err := managed.list(context.Background(), true)
	if err != nil {
		t.Fatal(err)
	}
	if len(games) != 1 || games[0].Platform != platformArcade || games[0].Machine != machineNeoGeo ||
		games[0].FileName != "mslug3.zip" || games[0].ROM != neoRom {
		t.Fatalf("old Neo Geo category was not folded into FBNeo arcade: %+v", games)
	}
	// Its already uploaded OSS path and legacy platform asset row stay intact.
	if err := managed.init(context.Background()); err != nil {
		t.Fatal(err)
	}
	var objectKey string
	if err := db.QueryRow("SELECT object_key FROM fc_catalog_roms WHERE sha=?", neoRom).Scan(&objectKey); err != nil || objectKey != "neogeo/roms/"+neoRom+"/mslug3.zip" {
		t.Fatalf("existing Neo Geo object path changed: %q %v", objectKey, err)
	}
	var legacyAsset int
	if err := db.QueryRow("SELECT COUNT(*) FROM catalog_platform_assets WHERE kind='bios'").Scan(&legacyAsset); err != nil || legacyAsset != 1 {
		t.Fatalf("legacy asset table was unexpectedly removed: %d %v", legacyAsset, err)
	}
}
