package main

import (
	"context"
	"database/sql"
	"fmt"
	"log"
	"time"
)

const mysqlUsersSchema = `
CREATE TABLE IF NOT EXISTS users (
	id CHAR(32) CHARACTER SET ascii COLLATE ascii_bin PRIMARY KEY,
	username VARCHAR(32) CHARACTER SET ascii COLLATE ascii_bin NOT NULL UNIQUE,
	salt BINARY(16) NOT NULL,
	password_hash BINARY(32) NOT NULL
) ENGINE=InnoDB`

const mysqlSessionsSchema = `
CREATE TABLE IF NOT EXISTS user_sessions (
	digest BINARY(32) PRIMARY KEY,
	user_id CHAR(32) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
	expires_at BIGINT NOT NULL,
	INDEX user_sessions_expiry (expires_at),
	CONSTRAINT fk_user_sessions_user FOREIGN KEY (user_id) REFERENCES users(id) ON DELETE CASCADE
) ENGINE=InnoDB`

const mysqlAccountMigrationsSchema = `
CREATE TABLE IF NOT EXISTS rewind_account_migrations (
	version INT PRIMARY KEY
) ENGINE=InnoDB`

func initMySQLAccounts(ctx context.Context, target, source *sql.DB) error {
	for _, schema := range []string{mysqlUsersSchema, mysqlSessionsSchema, mysqlAccountMigrationsSchema} {
		if _, err := target.ExecContext(ctx, schema); err != nil {
			return fmt.Errorf("initialize MySQL account schema: %w", err)
		}
	}
	if err := migrateSQLiteAccounts(ctx, target, source); err != nil {
		return fmt.Errorf("migrate SQLite accounts to MySQL: %w", err)
	}
	return nil
}

func migrateSQLiteAccounts(ctx context.Context, target, source *sql.DB) error {
	targetTx, err := target.BeginTx(ctx, nil)
	if err != nil {
		return err
	}
	defer targetTx.Rollback()

	// A competing startup must wait for this transaction. Keeping the marker
	// after success also prevents importing sessions that have since logged out.
	_, err = targetTx.ExecContext(ctx, "INSERT INTO rewind_account_migrations(version) VALUES (1)")
	if isMySQLDuplicate(err) {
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

	users, err := copyAccountRows(ctx, sourceTx, targetTx,
		"SELECT id, username, salt, password_hash FROM users",
		"INSERT INTO users(id, username, salt, password_hash) VALUES (?, ?, ?, ?)", 4)
	if err != nil {
		return fmt.Errorf("copy users: %w", err)
	}
	sessions, err := copyAccountRows(ctx, sourceTx, targetTx,
		"SELECT digest, user_id, expires_at FROM user_sessions WHERE expires_at > ?",
		"INSERT INTO user_sessions(digest, user_id, expires_at) VALUES (?, ?, ?)", 3, time.Now().UnixMilli())
	if err != nil {
		return fmt.Errorf("copy sessions: %w", err)
	}
	if err := targetTx.Commit(); err != nil {
		return err
	}
	log.Printf("Migrated %d SQLite accounts and %d active sessions to MySQL", users, sessions)
	return nil
}

func copyAccountRows(ctx context.Context, source, target *sql.Tx, query, insert string, columns int, args ...any) (int, error) {
	rows, err := source.QueryContext(ctx, query, args...)
	if err != nil {
		return 0, err
	}
	defer rows.Close()
	values := make([]any, columns)
	destinations := make([]any, columns)
	for i := range values {
		destinations[i] = &values[i]
	}
	count := 0
	for rows.Next() {
		if err := rows.Scan(destinations...); err != nil {
			return 0, err
		}
		if _, err := target.ExecContext(ctx, insert, values...); err != nil {
			return 0, err
		}
		count++
	}
	return count, rows.Err()
}
