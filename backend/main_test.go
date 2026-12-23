package main

import (
	"bytes"
	"context"
	"crypto/sha256"
	"encoding/hex"
	"encoding/json"
	"net/http"
	"net/http/httptest"
	"strings"
	"testing"

	"gamesimulation/backend/internal/testmysql"
)

func TestAdminPasswordPolicy(t *testing.T) {
	for _, test := range []struct {
		name, password string
		allowed        bool
	}{
		{"short password", "fcplay", true},
		{"existing long password", strings.Repeat("a", 32), true},
		{"missing password", "", false},
		{"too long", strings.Repeat("a", 129), false},
	} {
		t.Run(test.name, func(t *testing.T) {
			if got := adminPasswordPattern.MatchString(test.password); got != test.allowed {
				t.Fatalf("password accepted = %t, want %t", got, test.allowed)
			}
		})
	}
}

func TestSaveRevisionsAndAccountIsolation(t *testing.T) {
	db := testmysql.Open(t)
	handler := (service{db: db}).handler()
	accountA := authRequest(t, handler, "register", "owner_a", "owner-a-test-password", 201)
	accountB := authRequest(t, handler, "register", "owner_b", "owner-b-test-password", 201)
	tokenA, tokenB := accountA.Session, accountB.Session
	authRequest(t, handler, "register", "OWNER_A", "different-test-password", 409)
	authRequest(t, handler, "login", "owner_a", "incorrect-test-password", 401)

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
	second.Payload = bytes.Repeat([]byte{0x80}, maxSave)
	secondDigest := sha256.Sum256(second.Payload)
	second.PayloadSHA256 = hex.EncodeToString(secondDigest[:])

	request := func(method, path, token string, body *save, want int) []byte {
		t.Helper()
		var data []byte
		if body != nil {
			var err error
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

	db.SetMaxIdleConns(0)
	handler = (service{db: db}).handler()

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
	accountAgain := authRequest(t, handler, "login", "OWNER_A", "owner-a-test-password", 200)
	if accountAgain.User.ID != accountA.User.ID || accountAgain.Session == tokenA {
		t.Fatal("login must preserve account identity and create a new session")
	}
	request(http.MethodPost, "/v1/auth/logout", tokenA, nil, 204)
	request(http.MethodGet, firstURL, tokenA, nil, 401)
	request(http.MethodGet, firstURL, accountAgain.Session, nil, 200)
	if _, err := db.Exec(`INSERT INTO saves(account, id, rom, slot, metadata, payload)
		SELECT 'owner_b', id, rom, slot, metadata, payload FROM saves WHERE account = ? AND id = ?`, accountA.User.saveOwner(), first.ID); err != nil {
		t.Fatal(err)
	}
	request(http.MethodGet, firstURL, tokenB, nil, 404)
	for _, want := range []int64{1, 0} {
		count, err := (service{db: db}).importLegacySaves(context.Background(), "owner_b", "owner_b")
		if err != nil || count != want {
			t.Fatalf("legacy import: copied %d (want %d), err %v", count, want, err)
		}
	}
	request(http.MethodGet, firstURL, tokenB, nil, 200)
	request(http.MethodGet, "/v1/saves/"+second.ID, tokenB, nil, 404)
	digestB := sha256.Sum256([]byte(tokenB))
	if _, err := db.Exec("UPDATE user_sessions SET expires_at = 0 WHERE digest = ?", digestB[:]); err != nil {
		t.Fatal(err)
	}
	request(http.MethodGet, firstURL, tokenB, nil, 401)
}

func authRequest(t *testing.T, handler http.Handler, action, username, password string, status int) accountSession {
	t.Helper()
	payload, err := json.Marshal(credentialsInput{Username: username, Password: password})
	if err != nil {
		t.Fatal(err)
	}
	result := httptest.NewRecorder()
	handler.ServeHTTP(result, httptest.NewRequest(http.MethodPost, "/v1/auth/"+action, bytes.NewReader(payload)))
	if result.Code != status {
		t.Fatalf("%s: got HTTP %d, want %d. %s", action, result.Code, status, result.Body)
	}
	var session accountSession
	if status < 300 {
		if err := json.Unmarshal(result.Body.Bytes(), &session); err != nil || session.Session == "" {
			t.Fatalf("invalid session: %v", err)
		}
	}
	return session
}
