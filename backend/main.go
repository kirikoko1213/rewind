package main

import (
	"bytes"
	"context"
	"crypto/sha256"
	"database/sql"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"log"
	"net/http"
	"net/netip"
	"os"
	"path/filepath"
	"regexp"
	"strings"
	"time"

	_ "github.com/mattn/go-sqlite3"
)

const maxSave = 4 * 1024 * 1024
const maxDocument = 6 * 1024 * 1024

var (
	romPattern                = regexp.MustCompile(`^[0-9a-f]{64}$`)
	uuidPattern               = regexp.MustCompile(`^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$`)
	commitPattern             = regexp.MustCompile(`^[0-9a-f]{40}$`)
	slotPattern               = regexp.MustCompile(`^(manual-[1-5]|auto-[12]|sram)$`)
	tokenPattern              = regexp.MustCompile(`^[A-Za-z0-9_-]{32,128}$`)
	localAdminPasswordPattern = regexp.MustCompile(`^[A-Za-z0-9_-]{1,128}$`)
	accountPattern            = regexp.MustCompile(`^[A-Za-z0-9_-]{1,64}$`)
)

type saveInfo struct {
	Schema        int    `json:"schema"`
	System        string `json:"system"`
	Core          string `json:"core"`
	ID            string `json:"id"`
	ROM           string `json:"romSha256"`
	Slot          string `json:"slot"`
	CreatedAt     int64  `json:"createdAt"`
	DeviceID      string `json:"deviceId"`
	DeviceName    string `json:"deviceName"`
	CoreRevision  string `json:"coreRevision"`
	Format        string `json:"format"`
	PayloadSHA256 string `json:"payloadSha256"`
}

type save struct {
	saveInfo
	Payload []byte `json:"payload"`
}

func (s save) valid(id string) bool {
	format := "fceumm-libretro-state-v1"
	if s.Slot == "sram" {
		format = "nes-sram-v1"
	}
	digest := sha256.Sum256(s.Payload)
	return s.Schema == 1 && s.System == "fc" && s.Core == "fceumm" &&
		s.ID == id && uuidPattern.MatchString(id) && romPattern.MatchString(s.ROM) &&
		slotPattern.MatchString(s.Slot) && s.CreatedAt > 0 && uuidPattern.MatchString(s.DeviceID) &&
		strings.TrimSpace(s.DeviceName) != "" && len(s.DeviceName) <= 512 &&
		commitPattern.MatchString(s.CoreRevision) && s.Format == format &&
		len(s.Payload) > 0 && len(s.Payload) <= maxSave && hex.EncodeToString(digest[:]) == s.PayloadSHA256
}

type service struct {
	db         *sql.DB
	catalog    *catalog
	managed    *managedCatalog
	adminToken string
	accounts   map[[32]byte]string
}

func parseAccounts(raw string) (map[[32]byte]string, error) {
	entries := map[string]string{}
	if err := json.Unmarshal([]byte(raw), &entries); err != nil {
		return nil, errors.New("FC_SYNC_ACCOUNTS must be a JSON object mapping account names to tokens")
	}
	if len(entries) == 0 {
		return nil, errors.New("configure at least one account in FC_SYNC_ACCOUNTS")
	}
	result := make(map[[32]byte]string, len(entries))
	for account, token := range entries {
		digest := sha256.Sum256([]byte(token))
		if !accountPattern.MatchString(account) || !tokenPattern.MatchString(token) || result[digest] != "" {
			return nil, errors.New("invalid account name, invalid token, or duplicate token in FC_SYNC_ACCOUNTS")
		}
		result[digest] = account
	}
	return result, nil
}

func openDB(path string) (*sql.DB, error) {
	if err := os.MkdirAll(filepath.Dir(path), 0700); err != nil {
		return nil, err
	}
	db, err := sql.Open("sqlite3", path)
	if err != nil {
		return nil, err
	}
	db.SetMaxOpenConns(1)
	_, err = db.Exec(`
		PRAGMA journal_mode = WAL;
		PRAGMA busy_timeout = 5000;
		CREATE TABLE IF NOT EXISTS saves (
			seq INTEGER PRIMARY KEY,
			account TEXT NOT NULL,
			id TEXT NOT NULL,
			rom TEXT NOT NULL,
			slot TEXT NOT NULL,
			metadata BLOB NOT NULL,
			payload BLOB NOT NULL,
			UNIQUE(account, id)
		);
		CREATE INDEX IF NOT EXISTS saves_by_slot ON saves(account, rom, slot, seq DESC);
	`)
	if err != nil {
		db.Close()
		return nil, err
	}
	return db, nil
}

func (s service) handler() http.Handler {
	mux := http.NewServeMux()
	mux.HandleFunc("GET /healthz", func(w http.ResponseWriter, r *http.Request) {
		if err := s.db.PingContext(r.Context()); err != nil {
			fail(w, 503, "database unavailable")
			return
		}
		if s.managed != nil {
			if err := s.managed.db.PingContext(r.Context()); err != nil {
				fail(w, 503, "catalog database unavailable")
				return
			}
		}
		writeJSON(w, 200, map[string]bool{"ok": true})
	})
	mux.HandleFunc("GET /v1/account", s.authorize(func(w http.ResponseWriter, _ *http.Request, account string) {
		writeJSON(w, 200, map[string]string{"account": account})
	}))
	mux.HandleFunc("GET /v1/games", s.authorize(s.listGames))
	mux.HandleFunc("GET /v1/games/{id}/rom", s.authorize(s.downloadGame))
	mux.HandleFunc("GET /v1/games/{id}/cover", s.authorize(s.managedCover))
	mux.HandleFunc("GET /v1/games/{id}/cheats", s.authorize(s.managedCheats))
	s.registerAdmin(mux)
	mux.HandleFunc("GET /v1/saves", s.authorize(s.list))
	mux.HandleFunc("GET /v1/saves/{id}", s.authorize(s.get))
	mux.HandleFunc("PUT /v1/saves/{id}", s.authorize(s.put))
	return mux
}

func (s service) authorize(next func(http.ResponseWriter, *http.Request, string)) http.HandlerFunc {
	return func(w http.ResponseWriter, r *http.Request) {
		w.Header().Set("Cache-Control", "no-store")
		token, ok := strings.CutPrefix(r.Header.Get("Authorization"), "Bearer ")
		account := s.accounts[sha256.Sum256([]byte(token))]
		if !ok || account == "" {
			w.Header().Set("WWW-Authenticate", "Bearer")
			fail(w, 401, "invalid access token")
			return
		}
		next(w, r, account)
	}
}

func (s service) list(w http.ResponseWriter, r *http.Request, account string) {
	rom, slot := r.URL.Query().Get("romSha256"), r.URL.Query().Get("slot")
	if !romPattern.MatchString(rom) || !slotPattern.MatchString(slot) {
		fail(w, 400, "invalid ROM or slot")
		return
	}
	rows, err := s.db.QueryContext(r.Context(), `
		SELECT metadata FROM saves WHERE account = ? AND rom = ? AND slot = ? ORDER BY seq DESC LIMIT 50`,
		account, rom, slot)
	if err != nil {
		fail(w, 500, "could not list saves")
		return
	}
	defer rows.Close()
	records := make([]json.RawMessage, 0)
	for rows.Next() {
		var metadata []byte
		if err := rows.Scan(&metadata); err != nil {
			fail(w, 500, "could not list saves")
			return
		}
		records = append(records, metadata)
	}
	if rows.Err() != nil {
		fail(w, 500, "could not list saves")
		return
	}
	writeJSON(w, 200, map[string][]json.RawMessage{"saves": records})
}

func (s service) get(w http.ResponseWriter, r *http.Request, account string) {
	id := r.PathValue("id")
	if !uuidPattern.MatchString(id) {
		fail(w, 400, "invalid save ID")
		return
	}
	var metadata []byte
	var record save
	err := s.db.QueryRowContext(r.Context(), "SELECT metadata, payload FROM saves WHERE account = ? AND id = ?",
		account, id).Scan(&metadata, &record.Payload)
	if errors.Is(err, sql.ErrNoRows) {
		fail(w, 404, "save not found")
		return
	}
	if err != nil || json.Unmarshal(metadata, &record.saveInfo) != nil {
		fail(w, 500, "could not read save")
		return
	}
	writeJSON(w, 200, record)
}

func (s service) put(w http.ResponseWriter, r *http.Request, account string) {
	id := r.PathValue("id")
	r.Body = http.MaxBytesReader(w, r.Body, maxDocument)
	decoder := json.NewDecoder(r.Body)
	decoder.DisallowUnknownFields()
	var record save
	if err := decoder.Decode(&record); err != nil {
		var limit *http.MaxBytesError
		if errors.As(err, &limit) {
			fail(w, 413, "save document too large")
			return
		}
		fail(w, 400, "invalid save document")
		return
	}
	if decoder.Decode(new(json.RawMessage)) != io.EOF || !record.valid(id) {
		fail(w, 400, "invalid save metadata or payload")
		return
	}
	metadata, err := json.Marshal(record.saveInfo)
	if err != nil {
		fail(w, 500, "could not encode save")
		return
	}
	result, err := s.db.ExecContext(r.Context(), `
		INSERT INTO saves(account, id, rom, slot, metadata, payload) VALUES(?, ?, ?, ?, ?, ?)
		ON CONFLICT(account, id) DO NOTHING`, account, id, record.ROM, record.Slot, metadata, record.Payload)
	if err != nil {
		fail(w, 500, "could not write save")
		return
	}
	count, err := result.RowsAffected()
	if err != nil {
		fail(w, 500, "could not verify save revision")
		return
	}
	if count == 1 {
		writeJSON(w, 201, map[string]string{"id": id})
		return
	}

	var existing []byte
	if err := s.db.QueryRowContext(r.Context(), "SELECT metadata FROM saves WHERE account = ? AND id = ?",
		account, id).Scan(&existing); err != nil {
		fail(w, 500, "could not verify save revision")
		return
	}
	if !bytes.Equal(metadata, existing) {
		fail(w, 409, "save ID already belongs to another revision")
		return
	}
	writeJSON(w, 200, map[string]string{"id": id})
}

func fail(w http.ResponseWriter, status int, message string) {
	writeJSON(w, status, map[string]string{"error": message})
}

func writeJSON(w http.ResponseWriter, status int, data any) {
	w.Header().Set("Content-Type", "application/json")
	w.WriteHeader(status)
	if err := json.NewEncoder(w).Encode(data); err != nil {
		log.Printf("write HTTP response: %v", err)
	}
}

func run() error {
	accounts, err := parseAccounts(os.Getenv("FC_SYNC_ACCOUNTS"))
	if err != nil {
		return err
	}
	addr := os.Getenv("FC_SYNC_ADDR")
	if addr == "" {
		addr = "127.0.0.1:8080"
	}
	adminToken := os.Getenv("FC_ADMIN_TOKEN")
	path := os.Getenv("FC_SYNC_DB")
	if path == "" {
		path = "data/saves.sqlite"
	}
	db, err := openDB(path)
	if err != nil {
		return fmt.Errorf("open SQLite: %w", err)
	}
	defer db.Close()
	var games *catalog
	var managed *managedCatalog
	if dsn := os.Getenv("FC_CATALOG_MYSQL_DSN"); dsn != "" {
		if !validAdminPassword(adminToken, addr, os.Getenv("FC_LOCAL_DEV") == "1") {
			return errors.New("FC_ADMIN_TOKEN must be 32–128 letters, digits, underscores or hyphens (1–128 with the local launcher on loopback)")
		}
		ctx, cancel := context.WithTimeout(context.Background(), 15*time.Second)
		managed, err = loadManagedCatalog(ctx, dsn)
		cancel()
		if err != nil {
			return err
		}
		defer managed.db.Close()
	} else {
		games, err = loadCatalog(os.Getenv("FC_ROM_DIR"))
		if err != nil {
			return fmt.Errorf("load FC catalog: %w", err)
		}
		if games.root != nil {
			defer games.root.Close()
		}
	}
	server := &http.Server{
		Addr: addr, Handler: (service{db: db, catalog: games, managed: managed, adminToken: adminToken, accounts: accounts}).handler(),
		ReadHeaderTimeout: 5 * time.Second, ReadTimeout: 90 * time.Second,
		WriteTimeout: 95 * time.Second, IdleTimeout: 60 * time.Second, MaxHeaderBytes: 16 << 10,
	}
	log.Printf("FC cloud save service listening on %s", addr)
	return server.ListenAndServe()
}

func validAdminPassword(password, addr string, localDev bool) bool {
	if tokenPattern.MatchString(password) {
		return true
	}
	localAddr, err := netip.ParseAddrPort(addr)
	return localDev && err == nil && localAddr.Addr().IsLoopback() && localAdminPasswordPattern.MatchString(password)
}

func main() {
	if err := run(); err != nil {
		log.Fatal(err)
	}
}
