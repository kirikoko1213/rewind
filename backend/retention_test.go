package main

import (
	"context"
	"encoding/json"
	"fmt"
	"strings"
	"sync"
	"testing"

	"gamesimulation/backend/internal/testmysql"
)

func TestAutoSaveRetention(t *testing.T) {
	db := testmysql.Open(t)
	s := service{db: db}
	h := s.handler()
	a := authRequest(t, h, "register", "player_a", "retention-password", 201).User.saveOwner()
	b := authRequest(t, h, "register", "player_b", "retention-password", 201).User.saveOwner()
	ctx := context.Background()
	rom, other := strings.Repeat("a", 64), strings.Repeat("b", 64)
	seed := func(owner, game, slot string, i int) {
		t.Helper()
		_, err := db.Exec(`INSERT INTO saves(account,id,rom,slot,metadata,payload) VALUES(?,?,?,?,?,?)`,
			owner, fmt.Sprintf("%c-%s-%d", game[0], slot, i), game, slot, fmt.Sprintf(`{"createdAt":%d}`, i), []byte{1})
		if err != nil {
			t.Fatal(err)
		}
	}
	check := func(owner, game, slots string, want int) {
		t.Helper()
		var n int
		err := db.QueryRow("SELECT COUNT(*) FROM saves WHERE account=? AND rom=? AND slot LIKE ?", owner, game, slots).Scan(&n)
		if err != nil || n != want {
			t.Fatalf("%s %s %s: got %d, want %d: %v", owner, game, slots, n, want, err)
		}
	}
	for i := 1; i <= 14; i++ {
		seed(a, rom, fmt.Sprintf("auto-%d", 1+i%2), i)
		seed(a, rom, "manual-1", i)
		seed(a, rom, "sram", i)
		seed("legacy", rom, "auto-1", i)
	}
	seed(b, rom, "auto-1", 1)
	seed(a, other, "auto-2", 1)
	if err := s.pruneExistingAutoSaves(ctx); err != nil {
		t.Fatal(err)
	}
	check(a, rom, "auto-%", 10)
	check(a, rom, "auto-1", 5)
	check("legacy", rom, "auto-%", 14)
	check(b, rom, "auto-%", 1)
	if _, err := s.importLegacySaves(ctx, "legacy", "player_b"); err != nil {
		t.Fatal(err)
	}
	check(b, rom, "auto-%", 10)

	upload := func(i int) error {
		record := save{saveInfo: saveInfo{ID: fmt.Sprintf("upload-%d", i), ROM: rom, Slot: fmt.Sprintf("auto-%d", 1+i%2), CreatedAt: int64(i)}, Payload: []byte{1}}
		metadata, _ := json.Marshal(record.saveInfo)
		return s.insertSave(ctx, a, record, metadata)
	}
	var wg sync.WaitGroup
	for i := 15; i <= 34; i++ {
		wg.Add(1)
		go func() {
			defer wg.Done()
			if err := upload(i); err != nil {
				t.Error(err)
			}
		}()
	}
	wg.Wait()
	if err := upload(1); err != nil {
		t.Fatal(err)
	}
	check(a, rom, "auto-%", 10)
	for i := 25; i <= 34; i++ {
		var id string
		if err := db.QueryRow("SELECT id FROM saves WHERE account=? AND id=?", a, fmt.Sprintf("upload-%d", i)).Scan(&id); err != nil {
			t.Fatalf("missing recent save %d: %v", i, err)
		}
	}
	check(a, other, "auto-%", 1)
	check(b, rom, "auto-%", 10)
	check(a, rom, "manual-1", 14)
	check(a, rom, "sram", 14)
}
