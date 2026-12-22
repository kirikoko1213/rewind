package main

import (
	"bytes"
	"context"
	"crypto/rand"
	"database/sql"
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
	"sync"
	"testing"

	"github.com/aliyun/alibabacloud-oss-go-sdk-v2/oss"
	"github.com/aliyun/alibabacloud-oss-go-sdk-v2/oss/credentials"
)

func TestCatalogEmuCheatTranslation(t *testing.T) {
	source := "[$]\r\n8D3,00,00=8D3,FF,FF\r\n[生命]\r\nON=81F,E7,3;831,E7,3\r\n坏值=FFFF,FF\r\n[GameInfo]\r\nSystem=FC\r\n"
	encoded := []byte{255, 254}
	for _, runeValue := range source {
		encoded = append(encoded, byte(runeValue), byte(runeValue>>8))
	}
	report, err := parseCHT(encoded)
	if err != nil {
		t.Fatal(err)
	}
	if len(report.Entries) != 2 || report.Entries[0].Title != "金钱" || report.Skipped != 1 ||
		report.Entries[1].Writes[0] != 0x81fe7 || report.Entries[1].Writes[3] != 0x83203 {
		t.Fatalf("unexpected parsed file: %+v", report)
	}
	if _, err := parseCHT([]byte("[Test]\nON=00,42\n[GameInfo]\nSystem=MD")); err == nil {
		t.Fatal("non-FC file accepted")
	}
}

func TestManagedCatalogPublication(t *testing.T) {
	dsn := os.Getenv("REWIND_TEST_MYSQL_DSN")
	if dsn == "" {
		t.Skip("set REWIND_TEST_MYSQL_DSN to an isolated catalog database")
	}
	db, err := sql.Open("mysql", dsn)
	if err != nil {
		t.Fatal(err)
	}
	defer db.Close()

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
	saveDB, err := openDB(filepath.Join(t.TempDir(), "saves.sqlite"))
	if err != nil {
		t.Fatal(err)
	}
	defer saveDB.Close()
	s := service{db: saveDB, managed: managed, adminToken: adminToken}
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
		img.SetRGBA(0, 0, color.RGBA{R: red, A: 255})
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
}
