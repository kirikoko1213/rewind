package main

import (
	"context"
	"database/sql"
	"fmt"
	"log"
	"net/url"
	"os"
	"path/filepath"
	"strings"
	"time"

	"gamesimulation/backend/internal/store"

	_ "github.com/mattn/go-sqlite3"
)

func main() {
	if len(os.Args) != 2 {
		log.Fatal("usage: rewind-migrate-sqlite PATH_TO_EXISTING_SQLITE")
	}
	if err := run(os.Args[1]); err != nil {
		log.Fatal(err)
	}
}

func run(path string) error {
	source, err := openSource(path)
	if err != nil {
		return err
	}
	defer source.Close()
	ctx := context.Background()
	if err := source.PingContext(ctx); err != nil {
		return fmt.Errorf("open existing SQLite database: %w", err)
	}
	target, err := store.OpenFromEnv()
	if err != nil {
		return err
	}
	defer target.Close()
	if err := migrate(ctx, target, source); err != nil {
		return fmt.Errorf("migrate SQLite to MySQL: %w", err)
	}
	return nil
}

func openSource(path string) (*sql.DB, error) {
	path, err := filepath.Abs(path)
	if err != nil {
		return nil, err
	}
	uri := url.URL{Scheme: "file", Path: path, RawQuery: "mode=ro"}
	return sql.Open("sqlite3", uri.String())
}

func migrate(ctx context.Context, target, source *sql.DB) error {
	if err := store.Init(ctx, target); err != nil {
		return err
	}
	if _, err := target.ExecContext(ctx, `CREATE TABLE IF NOT EXISTS rewind_account_migrations (
		version INT PRIMARY KEY
	) ENGINE=InnoDB`); err != nil {
		return err
	}
	targetTx, err := target.BeginTx(ctx, nil)
	if err != nil {
		return err
	}
	defer targetTx.Rollback()

	// The marker and imported rows commit together. A repeat import must never
	// restore a session that has been revoked since the cutover.
	_, err = targetTx.ExecContext(ctx, "INSERT INTO rewind_account_migrations(version) VALUES (2)")
	if store.IsDuplicate(err) {
		log.Print("SQLite migration already completed")
		return nil
	}
	if err != nil {
		return err
	}
	sourceTx, err := source.BeginTx(ctx, &sql.TxOptions{ReadOnly: true})
	if err != nil {
		return err
	}
	defer sourceTx.Rollback()

	counts := make(map[string]int)
	cutoff := time.Now().UnixMilli()
	_, err = targetTx.ExecContext(ctx, "INSERT INTO rewind_account_migrations(version) VALUES (1)")
	if err == nil {
		present, err := hasTable(ctx, sourceTx, "users")
		if err != nil {
			return err
		}
		if present {
			if err := copyRows(ctx, sourceTx, targetTx, counts, "users", "id, username, salt, password_hash", ""); err != nil {
				return err
			}
			if err := copyRows(ctx, sourceTx, targetTx, counts, "user_sessions", "digest, user_id, expires_at",
				" WHERE expires_at > ?", cutoff); err != nil {
				return err
			}
		}
	} else if !store.IsDuplicate(err) {
		return err
	}

	present, err := hasTable(ctx, sourceTx, "admin_sessions")
	if err != nil {
		return err
	}
	if present {
		if err := copyRows(ctx, sourceTx, targetTx, counts, "admin_sessions", "digest, token_digest, expires_at",
			" WHERE expires_at > ?", cutoff); err != nil {
			return err
		}
	}
	if err := copyRows(ctx, sourceTx, targetTx, counts, "saves", "seq, account, id, rom, slot, metadata, payload",
		" ORDER BY seq"); err != nil {
		return err
	}
	if err := targetTx.Commit(); err != nil {
		return err
	}
	log.Printf("Migrated %d users, %d active user sessions, %d active admin sessions and %d save revisions",
		counts["users"], counts["user_sessions"], counts["admin_sessions"], counts["saves"])
	return nil
}

func hasTable(ctx context.Context, tx *sql.Tx, name string) (bool, error) {
	var present bool
	err := tx.QueryRowContext(ctx, "SELECT EXISTS(SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = ?)", name).Scan(&present)
	return present, err
}

func copyRows(ctx context.Context, source, target *sql.Tx, counts map[string]int, table, fields, suffix string, args ...any) error {
	rows, err := source.QueryContext(ctx, "SELECT "+fields+" FROM "+table+suffix, args...)
	if err != nil {
		return fmt.Errorf("read SQLite %s: %w", table, err)
	}
	defer rows.Close()
	selected, err := rows.Columns()
	if err != nil {
		return err
	}
	columns := len(selected)
	placeholders := make([]string, columns)
	values := make([]any, columns)
	destinations := make([]any, columns)
	for i := range values {
		placeholders[i] = "?"
		destinations[i] = &values[i]
	}
	stmt, err := target.PrepareContext(ctx, "INSERT INTO "+table+"("+fields+") VALUES ("+strings.Join(placeholders, ", ")+")")
	if err != nil {
		return err
	}
	defer stmt.Close()
	for rows.Next() {
		if err := rows.Scan(destinations...); err != nil {
			return fmt.Errorf("read SQLite %s row: %w", table, err)
		}
		if _, err := stmt.ExecContext(ctx, values...); err != nil {
			if store.IsDuplicate(err) {
				return fmt.Errorf("copy %s: a row conflicts with existing MySQL data", table)
			}
			return fmt.Errorf("copy %s: %w", table, err)
		}
		counts[table]++
	}
	return rows.Err()
}
