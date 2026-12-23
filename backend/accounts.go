package main

import (
	"context"
	"crypto/rand"
	"crypto/sha256"
	"crypto/subtle"
	"database/sql"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net"
	"net/http"
	"regexp"
	"strings"
	"sync"
	"time"
	"unicode/utf8"

	"github.com/go-sql-driver/mysql"
	"github.com/mattn/go-sqlite3"
	"golang.org/x/crypto/argon2"
	"golang.org/x/time/rate"
)

const sessionLifetime = 30 * 24 * time.Hour

var usernamePattern = regexp.MustCompile(`^[a-z0-9_]{3,32}$`)
var legacyAccountPattern = regexp.MustCompile(`^[A-Za-z0-9_-]{1,64}$`)

type userAccount struct {
	ID       string `json:"id"`
	Username string `json:"username"`
}

func (user userAccount) saveOwner() string { return "user:" + user.ID }

type accountSession struct {
	User      userAccount `json:"user"`
	Session   string      `json:"session"`
	ExpiresAt int64       `json:"expiresAt"`
}

type credentialsInput struct {
	Username string `json:"username"`
	Password string `json:"password"`
}

type authClient struct {
	limiter  *rate.Limiter
	lastSeen time.Time
}

type authLimiter struct {
	mu      sync.Mutex
	clients map[string]authClient
	workers chan struct{}
}

func (limit *authLimiter) allow(addr string) bool {
	host, _, err := net.SplitHostPort(addr)
	if err != nil {
		host = addr
	}
	now := time.Now()
	limit.mu.Lock()
	defer limit.mu.Unlock()
	client, exists := limit.clients[host]
	if !exists {
		if len(limit.clients) >= 4096 {
			for key, entry := range limit.clients {
				if now.Sub(entry.lastSeen) > 10*time.Minute {
					delete(limit.clients, key)
				}
			}
			if len(limit.clients) >= 4096 {
				return false
			}
		}
		client.limiter = rate.NewLimiter(rate.Every(3*time.Second), 15)
	}
	client.lastSeen = now
	limit.clients[host] = client
	return client.limiter.AllowN(now, 1)
}

func (s service) registerAccountRoutes(mux *http.ServeMux) {
	limit := &authLimiter{clients: make(map[string]authClient), workers: make(chan struct{}, 4)}
	mux.HandleFunc("POST /v1/auth/register", limit.wrap(s.register))
	mux.HandleFunc("POST /v1/auth/login", limit.wrap(s.login))
	mux.HandleFunc("POST /v1/auth/logout", s.withSession(func(w http.ResponseWriter, r *http.Request, _ userAccount, digest [32]byte) {
		if _, err := s.accountsDB().ExecContext(r.Context(), "DELETE FROM user_sessions WHERE digest = ?", digest[:]); err != nil {
			fail(w, 500, "could not end session")
			return
		}
		w.WriteHeader(http.StatusNoContent)
	}))
	mux.HandleFunc("GET /v1/account", s.withSession(func(w http.ResponseWriter, _ *http.Request, user userAccount, _ [32]byte) {
		writeJSON(w, 200, user)
	}))
}

func (limit *authLimiter) wrap(next func(http.ResponseWriter, *http.Request, credentialsInput)) http.HandlerFunc {
	return func(w http.ResponseWriter, r *http.Request) {
		w.Header().Set("Cache-Control", "no-store")
		if !limit.allow(r.RemoteAddr) {
			w.Header().Set("Retry-After", "3")
			fail(w, 429, "too many authentication requests")
			return
		}
		decoder := json.NewDecoder(http.MaxBytesReader(w, r.Body, 2048))
		decoder.DisallowUnknownFields()
		var input credentialsInput
		if decoder.Decode(&input) != nil || decoder.Decode(new(json.RawMessage)) != io.EOF {
			fail(w, 400, "invalid credentials document")
			return
		}
		input.Username = strings.ToLower(strings.TrimSpace(input.Username))
		if !usernamePattern.MatchString(input.Username) || !utf8.ValidString(input.Password) ||
			utf8.RuneCountInString(input.Password) < 8 || len(input.Password) > 128 {
			fail(w, 400, "invalid username or password format")
			return
		}
		select {
		case limit.workers <- struct{}{}:
			defer func() { <-limit.workers }()
		default:
			w.Header().Set("Retry-After", "3")
			fail(w, 429, "authentication busy")
			return
		}
		next(w, r, input)
	}
}

func passwordHash(password string, salt []byte) []byte {
	return argon2.IDKey([]byte(password), salt, 2, 19*1024, 1, 32)
}

func (s service) register(w http.ResponseWriter, r *http.Request, input credentialsInput) {
	user := userAccount{ID: hex.EncodeToString(newRandomBytes(16)), Username: input.Username}
	salt := newRandomBytes(16)
	hash := passwordHash(input.Password, salt)
	session, digest := newSession(user)
	ctx := r.Context()
	tx, err := s.accountsDB().BeginTx(ctx, nil)
	if err != nil {
		fail(w, 500, "could not register")
		return
	}
	defer tx.Rollback()
	_, err = tx.ExecContext(ctx, "INSERT INTO users(id, username, salt, password_hash) VALUES(?, ?, ?, ?)",
		user.ID, user.Username, salt, hash)
	var sqliteErr sqlite3.Error
	if isMySQLDuplicate(err) || (errors.As(err, &sqliteErr) && sqliteErr.ExtendedCode == sqlite3.ErrConstraintUnique) {
		fail(w, 409, "username already registered")
		return
	}
	if err != nil {
		fail(w, 500, "could not register")
		return
	}
	_, err = tx.ExecContext(ctx, "INSERT INTO user_sessions(digest, user_id, expires_at) VALUES(?, ?, ?)", digest[:], user.ID, session.ExpiresAt)
	if err != nil || tx.Commit() != nil {
		fail(w, 500, "could not register")
		return
	}
	writeJSON(w, 201, session)
}

func isMySQLDuplicate(err error) bool {
	var mysqlErr *mysql.MySQLError
	return errors.As(err, &mysqlErr) && mysqlErr.Number == 1062
}

func (s service) login(w http.ResponseWriter, r *http.Request, input credentialsInput) {
	user := userAccount{Username: input.Username}
	var salt, hash []byte
	db := s.accountsDB()
	err := db.QueryRowContext(r.Context(), "SELECT id, salt, password_hash FROM users WHERE username = ?", user.Username).
		Scan(&user.ID, &salt, &hash)
	if errors.Is(err, sql.ErrNoRows) {
		salt, hash = make([]byte, 16), make([]byte, 32)
	} else if err != nil {
		fail(w, 500, "could not sign in")
		return
	}
	if subtle.ConstantTimeCompare(passwordHash(input.Password, salt), hash) != 1 || user.ID == "" {
		fail(w, 401, "incorrect username or password")
		return
	}
	session, digest := newSession(user)
	_, err = db.ExecContext(r.Context(), `INSERT INTO user_sessions(digest, user_id, expires_at) VALUES(?, ?, ?)`,
		digest[:], user.ID, session.ExpiresAt)
	if err != nil {
		fail(w, 500, "could not sign in")
		return
	}
	// Sessions may expire while a device is offline. Remove expired rows as users sign in.
	_, _ = db.ExecContext(r.Context(), "DELETE FROM user_sessions WHERE expires_at <= ?", time.Now().UnixMilli())
	writeJSON(w, 200, session)
}

func newRandomBytes(size int) []byte {
	data := make([]byte, size)
	rand.Read(data)
	return data
}

func newSession(user userAccount) (accountSession, [32]byte) {
	secret := hex.EncodeToString(newRandomBytes(32))
	return accountSession{User: user, Session: secret, ExpiresAt: time.Now().Add(sessionLifetime).UnixMilli()}, sha256.Sum256([]byte(secret))
}

func (s service) withSession(next func(http.ResponseWriter, *http.Request, userAccount, [32]byte)) http.HandlerFunc {
	return func(w http.ResponseWriter, r *http.Request) {
		w.Header().Set("Cache-Control", "no-store")
		secret, ok := strings.CutPrefix(r.Header.Get("Authorization"), "Bearer ")
		if !ok || !romPattern.MatchString(secret) {
			fail(w, 401, "sign in required")
			return
		}
		digest := sha256.Sum256([]byte(secret))
		var user userAccount
		err := s.accountsDB().QueryRowContext(r.Context(), `SELECT users.id, users.username FROM user_sessions
			JOIN users ON users.id = user_sessions.user_id WHERE digest = ? AND expires_at > ?`,
			digest[:], time.Now().UnixMilli()).Scan(&user.ID, &user.Username)
		if errors.Is(err, sql.ErrNoRows) {
			fail(w, 401, "sign in required")
			return
		}
		if err != nil {
			fail(w, 500, "could not verify session")
			return
		}
		next(w, r, user, digest)
	}
}

func (s service) importLegacySaves(ctx context.Context, legacy, username string) (int64, error) {
	username = strings.ToLower(strings.TrimSpace(username))
	if !legacyAccountPattern.MatchString(legacy) || !usernamePattern.MatchString(username) {
		return 0, errors.New("invalid legacy account or username")
	}
	var user userAccount
	if err := s.accountsDB().QueryRowContext(ctx, "SELECT id FROM users WHERE username = ?", username).Scan(&user.ID); err != nil {
		return 0, fmt.Errorf("find registered user: %w", err)
	}
	result, err := s.db.ExecContext(ctx, `INSERT INTO saves(account, id, rom, slot, metadata, payload)
		SELECT ?, id, rom, slot, metadata, payload FROM saves WHERE account = ? ORDER BY seq
		ON CONFLICT(account, id) DO NOTHING`, user.saveOwner(), legacy)
	if err != nil {
		return 0, err
	}
	return result.RowsAffected()
}
