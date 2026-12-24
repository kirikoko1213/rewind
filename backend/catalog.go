package main

import (
	"bytes"
	"crypto/sha256"
	"database/sql"
	"encoding/hex"
	"errors"
	"fmt"
	"io"
	"net/http"
	"os"
	"path/filepath"
	"sort"
	"strings"
	"time"
)

const maxROM = 32 * 1024 * 1024

type catalogGame struct {
	ID            string `json:"id"`
	Title         string `json:"title"`
	Size          int    `json:"size"`
	Platform      string `json:"platform"`
	FileName      string `json:"fileName,omitempty"`
	GameID        string `json:"gameId,omitempty"`
	CoverSHA      string `json:"coverSha256,omitempty"`
	CheatRevision string `json:"cheatRevision,omitempty"`
	BiosSHA       string `json:"biosSha256,omitempty"`
	BiosFileName  string `json:"biosFileName,omitempty"`
	BiosSize      int    `json:"biosSize,omitempty"`
	file          string
}

type catalog struct {
	root  *os.Root
	games []catalogGame
	byID  map[string]catalogGame
}

func loadCatalog(dir string) (*catalog, error) {
	result := &catalog{games: []catalogGame{}, byID: map[string]catalogGame{}}
	if dir == "" {
		return result, nil
	}
	root, err := os.OpenRoot(dir)
	if err != nil {
		return nil, err
	}
	result.root = root
	scan, err := root.Open(".")
	if err != nil {
		root.Close()
		return nil, err
	}
	entries, err := scan.ReadDir(-1)
	scan.Close()
	if err != nil {
		root.Close()
		return nil, err
	}
	sort.Slice(entries, func(i, j int) bool {
		return strings.ToLower(entries[i].Name()) < strings.ToLower(entries[j].Name())
	})
	for _, entry := range entries {
		name := entry.Name()
		extension := filepath.Ext(name)
		if !entry.Type().IsRegular() || !strings.EqualFold(extension, ".nes") ||
			strings.HasPrefix(name, ".") {
			continue
		}
		data, err := result.readROM(name)
		if err != nil {
			root.Close()
			return nil, fmt.Errorf("%s: %w", name, err)
		}
		id := romID(data)
		if _, exists := result.byID[id]; exists {
			continue
		}
		title := strings.TrimSpace(strings.TrimSuffix(name, extension))
		if title == "" {
			title = "FC 卡带"
		}
		game := catalogGame{ID: id, Title: title, Size: len(data), Platform: platformFC, FileName: name, file: name}
		result.games = append(result.games, game)
		result.byID[id] = game
	}
	return result, nil
}

func romID(data []byte) string {
	digest := sha256.Sum256(data)
	return hex.EncodeToString(digest[:])
}

func (c *catalog) readROM(name string) ([]byte, error) {
	file, err := c.root.Open(name)
	if err != nil {
		return nil, err
	}
	defer file.Close()
	info, err := file.Stat()
	if err != nil {
		return nil, err
	}
	if !info.Mode().IsRegular() || info.Size() < 16 || info.Size() > maxROM {
		return nil, fmt.Errorf("expected a regular .nes file between 16 bytes and 32 MiB")
	}
	data, err := io.ReadAll(io.LimitReader(file, maxROM+1))
	if err != nil {
		return nil, err
	}
	if len(data) < 16 || len(data) > maxROM || !bytes.HasPrefix(data, []byte{'N', 'E', 'S', 0x1a}) {
		return nil, fmt.Errorf("invalid iNES or NES 2.0 header or file size")
	}
	return data, nil
}

func (s service) listGames(w http.ResponseWriter, r *http.Request, _ string) {
	platforms, err := parsePlatformFilter(r.URL.Query()["platform"])
	if err != nil {
		fail(w, 400, "invalid platform filter")
		return
	}
	allowed := make(map[string]bool, len(platforms))
	for _, platform := range platforms {
		allowed[platform] = true
	}
	if s.managed != nil {
		records, err := s.managed.list(r.Context(), true)
		if err != nil {
			catalogFailure(w, err)
			return
		}
		games := make([]catalogGame, 0, len(records))
		for _, game := range records {
			if !allowed[game.Platform] {
				continue
			}
			games = append(games, catalogGame{ID: game.ROM, Title: game.Title, Size: game.Size,
				Platform: game.Platform, FileName: game.FileName, GameID: game.ID, CoverSHA: game.CoverSHA,
				CheatRevision: game.CheatRevision, BiosSHA: game.BiosSHA, BiosFileName: game.BiosFileName, BiosSize: game.BiosSize})
		}
		writeJSON(w, 200, map[string][]catalogGame{"games": games})
		return
	}
	games := []catalogGame{}
	if s.catalog != nil && allowed[platformFC] {
		games = s.catalog.games
	}
	writeJSON(w, http.StatusOK, map[string][]catalogGame{"games": games})
}

func (s service) downloadGame(w http.ResponseWriter, r *http.Request, _ string) {
	id := r.PathValue("id")
	if s.managed != nil && romPattern.MatchString(id) {
		var key string
		err := s.managed.db.QueryRowContext(r.Context(), `SELECT r.object_key FROM fc_catalog_games g
			JOIN fc_catalog_roms r ON r.sha=g.current_rom WHERE r.sha=? AND g.published`, id).Scan(&key)
		if errors.Is(err, sql.ErrNoRows) {
			fail(w, 404, "game not found")
			return
		}
		s.redirectCatalogAsset(w, r, key, err)
		return
	}
	if !romPattern.MatchString(id) || s.catalog == nil {
		fail(w, http.StatusNotFound, "game not found")
		return
	}
	game, exists := s.catalog.byID[id]
	if !exists {
		fail(w, http.StatusNotFound, "game not found")
		return
	}
	data, err := s.catalog.readROM(game.file)
	if err != nil || romID(data) != id {
		fail(w, http.StatusConflict, "catalog changed; reload the service")
		return
	}
	w.Header().Set("Content-Type", "application/octet-stream")
	w.Header().Set("X-Content-Type-Options", "nosniff")
	http.ServeContent(w, r, "game.nes", time.Time{}, bytes.NewReader(data))
}

func (s service) downloadBIOS(w http.ResponseWriter, r *http.Request, _ string) {
	id := r.PathValue("id")
	if s.managed == nil || !romPattern.MatchString(id) {
		fail(w, http.StatusNotFound, "BIOS not found")
		return
	}
	var key string
	err := s.managed.db.QueryRowContext(r.Context(), `SELECT b.object_key
		FROM fc_catalog_games g
		JOIN catalog_platform_assets b ON b.platform=g.platform AND b.kind=?
		WHERE g.current_rom=? AND g.published`, platformAssetBio, id).Scan(&key)
	if errors.Is(err, sql.ErrNoRows) {
		fail(w, http.StatusNotFound, "BIOS not found")
		return
	}
	s.redirectCatalogAsset(w, r, key, err)
}
