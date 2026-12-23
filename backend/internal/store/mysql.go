package store

import (
	"context"
	"database/sql"
	"errors"
	"fmt"
	"os"
	"time"

	"github.com/go-sql-driver/mysql"
)

func OpenFromEnv() (*sql.DB, error) {
	dsn := os.Getenv("REWIND_MYSQL_DSN")
	if dsn == "" {
		dsn = os.Getenv("REWIND_CATALOG_MYSQL_DSN")
	}
	if dsn == "" {
		return nil, errors.New("configure REWIND_MYSQL_DSN or REWIND_CATALOG_MYSQL_DSN")
	}
	config, err := mysql.ParseDSN(dsn)
	if err != nil || config.DBName == "" {
		return nil, errors.New("configure a valid Rewind MySQL DSN with a database name")
	}
	config.Timeout, config.ReadTimeout, config.WriteTimeout = 5*time.Second, 10*time.Second, 10*time.Second
	config.ClientFoundRows = false
	if config.Params == nil {
		config.Params = map[string]string{}
	}
	config.Params["charset"] = "utf8mb4"
	db, err := sql.Open("mysql", config.FormatDSN())
	if err != nil {
		return nil, errors.New("could not open Rewind MySQL")
	}
	db.SetMaxOpenConns(10)
	db.SetConnMaxLifetime(3 * time.Minute)
	return db, nil
}

func Init(ctx context.Context, db *sql.DB) error {
	for _, schema := range schemas {
		if _, err := db.ExecContext(ctx, schema); err != nil {
			return fmt.Errorf("initialize Rewind MySQL schema: %w", err)
		}
	}
	return nil
}

func IsDuplicate(err error) bool {
	var mysqlErr *mysql.MySQLError
	return errors.As(err, &mysqlErr) && mysqlErr.Number == 1062
}

var schemas = []string{
	`CREATE TABLE IF NOT EXISTS users (
		id CHAR(32) CHARACTER SET ascii COLLATE ascii_bin PRIMARY KEY,
		username VARCHAR(32) CHARACTER SET ascii COLLATE ascii_bin NOT NULL UNIQUE,
		salt BINARY(16) NOT NULL,
		password_hash BINARY(32) NOT NULL
	) ENGINE=InnoDB`,
	`CREATE TABLE IF NOT EXISTS user_sessions (
		digest BINARY(32) PRIMARY KEY,
		user_id CHAR(32) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
		expires_at BIGINT NOT NULL,
		INDEX user_sessions_expiry (expires_at),
		CONSTRAINT fk_user_sessions_user FOREIGN KEY (user_id) REFERENCES users(id) ON DELETE CASCADE
	) ENGINE=InnoDB`,
	`CREATE TABLE IF NOT EXISTS admin_sessions (
		digest BINARY(32) PRIMARY KEY,
		token_digest BINARY(32) NOT NULL,
		expires_at BIGINT NOT NULL,
		INDEX admin_sessions_expiry (expires_at)
	) ENGINE=InnoDB`,
	`CREATE TABLE IF NOT EXISTS saves (
		seq BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
		account VARBINARY(69) NOT NULL,
		id VARBINARY(36) NOT NULL,
		rom VARBINARY(64) NOT NULL,
		slot VARBINARY(16) NOT NULL,
		metadata BLOB NOT NULL,
		payload MEDIUMBLOB NOT NULL,
		UNIQUE KEY saves_account_id (account, id),
		INDEX saves_by_slot (account, rom, slot, seq DESC)
	) ENGINE=InnoDB`,
}
