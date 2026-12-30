package main

import (
	"bytes"
	"encoding/json"
	"net/http"
	"net/http/httptest"
	"strings"
	"testing"
	"time"

	"gamesimulation/backend/internal/testmysql"

	"github.com/gorilla/websocket"
)

func TestRelayRoomRequiresAccountsAndForwardsFrames(t *testing.T) {
	db := testmysql.Open(t)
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

	const gameID = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef"
	const hostPath = "/v1/netplay/host?gameId=" + gameID + "&gameTitle=Metal%20Slug&cheatSummary=Infinite%20time%20%2B%20bombs"
	listRooms := func(token string, want int) []relayRoomInfo {
		t.Helper()
		request, err := http.NewRequest(http.MethodGet, server.URL+"/v1/netplay/rooms", nil)
		if err != nil {
			t.Fatal(err)
		}
		if token != "" {
			request.Header.Set("Authorization", "Bearer "+token)
		}
		response, err := server.Client().Do(request)
		if err != nil {
			t.Fatal(err)
		}
		defer response.Body.Close()
		if response.StatusCode != want {
			t.Fatalf("list rooms: got HTTP %d, want %d", response.StatusCode, want)
		}
		if want != http.StatusOK {
			return nil
		}
		var document struct {
			Rooms []relayRoomInfo `json:"rooms"`
		}
		if err := json.NewDecoder(response.Body).Decode(&document); err != nil {
			t.Fatal(err)
		}
		return document.Rooms
	}
	listRooms("", http.StatusUnauthorized)
	if rooms := listRooms(guestAccount.Session, http.StatusOK); len(rooms) != 0 {
		t.Fatalf("expected empty lobby, got %+v", rooms)
	}
	dial(hostPath, "", http.StatusUnauthorized)
	owner := dial(hostPath, hostAccount.Session, http.StatusSwitchingProtocols)
	code, ok := strings.CutPrefix(string(read(owner, websocket.TextMessage)), "room:")
	if !ok || !relayCodePattern.MatchString(code) {
		t.Fatalf("invalid room announcement: %q", code)
	}
	if rooms := listRooms(guestAccount.Session, http.StatusOK); len(rooms) != 1 ||
		rooms[0].ID != code || rooms[0].GameID != gameID || rooms[0].GameTitle != "Metal Slug" ||
		rooms[0].Host != hostAccount.User.Username || rooms[0].CreatedAt <= 0 || rooms[0].CheatSummary != "Infinite time + bombs" {
		t.Fatalf("unexpected lobby rooms: %+v", rooms)
	}
	roomPath := "/v1/netplay/rooms/" + code
	dial(roomPath, "", http.StatusUnauthorized)
	dial(roomPath, hostAccount.Session, http.StatusConflict)
	dial(hostPath, hostAccount.Session, http.StatusConflict)

	guest := dial(roomPath, guestAccount.Session, http.StatusSwitchingProtocols)
	if rooms := listRooms(thirdAccount.Session, http.StatusOK); len(rooms) != 0 {
		t.Fatalf("a joined room must leave the lobby: %+v", rooms)
	}
	for _, connection := range []*websocket.Conn{owner, guest} {
		if got := string(read(connection, websocket.TextMessage)); got != "ready" {
			t.Fatalf("want ready, got %q", got)
		}
	}
	// Entertainment rooms exchange fixed-size cheat configuration through the same relay.
	config := make([]byte, relayReadMax)
	copy(config, "RWC1")
	config[4] = 1
	config[8] = 42
	if err := owner.WriteMessage(websocket.BinaryMessage, config); err != nil {
		t.Fatal(err)
	}
	if got := read(guest, websocket.BinaryMessage); !bytes.Equal(got, config) {
		t.Fatal("relay changed cheat configuration from host")
	}
	clear(config[4:])
	if err := guest.WriteMessage(websocket.BinaryMessage, config); err != nil {
		t.Fatal(err)
	}
	if got := read(owner, websocket.BinaryMessage); !bytes.Equal(got, config) {
		t.Fatal("relay changed cheat configuration from guest")
	}
	copy(config, "RWC1SYN\x01")
	if err := owner.WriteMessage(websocket.BinaryMessage, config); err != nil {
		t.Fatal(err)
	}
	if got := read(guest, websocket.BinaryMessage); !bytes.Equal(got, config) {
		t.Fatal("relay changed resynchronization snapshot")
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

func TestRelayLobbyListsOnlyWaitingRooms(t *testing.T) {
	rooms := &relayRooms{codes: make(map[string]*relayRoom), users: make(map[string]*relayRoom)}
	host := userAccount{ID: strings.Repeat("1", 32), Username: "relay_host"}
	guest := userAccount{ID: strings.Repeat("2", 32), Username: "relay_guest"}
	gameID := strings.Repeat("a", 64)
	room, status := rooms.create(host, gameID, "Metal Slug", "")
	if room == nil || status != 0 {
		t.Fatalf("create room: status %d", status)
	}
	if list := rooms.list(); len(list) != 0 {
		t.Fatalf("unattached room must not be listed: %+v", list)
	}
	rooms.attach(room, room.host)
	list := rooms.list()
	if len(list) != 1 || list[0].ID != room.code || list[0].GameID != gameID ||
		list[0].GameTitle != "Metal Slug" || list[0].Host != host.Username || list[0].CreatedAt <= 0 ||
		list[0].CheatSummary != "" {
		t.Fatalf("unexpected lobby rooms: %+v", list)
	}
	if _, duplicate := rooms.create(userAccount{ID: host.ID, Username: host.Username}, gameID, "Other", "x"); duplicate != http.StatusConflict {
		t.Fatalf("same account must not create two rooms: %d", duplicate)
	}
	if _, _, conflict := rooms.reserve(room.code, host); conflict != http.StatusConflict {
		t.Fatalf("host must not join its own room: %d", conflict)
	}
	if _, peer, status := rooms.reserve(room.code, guest); peer == nil || status != 0 {
		t.Fatalf("guest could not reserve room: %d", status)
	}
	if list := rooms.list(); len(list) != 0 {
		t.Fatalf("reserved room must leave the lobby: %+v", list)
	}
	rooms.remove(room)
	if len(rooms.codes) != 0 || rooms.users[host.ID] != nil || rooms.users[guest.ID] != nil {
		t.Fatalf("room removal left stale entries: codes=%d users=%d", len(rooms.codes), len(rooms.users))
	}
	if title, ok := splitRoomTitle("  "); !ok || title == "" {
		t.Fatalf("empty title fallback failed: %q %t", title, ok)
	}
	if _, ok := splitRoomTitle(strings.Repeat("长", 161)); ok {
		t.Fatal("overlong room title accepted")
	}
	if summary, ok := splitRoomCheatSummary(" 无限生命、无限时间 "); !ok || summary != "无限生命、无限时间" {
		t.Fatalf("valid cheat summary rejected: %q %t", summary, ok)
	}
	if _, ok := splitRoomCheatSummary(strings.Repeat("长", 161)); ok {
		t.Fatal("overlong cheat summary accepted")
	}
	if _, ok := splitRoomCheatSummary("a\nb"); ok {
		t.Fatal("control characters in cheat summary accepted")
	}
}
