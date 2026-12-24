package main

import (
	"bytes"
	"context"
	"crypto/rand"
	"encoding/json"
	"image"
	"image/color"
	"image/png"
	"io"
	"mime/multipart"
	"net/http"
	"net/http/httptest"
	"os"
	"path/filepath"
	"strconv"
	"strings"
	"sync"
	"testing"

	"gamesimulation/backend/internal/testmysql"

	"github.com/aliyun/alibabacloud-oss-go-sdk-v2/oss"
	"github.com/aliyun/alibabacloud-oss-go-sdk-v2/oss/credentials"
)

func TestCatalogEmuCheatTranslation(t *testing.T) {
	source := "[$]\r\n8D3,00,00=8D3,FF,FF\r\n[生命]\r\nON=81F,E7,3;831,E7,3\r\n坏值=FFFF,FF\r\n[GameInfo]\r\nSystem=FC\r\n"
	encoded := []byte{255, 254}
	for _, runeValue := range source {
		encoded = append(encoded, byte(runeValue), byte(runeValue>>8))
	}
	report, err := parseCHT(encoded, platformFC)
	if err != nil {
		t.Fatal(err)
	}
	if len(report.Entries) != 2 || report.Entries[0].Title != "金钱" || report.Skipped != 1 ||
		report.Entries[1].Writes[0] != 0x81fe7 || report.Entries[1].Writes[3] != 0x83203 {
		t.Fatalf("unexpected parsed file: %+v", report)
	}
	if _, err := parseCHT([]byte("[Test]\nON=00,42\n[GameInfo]\nSystem=MD"), platformFC); err == nil {
		t.Fatal("non-FC file accepted")
	}
}

func TestCatalogArcadeCheatTranslation(t *testing.T) {
	source := "[无限时间]\nON=ED79,99\n[P1 更换角色]\nMarco=02BB,00\nEri=02BB,02\n[0]\nName=1P雷数不减\n0=OFF,0,0\n1=ON,10edec,63;10ede6,00;10edac,63\n[GameInfo]\nName=合金弹头3\nSystem=NEOGEO\n"
	report, err := parseCHT([]byte(source), platformArcade)
	if err != nil {
		t.Fatal(err)
	}
	if report.Name != "合金弹头3" || len(report.Entries) != 4 {
		t.Fatalf("unexpected parsed file: %+v", report)
	}
	assertEntry := func(index int, group, title string, writes ...int) {
		t.Helper()
		entry := report.Entries[index]
		if entry.Group != group || entry.Title != title || len(entry.Writes) != len(writes) {
			t.Fatalf("entry %d = %+v, want group %q title %q writes %v", index, entry, group, title, writes)
		}
		for i, write := range writes {
			if entry.Writes[i] != write {
				t.Fatalf("entry %d write %d = %#x, want %#x", index, i, entry.Writes[i], write)
			}
		}
	}
	assertEntry(0, "无限时间", "无限时间", 0xED7999)
	assertEntry(1, "P1 更换角色", "P1 更换角色 · Marco", 0x02BB00)
	assertEntry(2, "P1 更换角色", "P1 更换角色 · Eri", 0x02BB02)
	assertEntry(3, "1P雷数不减", "1P雷数不减", 0xEDEC63, 0xEDE600, 0xEDAC63)

	// EmuCheat labels some Neo Geo hacks as CPS2; arcade parsing ignores System.
	if report, err := parseCHT([]byte("[测试]\nON=10,20\n[GameInfo]\nSystem=CPS2"), platformArcade); err != nil || len(report.Entries) != 1 {
		t.Fatalf("arcade cheat with CPS2 label rejected: %v", err)
	}
	if _, err := parseCHT([]byte("[测试]\nON=10,20\n[GameInfo]\nSystem=NeoGeo"), platformFC); err == nil {
		t.Fatal("arcade file accepted as FC cheats")
	}
	if _, err := parseCHT([]byte("[测试]\nON=10000,20"), platformArcade); err == nil {
		t.Fatal("out-of-range arcade address accepted")
	}
}

func TestCatalogBuiltinArcadeCheats(t *testing.T) {
	files, err := filepath.Glob("../pc/cheats/neogeo/*.cht")
	if err != nil || len(files) == 0 {
		t.Fatalf("builtin arcade cheat files not found: %v", err)
	}
	for _, file := range files {
		data, err := os.ReadFile(file)
		if err != nil {
			t.Fatal(err)
		}
		report, err := parseCHT(data, platformArcade)
		if err != nil {
			t.Fatalf("%s: %v", file, err)
		}
		if len(report.Entries) == 0 {
			t.Fatalf("%s produced no entries", file)
		}
		t.Logf("%s: %d entries", filepath.Base(file), len(report.Entries))
	}
}

func TestManagedCatalogPublication(t *testing.T) {
	db := testmysql.Open(t)

	var mu sync.Mutex
	objects := map[string][]byte{}
	gateway := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		mu.Lock()
		defer mu.Unlock()
		switch r.Method {
		case "PUT":
			if r.Header.Get("Authorization") == "" {
				http.Error(w, "missing OSS signature", 401)
				return
			}
			data, err := io.ReadAll(r.Body)
			if err != nil {
				http.Error(w, "read failed", 500)
				return
			}
			objects[r.URL.Path] = data
			w.WriteHeader(200)
		case "GET":
			if r.URL.Query().Get("x-oss-signature") == "" {
				http.Error(w, "missing signed URL", 401)
				return
			}
			data, ok := objects[r.URL.Path]
			if !ok {
				http.NotFound(w, r)
				return
			}
			w.Write(data)
		case "DELETE":
			if r.Header.Get("Authorization") == "" {
				http.Error(w, "missing OSS signature", 401)
				return
			}
			delete(objects, r.URL.Path)
			w.WriteHeader(204)
		default:
			w.WriteHeader(405)
		}
	}))
	defer gateway.Close()
	client := oss.NewClient(oss.LoadDefaultConfig().WithRegion("cn-hangzhou").WithEndpoint(gateway.URL).
		WithUseCName(true).WithCredentialsProvider(credentials.NewStaticCredentialsProvider("test-key", "test-secret")))
	managed := &managedCatalog{db, ossCatalogObjects{client, client, "test-bucket"}}
	if err := managed.init(context.Background()); err != nil {
		t.Fatal(err)
	}

	const adminToken = "local-integration-admin-token-0000001"
	s := service{db: db, managed: managed, adminToken: adminToken}
	handler := s.handler()
	playerToken := authRequest(t, handler, "register", "player", "test-password", 201).Session

	request := func(req *http.Request, status int) *httptest.ResponseRecorder {
		t.Helper()
		recorder := httptest.NewRecorder()
		handler.ServeHTTP(recorder, req)
		if recorder.Code != status {
			t.Fatalf("%s %s = %d, want %d: %s", req.Method, req.URL, recorder.Code, status, recorder.Body)
		}
		return recorder
	}
	admin := func(req *http.Request) *http.Request {
		req.SetBasicAuth("admin", adminToken)
		req.Header.Set("X-FC-Admin", "1")
		return req
	}
	player := func(path string) *http.Request {
		req := httptest.NewRequest("GET", path, nil)
		req.Header.Set("Authorization", "Bearer "+playerToken)
		return req
	}
	upload := func(fields map[string]string, files map[string][]byte) *http.Request {
		t.Helper()
		var body bytes.Buffer
		form := multipart.NewWriter(&body)
		for key, value := range fields {
			if err := form.WriteField(key, value); err != nil {
				t.Fatal(err)
			}
		}
		for key, data := range files {
			part, err := form.CreateFormFile(key, key+".test")
			if err != nil {
				t.Fatal(err)
			}
			if _, err := part.Write(data); err != nil {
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
		if err := json.Unmarshal(request(admin(httptest.NewRequest("GET", "/admin/api/games", nil)), 200).Body.Bytes(), &result); err != nil {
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
	assertDownload := func(path string, expected []byte) {
		t.Helper()
		target := request(player(path), 307).Header().Get("Location")
		response, err := http.Get(target)
		if err != nil {
			t.Fatal(err)
		}
		defer response.Body.Close()
		content, err := io.ReadAll(response.Body)
		if err != nil || response.StatusCode != 200 || !bytes.Equal(expected, content) {
			t.Fatalf("signed OSS download mismatch: HTTP %d, %v", response.StatusCode, err)
		}
	}

	request(httptest.NewRequest("GET", "/admin", nil), 401)
	request(admin(httptest.NewRequest("GET", "/admin", nil)), 200)
	req := admin(httptest.NewRequest("POST", "/admin/api/cheats/preview", bytes.NewBufferString("[测试]\nON=1,2")))
	req.Header.Del("X-FC-Admin")
	request(req, 403)
	cht := []byte("[生命]\nON=81F,E7,03\n[GameInfo]\nName=测试游戏\nSystem=FC")
	request(admin(httptest.NewRequest("POST", "/admin/api/cheats/preview", bytes.NewReader(cht))), 200)

	rom := make([]byte, 16+16384)
	copy(rom, []byte{'N', 'E', 'S', 0x1a, 1})
	if _, err := rand.Read(rom[32:48]); err != nil {
		t.Fatal(err)
	}
	cover := func(red uint8) []byte {
		t.Helper()
		var output bytes.Buffer
		img := image.NewRGBA(image.Rect(0, 0, 2, 2))
		var noise [3]byte
		if _, err := rand.Read(noise[:]); err != nil {
			t.Fatal(err)
		}
		img.SetRGBA(0, 0, color.RGBA{R: red, G: noise[0], B: noise[1], A: 255})
		if err := png.Encode(&output, img); err != nil {
			t.Fatal(err)
		}
		return output.Bytes()
	}
	initialCover, newCover := cover(20), cover(150)
	initial := request(upload(map[string]string{"title": "测试游戏", "action": "save"},
		map[string][]byte{"rom": rom, "cover": initialCover, "cht": cht}), 200)
	var saved map[string]string
	if err := json.Unmarshal(initial.Body.Bytes(), &saved); err != nil {
		t.Fatal(err)
	}
	id := saved["gameId"]
	game := adminGame(id)
	if game.Published || game.CheatCount != 1 || game.ROM != romID(rom) {
		t.Fatalf("invalid draft: %+v", game)
	}
	asset := "/v1/games/" + game.ROM
	request(player(asset+"/rom"), 404)
	request(player(asset+"/cheats"), 404)

	request(upload(map[string]string{"title": "新游戏名", "action": "publish", "id": id, "revision": strconv.FormatUint(game.Revision, 10)},
		map[string][]byte{"cover": newCover}), 200)
	published := adminGame(id)
	if !published.Published || published.ROM != game.ROM || published.CheatRevision != game.CheatRevision ||
		published.CoverSHA != romID(newCover) {
		t.Fatalf("wrong published game: %+v", published)
	}
	request(upload(map[string]string{"title": "过期修改", "action": "save", "id": id, "revision": strconv.FormatUint(game.Revision, 10)}, nil), 409)
	if game := adminGame(id); game.Title != "新游戏名" {
		t.Fatal("stale edit changed the title")
	}
	assertDownload(asset+"/rom", rom)
	assertDownload(asset+"/cover", newCover)
	result := request(player(asset+"/cheats"), 200)
	var pack struct {
		Revision string         `json:"revision"`
		Entries  []catalogCheat `json:"entries"`
	}
	if err := json.Unmarshal(result.Body.Bytes(), &pack); err != nil {
		t.Fatal(err)
	}
	if pack.Revision != published.CheatRevision || len(pack.Entries) != 1 || pack.Entries[0].Writes[0] != 0x81fe7 {
		t.Fatalf("wrong published pack: %+v", pack)
	}
	request(upload(map[string]string{"title": "新游戏名", "action": "unpublish", "id": id,
		"revision": strconv.FormatUint(published.Revision, 10)}, nil), 200)
	request(player(asset+"/rom"), 404)
	unpublished := adminGame(id)

	replacementROM := make([]byte, 16+16384)
	copy(replacementROM, []byte{'N', 'E', 'S', 0x1a, 1})
	if _, err := rand.Read(replacementROM[32:48]); err != nil {
		t.Fatal(err)
	}
	request(upload(map[string]string{"title": "新游戏名", "action": "publish", "id": id,
		"revision": strconv.FormatUint(unpublished.Revision, 10)},
		map[string][]byte{"rom": replacementROM}), 200)
	replaced := adminGame(id)
	if !replaced.Published || replaced.ROM != romID(replacementROM) {
		t.Fatalf("replacement ROM was not published: %+v", replaced)
	}

	deletePath := "/admin/api/games/" + id
	unauthorized := admin(httptest.NewRequest("DELETE", deletePath+"?revision="+strconv.FormatUint(replaced.Revision, 10), nil))
	unauthorized.Header.Del("X-FC-Admin")
	request(unauthorized, 403)
	request(admin(httptest.NewRequest("DELETE", deletePath+"?revision="+strconv.FormatUint(unpublished.Revision, 10), nil)), 409)
	request(admin(httptest.NewRequest("DELETE", deletePath+"?revision="+strconv.FormatUint(replaced.Revision, 10), nil)), 200)
	request(player(asset+"/rom"), 404)
	mu.Lock()
	for path := range objects {
		for _, digest := range []string{romID(rom), romID(replacementROM), romID(newCover)} {
			if strings.Contains(path, digest) {
				mu.Unlock()
				t.Fatalf("OSS object was not deleted with the game: %s", path)
			}
		}
	}
	mu.Unlock()
	var remaining struct{ Games []managedGame }
	if err := json.Unmarshal(request(admin(httptest.NewRequest("GET", "/admin/api/games", nil)), 200).Body.Bytes(), &remaining); err != nil {
		t.Fatal(err)
	}
	for _, game := range remaining.Games {
		if game.ID == id {
			t.Fatal("deleted game still listed in admin")
		}
	}

	newROM := func() []byte {
		data := make([]byte, 16+16384)
		copy(data, []byte{'N', 'E', 'S', 0x1a, 1})
		if _, err := rand.Read(data[32:48]); err != nil {
			t.Fatal(err)
		}
		return data
	}
	sharedCover := cover(90)
	var first, second map[string]string
	if err := json.Unmarshal(request(upload(map[string]string{"title": "共享封面一", "action": "save"},
		map[string][]byte{"rom": newROM(), "cover": sharedCover}), 200).Body.Bytes(), &first); err != nil {
		t.Fatal(err)
	}
	if err := json.Unmarshal(request(upload(map[string]string{"title": "共享封面二", "action": "publish"},
		map[string][]byte{"rom": newROM(), "cover": sharedCover}), 200).Body.Bytes(), &second); err != nil {
		t.Fatal(err)
	}
	firstGame, secondGame := adminGame(first["gameId"]), adminGame(second["gameId"])
	request(admin(httptest.NewRequest("DELETE", "/admin/api/games/"+firstGame.ID+"?revision="+
		strconv.FormatUint(firstGame.Revision, 10), nil)), 200)
	assertDownload("/v1/games/"+secondGame.ROM+"/cover", sharedCover)
	request(admin(httptest.NewRequest("DELETE", "/admin/api/games/"+secondGame.ID+"?revision="+
		strconv.FormatUint(secondGame.Revision, 10), nil)), 200)
	mu.Lock()
	for path := range objects {
		if strings.Contains(path, romID(sharedCover)) {
			mu.Unlock()
			t.Fatal("last reference to shared cover did not delete its OSS object")
		}
	}
	mu.Unlock()
}

type fakeCatalogObjects struct {
	removed []string
	fail    error
}

func (o *fakeCatalogObjects) put(context.Context, string, string, []byte) error { return nil }
func (o *fakeCatalogObjects) downloadURL(context.Context, string) (string, error) {
	return "", nil
}
func (o *fakeCatalogObjects) remove(_ context.Context, key string) error {
	if o.fail != nil {
		return o.fail
	}
	o.removed = append(o.removed, key)
	return nil
}

func TestManagedCatalogObjectCleanup(t *testing.T) {
	db := testmysql.Open(t)
	objects := &fakeCatalogObjects{fail: os.ErrDeadlineExceeded}
	managed := &managedCatalog{db: db, objects: objects}
	if err := managed.init(context.Background()); err != nil {
		t.Fatal(err)
	}
	if _, err := db.Exec(`
		INSERT INTO fc_catalog_games(id,title,cover_key) VALUES
			('a','Game A','fc/covers/shared.png'),('b','Game B','fc/covers/shared.png')`); err != nil {
		t.Fatal(err)
	}
	if _, err := db.Exec(`
		INSERT INTO fc_catalog_object_cleanup(object_key) VALUES
			('fc/covers/shared.png'),('fc/roms/a.nes'),('fc/roms/retry.nes')`); err != nil {
		t.Fatal(err)
	}
	if err := managed.retryObjectCleanups(context.Background()); err == nil {
		t.Fatal("OSS cleanup failure was not reported")
	}
	var queued int
	if err := db.QueryRow("SELECT COUNT(*) FROM fc_catalog_object_cleanup").Scan(&queued); err != nil {
		t.Fatal(err)
	}
	if queued != 2 {
		t.Fatalf("queued cleanup keys after failure = %d, want 2 (shared cover must be skipped)", queued)
	}

	objects.fail = nil
	objects.removed = nil
	if err := managed.retryObjectCleanups(context.Background()); err != nil {
		t.Fatal(err)
	}
	removed := map[string]bool{}
	for _, key := range objects.removed {
		removed[key] = true
	}
	if len(objects.removed) != 2 || !removed["fc/roms/a.nes"] || !removed["fc/roms/retry.nes"] {
		t.Fatalf("removed OSS objects = %q", objects.removed)
	}
	if err := db.QueryRow("SELECT COUNT(*) FROM fc_catalog_object_cleanup").Scan(&queued); err != nil {
		t.Fatal(err)
	}
	if queued != 0 {
		t.Fatalf("queued cleanup keys after retry = %d, want 0", queued)
	}
}
