package main

import (
	"context"
	"crypto/sha256"
	"database/sql"
	"net/http"
	"net/http/httptest"
	"os"
	"path/filepath"
	"testing"
)

func TestMySQLAccountMigration(t *testing.T) {
	dsn := os.Getenv("REWIND_TEST_MYSQL_DSN")
	if dsn == "" {
		t.Skip("set REWIND_TEST_MYSQL_DSN to an isolated MySQL database")
	}
	target, err := openMySQL(dsn)
	if err != nil {
		t.Fatal(err)
	}
	defer target.Close()
	source, err := openDB(filepath.Join(t.TempDir(), "saves.sqlite"))
	if err != nil {
		t.Fatal(err)
	}
	defer source.Close()

	exec := func(db *sql.DB, query string, args ...any) {
		t.Helper()
		if _, err := db.Exec(query, args...); err != nil {
			t.Fatal(err)
		}
	}
	checkCount := func(db *sql.DB, query string, want int) {
		t.Helper()
		var count int
		if err := db.QueryRow(query).Scan(&count); err != nil || count != want {
			t.Fatalf("%s: count = %d, want %d (err: %v)", query, count, want, err)
		}
	}
	for _, schema := range []string{mysqlUsersSchema, mysqlSessionsSchema, mysqlAccountMigrationsSchema} {
		exec(target, schema)
	}
	tables := []string{"user_sessions", "users", "rewind_account_migrations"}
	for _, table := range tables {
		checkCount(target, "SELECT COUNT(*) FROM "+table, 0)
	}
	defer func() {
		for _, table := range tables {
			if _, err := target.Exec("DELETE FROM " + table); err != nil {
				t.Error(err)
			}
		}
	}()

	oldHandler := (service{db: source}).handler()
	const password = "original-password"
	account := authRequest(t, oldHandler, "register", "owner", password, 201)
	expired := authRequest(t, oldHandler, "login", "owner", password, 200)
	expiredDigest := sha256.Sum256([]byte(expired.Session))
	exec(source, "UPDATE user_sessions SET expires_at = 0 WHERE digest = ?", expiredDigest[:])
	const saveID = "10000000-0000-4000-a000-000000000001"
	exec(source, `INSERT INTO saves(account, id, rom, slot, metadata, payload)
		VALUES (?, ?, 'test-rom', 'sram', '{}', X'01')`, account.User.saveOwner(), saveID)
	exec(source, `INSERT INTO saves(account, id, rom, slot, metadata, payload)
		VALUES ('legacy_owner', 'legacy-save', 'test-rom', 'sram', X'01', X'02')`)

	ctx := context.Background()
	conflictID := "11111111111111111111111111111111"
	exec(target, "INSERT INTO users(id, username, salt, password_hash) VALUES (?, ?, ?, ?)",
		conflictID, "owner", make([]byte, 16), make([]byte, 32))
	if err := initMySQLAccounts(ctx, target, source); !isMySQLDuplicate(err) {
		t.Fatalf("expected migration to fail on duplicate username, got %v", err)
	}
	checkCount(target, "SELECT COUNT(*) FROM rewind_account_migrations", 0)
	checkCount(target, "SELECT COUNT(*) FROM users", 1)
	exec(target, "DELETE FROM users WHERE id = ?", conflictID)
	if err := initMySQLAccounts(ctx, target, source); err != nil {
		t.Fatal(err)
	}
	checkCount(target, "SELECT COUNT(*) FROM users", 1)
	checkCount(target, "SELECT COUNT(*) FROM user_sessions", 1)

	s := service{db: source, mysqlAccounts: target}
	handler := s.handler()
	request := func(method, path, token string, want int) {
		t.Helper()
		req := httptest.NewRequest(method, path, nil)
		req.Header.Set("Authorization", "Bearer "+token)
		res := httptest.NewRecorder()
		handler.ServeHTTP(res, req)
		if res.Code != want {
			t.Fatalf("%s %s: HTTP %d, want %d: %s", method, path, res.Code, want, res.Body)
		}
	}
	request(http.MethodGet, "/v1/account", account.Session, 200)
	request(http.MethodGet, "/v1/saves/"+saveID, account.Session, 200)
	request(http.MethodGet, "/v1/account", expired.Session, 401)
	loggedIn := authRequest(t, handler, "login", "owner", password, 200)
	if loggedIn.User != account.User {
		t.Fatalf("account identity changed after migration: got %+v, want %+v", loggedIn.User, account.User)
	}
	if count, err := s.importLegacySaves(ctx, "legacy_owner", "owner"); err != nil || count != 1 {
		t.Fatalf("legacy save import: copied %d (want 1), err %v", count, err)
	}
	var owner string
	if err := source.QueryRow("SELECT account FROM saves WHERE id = 'legacy-save' AND account <> 'legacy_owner'").Scan(&owner); err != nil || owner != account.User.saveOwner() {
		t.Fatalf("imported save owner = %q, want %q (err: %v)", owner, account.User.saveOwner(), err)
	}
	authRequest(t, handler, "register", "OWNER", password, 409)
	second := authRequest(t, handler, "register", "new_owner", password, 201)
	checkCount(target, "SELECT COUNT(*) FROM users", 2)
	checkCount(source, "SELECT COUNT(*) FROM users", 1)

	request(http.MethodPost, "/v1/auth/logout", account.Session, 204)
	if err := initMySQLAccounts(ctx, target, source); err != nil {
		t.Fatal(err)
	}
	handler = s.handler()
	request(http.MethodGet, "/v1/account", account.Session, 401)
	request(http.MethodGet, "/v1/account", loggedIn.Session, 200)
	request(http.MethodGet, "/v1/account", second.Session, 200)
	request(http.MethodGet, "/v1/saves/"+saveID, second.Session, 404)
}
