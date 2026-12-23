package main

import (
	"bytes"
	"context"
	"database/sql"
	"path/filepath"
	"testing"
	"time"

	"gamesimulation/backend/internal/testmysql"
)

func TestMigrateSQLite(t *testing.T) {
	for _, test := range []struct {
		name                    string
		accountsAlreadyMigrated bool
	}{
		{name: "SQLite accounts and saves"},
		{name: "accounts already in MySQL", accountsAlreadyMigrated: true},
	} {
		t.Run(test.name, func(t *testing.T) {
			target := testmysql.Open(t)
			path := filepath.Join(t.TempDir(), "test saves.sqlite")
			fixture, err := sql.Open("sqlite3", path)
			if err != nil {
				t.Fatal(err)
			}
			defer fixture.Close()
			exec := func(db *sql.DB, query string, args ...any) {
				t.Helper()
				if _, err := db.Exec(query, args...); err != nil {
					t.Fatal(err)
				}
			}
			count := func(db *sql.DB, table string, want int) {
				t.Helper()
				var got int
				if err := db.QueryRow("SELECT COUNT(*) FROM " + table).Scan(&got); err != nil || got != want {
					t.Fatalf("%s has %d rows, want %d (err: %v)", table, got, want, err)
				}
			}
			exec(fixture, `
				PRAGMA journal_mode = WAL;
				CREATE TABLE users (id TEXT PRIMARY KEY, username TEXT UNIQUE, salt BLOB, password_hash BLOB);
				CREATE TABLE user_sessions (digest BLOB PRIMARY KEY, user_id TEXT, expires_at INTEGER);
				CREATE TABLE admin_sessions (digest BLOB PRIMARY KEY, token_digest BLOB, expires_at INTEGER);
				CREATE TABLE saves (seq INTEGER PRIMARY KEY, account TEXT, id TEXT, rom TEXT, slot TEXT,
					metadata BLOB, payload BLOB, UNIQUE(account, id));`)
			const userID = "0123456789abcdef0123456789abcdef"
			const owner = "user:" + userID
			const saveID = "12345678-1234-4234-a123-123456789abc"
			salt := bytes.Repeat([]byte{0x80}, 16)
			hash := bytes.Repeat([]byte{0xf1}, 32)
			activeDigest := bytes.Repeat([]byte{0xa1}, 32)
			expiredDigest := bytes.Repeat([]byte{0xa2}, 32)
			adminDigest := bytes.Repeat([]byte{0xb1}, 32)
			deadline := time.Now().Add(time.Hour).UnixMilli()
			payload := bytes.Repeat([]byte{0x80, 0x00}, 2*1024*1024)
			metadata := []byte("{\"id\":\"" + saveID + "\"}")
			exec(fixture, "INSERT INTO users VALUES (?, ?, ?, ?)", userID, "owner", salt, hash)
			exec(fixture, "INSERT INTO user_sessions VALUES (?, ?, ?), (?, ?, ?)", activeDigest, userID, deadline, expiredDigest, userID, 0)
			exec(fixture, "INSERT INTO admin_sessions VALUES (?, ?, ?)", adminDigest, hash, deadline)
			exec(fixture, "INSERT INTO saves VALUES (42, ?, ?, 'rom', 'sram', ?, ?)", owner, saveID, metadata, payload)
			exec(fixture, "INSERT INTO saves VALUES (10, 'legacy_owner', ?, 'rom', 'sram', ?, ?)", saveID, metadata, []byte{1})
			source, err := openSource(path)
			if err != nil {
				t.Fatal(err)
			}
			defer source.Close()
			ctx := context.Background()
			if test.accountsAlreadyMigrated {
				exec(target, "INSERT INTO users VALUES (?, ?, ?, ?)", userID, "owner", salt, hash)
				exec(target, "CREATE TABLE rewind_account_migrations(version INT PRIMARY KEY) ENGINE=InnoDB")
				exec(target, "INSERT INTO rewind_account_migrations VALUES (1)")
			} else {
				exec(target, "INSERT INTO saves VALUES (42, ?, ?, 'rom', 'sram', ?, ?)", owner, saveID, metadata, []byte{2})
				if err := migrate(ctx, target, source); err == nil {
					t.Fatal("expected existing save conflict to abort migration")
				}
				count(target, "users", 0)
				count(target, "admin_sessions", 0)
				count(target, "saves", 1)
				count(target, "rewind_account_migrations", 0)
				exec(target, "DELETE FROM saves WHERE seq = 42")
			}

			if err := migrate(ctx, target, source); err != nil {
				t.Fatal(err)
			}
			count(target, "users", 1)
			count(target, "admin_sessions", 1)
			count(target, "saves", 2)
			count(target, "rewind_account_migrations", 2)
			var seq int
			var gotMeta, gotPayload []byte
			err = target.QueryRow("SELECT seq, metadata, payload FROM saves WHERE account = ? AND id = ?", owner, saveID).
				Scan(&seq, &gotMeta, &gotPayload)
			if err != nil || seq != 42 || !bytes.Equal(gotMeta, metadata) || !bytes.Equal(gotPayload, payload) {
				t.Fatalf("save changed: seq %d, metadata %q, %d payload bytes, err %v", seq, gotMeta, len(gotPayload), err)
			}
			var gotSalt, gotHash []byte
			err = target.QueryRow("SELECT salt, password_hash FROM users WHERE id = ? AND username = 'owner'", userID).
				Scan(&gotSalt, &gotHash)
			if err != nil || !bytes.Equal(gotSalt, salt) || !bytes.Equal(gotHash, hash) {
				t.Fatal("original account credentials changed")
			}
			if test.accountsAlreadyMigrated {
				count(target, "user_sessions", 0)
			} else {
				count(target, "user_sessions", 1)
				var expiresAt int64
				err = target.QueryRow("SELECT expires_at FROM user_sessions WHERE digest = ? AND user_id = ?", activeDigest, userID).Scan(&expiresAt)
				if err != nil || expiresAt != deadline {
					t.Fatalf("original session expiry %d, want %d (err: %v)", expiresAt, deadline, err)
				}
				exec(target, "DELETE FROM user_sessions WHERE digest = ?", activeDigest)
			}
			if err := migrate(ctx, target, source); err != nil {
				t.Fatal(err)
			}
			count(target, "saves", 2)
			count(target, "user_sessions", 0)
			count(source, "saves", 2)
		})
	}
}
