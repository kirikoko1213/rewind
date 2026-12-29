package main

import (
	"context"
	"database/sql"
	"strings"
)

const autoSaveLimit = 10

// Lock the account before inserting, even when the game has no previous saves.
// This also serializes imports and uploads across multiple server instances.
func (s service) withSaveLock(ctx context.Context, account string, write func(*sql.Tx) error) error {
	tx, err := s.db.BeginTx(ctx, nil)
	if err != nil {
		return err
	}
	defer tx.Rollback()
	var id string
	if err := tx.QueryRowContext(ctx, "SELECT id FROM users WHERE id = ? FOR UPDATE",
		strings.TrimPrefix(account, "user:")).Scan(&id); err != nil {
		return err
	}
	if err := write(tx); err != nil {
		return err
	}
	return tx.Commit()
}

// Empty rom applies the limit to each game independently during legacy import.
func pruneAutoSaves(ctx context.Context, tx *sql.Tx, account, rom string) error {
	args := []any{account}
	filter := ""
	if rom != "" {
		filter = " AND rom = ?"
		args = append(args, rom)
	}
	// Rank by device save time so delayed offline uploads cannot evict newer progress.
	_, err := tx.ExecContext(ctx, `DELETE s FROM saves AS s JOIN (
        SELECT seq, ROW_NUMBER() OVER (PARTITION BY rom ORDER BY
            CAST(JSON_EXTRACT(CONVERT(metadata USING utf8mb4), '$.createdAt') AS UNSIGNED) DESC,
            seq DESC) AS position_in_game
        FROM saves WHERE account = ? AND slot IN ('auto-1', 'auto-2')`+filter+`
    ) AS ranked ON ranked.seq = s.seq WHERE ranked.position_in_game > ?`, append(args, autoSaveLimit)...)
	return err
}

func (s service) insertSave(ctx context.Context, account string, record save, metadata []byte) error {
	const insert = "INSERT INTO saves(account, id, rom, slot, metadata, payload) VALUES(?, ?, ?, ?, ?, ?)"
	args := []any{account, record.ID, record.ROM, record.Slot, metadata, record.Payload}
	if record.Slot != "auto-1" && record.Slot != "auto-2" {
		_, err := s.db.ExecContext(ctx, insert, args...)
		return err
	}
	return s.withSaveLock(ctx, account, func(tx *sql.Tx) error {
		if _, err := tx.ExecContext(ctx, insert, args...); err != nil {
			return err
		}
		return pruneAutoSaves(ctx, tx, account, record.ROM)
	})
}

func (s service) pruneExistingAutoSaves(ctx context.Context) error {
	rows, err := s.db.QueryContext(ctx, `SELECT account, rom FROM saves
        WHERE account LIKE 'user:%' AND slot IN ('auto-1', 'auto-2')
        GROUP BY account, rom HAVING COUNT(*) > ?`, autoSaveLimit)
	if err != nil {
		return err
	}
	defer rows.Close()
	type target struct{ account, rom string }
	var targets []target
	for rows.Next() {
		var game target
		if err := rows.Scan(&game.account, &game.rom); err != nil {
			return err
		}
		targets = append(targets, game)
	}
	if err := rows.Err(); err != nil {
		return err
	}
	for _, game := range targets {
		if err := s.withSaveLock(ctx, game.account, func(tx *sql.Tx) error {
			return pruneAutoSaves(ctx, tx, game.account, game.rom)
		}); err != nil {
			return err
		}
	}
	return nil
}
