// Package testmysql supplies a disposable schema for MySQL integration tests.
package testmysql

import (
	"context"
	"crypto/rand"
	"database/sql"
	"encoding/hex"
	"os"
	"testing"

	"gamesimulation/backend/internal/store"

	"github.com/go-sql-driver/mysql"
)

func Open(t *testing.T) *sql.DB {
	t.Helper()
	dsn := os.Getenv("REWIND_TEST_MYSQL_DSN")
	if dsn == "" {
		t.Skip("set REWIND_TEST_MYSQL_DSN for MySQL integration tests")
	}
	config, err := mysql.ParseDSN(dsn)
	if err != nil {
		t.Fatal("invalid REWIND_TEST_MYSQL_DSN")
	}
	config.DBName = ""
	server, err := sql.Open("mysql", config.FormatDSN())
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { server.Close() })

	var suffix [8]byte
	rand.Read(suffix[:])
	name := "rewind_test_" + hex.EncodeToString(suffix[:])
	if _, err := server.Exec("CREATE DATABASE " + name); err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() {
		if _, err := server.Exec("DROP DATABASE " + name); err != nil {
			t.Error(err)
		}
	})

	config.DBName = name
	db, err := sql.Open("mysql", config.FormatDSN())
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { db.Close() })
	if err := store.Init(context.Background(), db); err != nil {
		t.Fatal(err)
	}
	return db
}
