package main

import (
	"bytes"
	"crypto/sha256"
	"encoding/hex"
	"encoding/json"
	"net/http"
	"net/http/httptest"
	"path/filepath"
	"strings"
	"testing"
)

func TestAdminPasswordPolicy(t *testing.T) {
	for _, test := range []struct {
		name, password, addr string
		localDev, allowed    bool
	}{
		{"local IPv4", "fcplay", "127.0.0.1:18766", true, true},
		{"local IPv6", "fcplay", "[::1]:18766", true, true},
		{"network listener", "fcplay", "0.0.0.0:18766", true, false},
		{"deployment behind proxy", "fcplay", "127.0.0.1:8080", false, false},
		{"missing password", "", "127.0.0.1:18766", true, false},
		{"deployment password", strings.Repeat("a", 32), "0.0.0.0:8080", false, true},
	} {
		t.Run(test.name, func(t *testing.T) {
			if got := validAdminPassword(test.password, test.addr, test.localDev); got != test.allowed {
				t.Fatalf("password accepted = %t, want %t", got, test.allowed)
			}
		})
	}
}

func TestSaveRevisionsAndAccountIsolation(t *testing.T) {
	const tokenA = "test_only_owner_a_012345678901234567"
	const tokenB = "test_only_owner_b_012345678901234567"
	accounts, err := parseAccounts(`{"a":"` + tokenA + `","b":"` + tokenB + `"}`)
	if err != nil {
		t.Fatal(err)
	}
	path := filepath.Join(t.TempDir(), "saves.sqlite")
	db, err := openDB(path)
	if err != nil {
		t.Fatal(err)
	}
	defer func() { db.Close() }()
	handler := (service{db: db, accounts: accounts}).handler()

	first := save{
		saveInfo: saveInfo{
			Schema: 1, System: "fc", Core: "fceumm", ID: "10000000-0000-4000-a000-000000000001",
			ROM: strings.Repeat("1", 64), Slot: "manual-1", CreatedAt: 1770000000000,
			DeviceID: "20000000-0000-4000-a000-000000000001", DeviceName: "Android",
			CoreRevision: strings.Repeat("a", 40), Format: "fceumm-libretro-state-v1",
		},
		Payload: []byte("original state"),
	}
	digest := sha256.Sum256(first.Payload)
	first.PayloadSHA256 = hex.EncodeToString(digest[:])
	second := first
	second.ID = "10000000-0000-4000-a000-000000000002"
	second.DeviceID = "20000000-0000-4000-a000-000000000002"
	second.DeviceName = "PC"
	second.CreatedAt++

	request := func(method, path, token string, body *save, want int) []byte {
		t.Helper()
		var data []byte
		if body != nil {
			data, err = json.Marshal(body)
			if err != nil {
				t.Fatal(err)
			}
		}
		req := httptest.NewRequest(method, path, bytes.NewReader(data))
		if token != "" {
			req.Header.Set("Authorization", "Bearer "+token)
		}
		result := httptest.NewRecorder()
		handler.ServeHTTP(result, req)
		if result.Code != want {
			t.Fatalf("%s %s: got HTTP %d, want %d. %s", method, path, result.Code, want, result.Body)
		}
		return result.Body.Bytes()
	}

	firstURL := "/v1/saves/" + first.ID
	request(http.MethodPut, firstURL, "", &first, 401)
	request(http.MethodPut, firstURL, tokenA, &first, 201)
	request(http.MethodPut, firstURL, tokenA, &first, 200)
	request(http.MethodGet, firstURL, tokenB, nil, 404)
	changed := first
	changed.DeviceName = "changed"
	request(http.MethodPut, firstURL, tokenA, &changed, 409)
	changed.Payload = []byte("corrupted")
	request(http.MethodPut, firstURL, tokenA, &changed, 400)
	request(http.MethodPut, "/v1/saves/"+second.ID, tokenA, &second, 201)

	if err := db.Close(); err != nil {
		t.Fatal(err)
	}
	db, err = openDB(path)
	if err != nil {
		t.Fatal(err)
	}
	handler = (service{db: db, accounts: accounts}).handler()

	var list struct {
		Saves []saveInfo `json:"saves"`
	}
	listURL := "/v1/saves?romSha256=" + first.ROM + "&slot=" + first.Slot
	if err := json.Unmarshal(request(http.MethodGet, listURL, tokenA, nil, 200), &list); err != nil {
		t.Fatal(err)
	}
	if len(list.Saves) != 2 || list.Saves[0].ID != second.ID || list.Saves[1].ID != first.ID {
		t.Fatalf("want two distinct revisions, got %+v", list.Saves)
	}
	var fetched save
	if err := json.Unmarshal(request(http.MethodGet, firstURL, tokenA, nil, 200), &fetched); err != nil {
		t.Fatal(err)
	}
	if fetched.saveInfo != first.saveInfo || !bytes.Equal(fetched.Payload, first.Payload) {
		t.Fatal("saved revision changed after round trip")
	}
}
