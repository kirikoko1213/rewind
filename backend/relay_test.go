package main

import (
	"bytes"
	"net/http"
	"net/http/httptest"
	"path/filepath"
	"strings"
	"testing"
	"time"

	"github.com/gorilla/websocket"
)

func TestRelayRoomRequiresAccountsAndForwardsFrames(t *testing.T) {
	db, err := openDB(filepath.Join(t.TempDir(), "relay.sqlite"))
	if err != nil {
		t.Fatal(err)
	}
	defer db.Close()
	handler := (service{db: db}).handler()
	hostAccount := authRequest(t, handler, "register", "relay_host", "test-host-password", http.StatusCreated)
	guestAccount := authRequest(t, handler, "register", "relay_guest", "test-guest-password", http.StatusCreated)
	thirdAccount := authRequest(t, handler, "register", "relay_third", "test-third-password", http.StatusCreated)
	server := httptest.NewTLSServer(handler)
	defer server.Close()

	dial := func(path, token string, want int) *websocket.Conn {
		t.Helper()
		headers := http.Header{}
		if token != "" {
			headers.Set("Authorization", "Bearer "+token)
		}
		dialer := websocket.Dialer{HandshakeTimeout: 3 * time.Second,
			TLSClientConfig: server.Client().Transport.(*http.Transport).TLSClientConfig}
		connection, response, err := dialer.Dial("wss"+strings.TrimPrefix(server.URL, "https")+path, headers)
		if want == http.StatusSwitchingProtocols {
			if err != nil {
				t.Fatalf("could not connect: %v (%v)", err, response)
			}
			t.Cleanup(func() { connection.Close() })
			connection.SetReadDeadline(time.Now().Add(3 * time.Second))
			return connection
		}
		if connection != nil {
			connection.Close()
		}
		if response == nil || response.StatusCode != want {
			t.Fatalf("want HTTP %d, got %v (%v)", want, response, err)
		}
		response.Body.Close()
		return nil
	}
	read := func(connection *websocket.Conn, kind int) []byte {
		t.Helper()
		got, message, err := connection.ReadMessage()
		if err != nil || got != kind {
			t.Fatalf("want message kind %d, got %d (%v)", kind, got, err)
		}
		return message
	}

	const hostPath = "/v1/netplay/host"
	dial(hostPath, "", http.StatusUnauthorized)
	owner := dial(hostPath, hostAccount.Session, http.StatusSwitchingProtocols)
	code, ok := strings.CutPrefix(string(read(owner, websocket.TextMessage)), "room:")
	if !ok || !relayCodePattern.MatchString(code) {
		t.Fatalf("invalid room announcement: %q", code)
	}
	roomPath := "/v1/netplay/rooms/" + code
	dial(roomPath, "", http.StatusUnauthorized)
	dial(roomPath, hostAccount.Session, http.StatusConflict)
	dial(hostPath, hostAccount.Session, http.StatusConflict)

	guest := dial(roomPath, guestAccount.Session, http.StatusSwitchingProtocols)
	for _, connection := range []*websocket.Conn{owner, guest} {
		if got := string(read(connection, websocket.TextMessage)); got != "ready" {
			t.Fatalf("want ready, got %q", got)
		}
	}
	dial(roomPath, thirdAccount.Session, http.StatusConflict)
	for i, from := range []*websocket.Conn{owner, guest} {
		to := []*websocket.Conn{guest, owner}[i]
		packet := []byte{16, 0, 0, 0, byte(i), 1}
		if err := from.WriteMessage(websocket.BinaryMessage, packet); err != nil {
			t.Fatal(err)
		}
		if got := read(to, websocket.BinaryMessage); !bytes.Equal(got, packet) {
			t.Fatalf("relay changed packet: %v", got)
		}
	}

	// A packet outside the gameplay protocol must close the room without being forwarded.
	if err := guest.WriteMessage(websocket.BinaryMessage, []byte{1}); err != nil {
		t.Fatal(err)
	}
	if _, message, err := owner.ReadMessage(); err == nil {
		t.Fatalf("owner received an invalid packet: %v", message)
	}
	dial(roomPath, thirdAccount.Session, http.StatusNotFound)
}
