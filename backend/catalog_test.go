package main

import (
	"bytes"
	"encoding/json"
	"net/http"
	"net/http/httptest"
	"os"
	"path/filepath"
	"testing"
)

func TestCatalogDownloadUsesAuthenticatedContentID(t *testing.T) {
	dir := t.TempDir()
	rom := append([]byte{'N', 'E', 'S', 0x1a}, make([]byte, 20)...)
	file := filepath.Join(dir, "A Game.nes")
	for _, path := range []string{file, filepath.Join(dir, "Copy.NES")} {
		if err := os.WriteFile(path, rom, 0600); err != nil {
			t.Fatal(err)
		}
	}
	games, err := loadCatalog(dir)
	if err != nil {
		t.Fatal(err)
	}
	defer games.root.Close()
	db, err := openDB(filepath.Join(t.TempDir(), "saves.sqlite"))
	if err != nil {
		t.Fatal(err)
	}
	defer db.Close()
	handler := (service{db: db, catalog: games}).handler()
	token := authRequest(t, handler, "register", "test", "test-password", 201).Session
	request := func(path, credentials string, status int) []byte {
		t.Helper()
		req := httptest.NewRequest(http.MethodGet, path, nil)
		if credentials != "" {
			req.Header.Set("Authorization", "Bearer "+credentials)
		}
		res := httptest.NewRecorder()
		handler.ServeHTTP(res, req)
		if res.Code != status {
			t.Fatalf("GET %s: got %d, want %d", path, res.Code, status)
		}
		return res.Body.Bytes()
	}
	request("/v1/games", "", http.StatusUnauthorized)
	var listing struct {
		Games []catalogGame `json:"games"`
	}
	if err := json.Unmarshal(request("/v1/games", token, http.StatusOK), &listing); err != nil {
		t.Fatal(err)
	}
	if len(listing.Games) != 1 || listing.Games[0].ID != romID(rom) ||
		listing.Games[0].Title != "A Game" || listing.Games[0].Size != len(rom) {
		t.Fatalf("unexpected catalog: %+v", listing.Games)
	}

	path := "/v1/games/" + listing.Games[0].ID + "/rom"
	request(path, "", http.StatusUnauthorized)
	if payload := request(path, token, http.StatusOK); !bytes.Equal(rom, payload) {
		t.Fatal("catalog ID did not return matching ROM bytes")
	}
	rom[len(rom)-1]++
	if err := os.WriteFile(file, rom, 0600); err != nil {
		t.Fatal(err)
	}
	request(path, token, http.StatusConflict)
}
