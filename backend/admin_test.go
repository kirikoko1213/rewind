package main

import (
	"crypto/sha256"
	"database/sql"
	"net/http"
	"net/http/httptest"
	"path/filepath"
	"testing"
	"time"
)

func newAdminTestHandler(t *testing.T, token string) (http.Handler, *sql.DB, service) {
	t.Helper()
	db, err := openDB(filepath.Join(t.TempDir(), "admin.sqlite"))
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { db.Close() })
	s := service{db: db, managed: &managedCatalog{}, adminToken: token}
	handler := s.adminAuth(func(w http.ResponseWriter, _ *http.Request) {
		w.WriteHeader(http.StatusOK)
	})
	return handler, db, s
}

func serveAdminRequest(handler http.Handler, request *http.Request) *httptest.ResponseRecorder {
	recorder := httptest.NewRecorder()
	handler.ServeHTTP(recorder, request)
	return recorder
}

func TestAdminLoginSetsThirtyDaySessionCookie(t *testing.T) {
	const token = "admin-test-password"
	handler, db, s := newAdminTestHandler(t, token)

	unauthorized := serveAdminRequest(handler, httptest.NewRequest(http.MethodGet, "/admin", nil))
	if unauthorized.Code != http.StatusUnauthorized ||
		unauthorized.Header().Get("WWW-Authenticate") == "" {
		t.Fatalf("anonymous admin request = %d, want 401 with Basic challenge", unauthorized.Code)
	}

	login := httptest.NewRequest(http.MethodGet, "/admin", nil)
	login.SetBasicAuth("admin", token)
	before := time.Now()
	response := serveAdminRequest(handler, login)
	if response.Code != http.StatusOK {
		t.Fatalf("admin login = %d, want 200", response.Code)
	}
	var session *http.Cookie
	for _, cookie := range response.Result().Cookies() {
		if cookie.Name == adminSessionCookie {
			session = cookie
			break
		}
	}
	if session == nil {
		t.Fatal("admin login did not set a session cookie")
	}
	if !session.HttpOnly || session.SameSite != http.SameSiteLaxMode || session.Path != "/admin" {
		t.Fatalf("insecure admin cookie attributes: %+v", session)
	}
	if session.MaxAge != 30*24*60*60 {
		t.Fatalf("admin cookie MaxAge = %d, want 30 days", session.MaxAge)
	}
	if remaining := session.Expires.Sub(before); remaining < 30*24*time.Hour-2*time.Second ||
		remaining > 30*24*time.Hour+2*time.Second {
		t.Fatalf("admin cookie lifetime = %s, want 30 days", remaining)
	}
	if !romPattern.MatchString(session.Value) {
		t.Fatalf("unexpected session token format: %q", session.Value)
	}

	var storedExpiresAt int64
	digest := sha256.Sum256([]byte(session.Value))
	if err := db.QueryRow("SELECT expires_at FROM admin_sessions WHERE digest = ?", digest[:]).
		Scan(&storedExpiresAt); err != nil {
		t.Fatalf("admin session was not persisted: %v", err)
	}
	expectedExpiresAt := before.Add(adminSessionLifetime).UnixMilli()
	if delta := storedExpiresAt - expectedExpiresAt; delta < -2000 || delta > 2000 {
		t.Fatalf("stored session expiry = %d, bytes off from 30-day expiry by %dms", storedExpiresAt, delta)
	}

	// A new browser request has no Authorization header, only the persistent cookie.
	persisted := httptest.NewRequest(http.MethodGet, "/admin", nil)
	persisted.AddCookie(session)
	if response := serveAdminRequest(handler, persisted); response.Code != http.StatusOK {
		t.Fatalf("cookie-only admin request = %d, want 200", response.Code)
	}

	// Expiring the server-side row must reject the cookie.
	if _, err := db.Exec("UPDATE admin_sessions SET expires_at = ? WHERE digest = ?",
		time.Now().Add(-time.Second).UnixMilli(), digest[:]); err != nil {
		t.Fatal(err)
	}
	expired := httptest.NewRequest(http.MethodGet, "/admin", nil)
	expired.AddCookie(session)
	if response := serveAdminRequest(handler, expired); response.Code != http.StatusUnauthorized {
		t.Fatalf("expired admin cookie = %d, want 401", response.Code)
	}

	// Changing the admin password invalidates sessions issued under the old password.
	freshLogin := httptest.NewRequest(http.MethodGet, "/admin", nil)
	freshLogin.SetBasicAuth("admin", token)
	fresh := serveAdminRequest(handler, freshLogin)
	if fresh.Code != http.StatusOK {
		t.Fatalf("second admin login = %d, want 200", fresh.Code)
	}
	var freshCookie *http.Cookie
	for _, cookie := range fresh.Result().Cookies() {
		if cookie.Name == adminSessionCookie {
			freshCookie = cookie
		}
	}
	if freshCookie == nil {
		t.Fatal("second admin login did not set a session cookie")
	}
	changed := s
	changed.adminToken = "rotated-admin-password"
	changedHandler := changed.adminAuth(func(w http.ResponseWriter, _ *http.Request) {
		w.WriteHeader(http.StatusOK)
	})
	reused := httptest.NewRequest(http.MethodGet, "/admin", nil)
	reused.AddCookie(freshCookie)
	if response := serveAdminRequest(changedHandler, reused); response.Code != http.StatusUnauthorized {
		t.Fatalf("cookie after admin password change = %d, want 401", response.Code)
	}
}

func TestAdminSessionCookieSecureBehindHTTPSProxy(t *testing.T) {
	const token = "admin-test-password"
	handler, _, _ := newAdminTestHandler(t, token)
	login := httptest.NewRequest(http.MethodGet, "/admin", nil)
	login.SetBasicAuth("admin", token)
	login.Header.Set("X-Forwarded-Proto", "https")
	response := serveAdminRequest(handler, login)
	if response.Code != http.StatusOK {
		t.Fatalf("admin login = %d, want 200", response.Code)
	}
	cookies := response.Result().Cookies()
	if len(cookies) == 0 || !cookies[0].Secure {
		t.Fatalf("admin cookie behind HTTPS proxy is not Secure: %+v", cookies)
	}
}
