package main

import (
	"encoding/hex"
	"net/http"
	"regexp"
	"sync"
	"time"

	"github.com/gorilla/websocket"
)

const (
	maxRelayRooms = 128
	relayWait     = 5 * time.Minute
	relayPongWait = 45 * time.Second
	relayWrite    = 5 * time.Second
)

var relayCodePattern = regexp.MustCompile(`^[0-9a-f]{16}$`)
var relayUpgrader = websocket.Upgrader{HandshakeTimeout: relayWrite}

type relayPeer struct {
	user     string
	attached bool
	frames   chan []byte
}

func newRelayPeer(user string) *relayPeer {
	return &relayPeer{user: user, frames: make(chan []byte, 32)}
}

type relayRoom struct {
	code  string
	host  *relayPeer
	guest *relayPeer
	ready chan struct{}
	done  chan struct{}
	stop  sync.Once
}

func (room *relayRoom) close() {
	room.stop.Do(func() { close(room.done) })
}

type relayRooms struct {
	mu    sync.Mutex
	codes map[string]*relayRoom
	users map[string]*relayRoom
}

func (s service) registerRelayRoutes(mux *http.ServeMux) {
	rooms := &relayRooms{codes: make(map[string]*relayRoom), users: make(map[string]*relayRoom)}
	mux.HandleFunc("GET /v1/netplay/host", s.withSession(rooms.host))
	mux.HandleFunc("GET /v1/netplay/rooms/{code}", s.withSession(rooms.join))
}

func (rooms *relayRooms) create(user string) (*relayRoom, int) {
	rooms.mu.Lock()
	defer rooms.mu.Unlock()
	if rooms.users[user] != nil {
		return nil, http.StatusConflict
	}
	if len(rooms.codes) >= maxRelayRooms {
		return nil, http.StatusServiceUnavailable
	}
	code := hex.EncodeToString(newRandomBytes(8))
	for rooms.codes[code] != nil {
		code = hex.EncodeToString(newRandomBytes(8))
	}
	room := &relayRoom{code: code, host: newRelayPeer(user), ready: make(chan struct{}), done: make(chan struct{})}
	rooms.codes[code] = room
	rooms.users[user] = room
	return room, 0
}

func (rooms *relayRooms) reserve(code, user string) (*relayRoom, *relayPeer, int) {
	rooms.mu.Lock()
	defer rooms.mu.Unlock()
	room := rooms.codes[code]
	if room == nil {
		return nil, nil, http.StatusNotFound
	}
	select {
	case <-room.done:
		return nil, nil, http.StatusNotFound
	default:
	}
	if room.guest != nil || rooms.users[user] != nil {
		return nil, nil, http.StatusConflict
	}
	peer := newRelayPeer(user)
	room.guest = peer
	rooms.users[user] = room
	return room, peer, 0
}

func (rooms *relayRooms) unreserve(room *relayRoom, peer *relayPeer) {
	rooms.mu.Lock()
	defer rooms.mu.Unlock()
	if rooms.codes[room.code] == room && room.guest == peer {
		room.guest = nil
		delete(rooms.users, peer.user)
	}
}

func (rooms *relayRooms) remove(room *relayRoom) {
	room.close()
	rooms.mu.Lock()
	defer rooms.mu.Unlock()
	if rooms.codes[room.code] != room {
		return
	}
	delete(rooms.codes, room.code)
	delete(rooms.users, room.host.user)
	if room.guest != nil {
		delete(rooms.users, room.guest.user)
	}
}

func (rooms *relayRooms) attach(room *relayRoom, peer *relayPeer) {
	rooms.mu.Lock()
	defer rooms.mu.Unlock()
	peer.attached = true
	if room.host.attached && room.guest != nil && room.guest.attached {
		close(room.ready)
	}
}

func (rooms *relayRooms) host(w http.ResponseWriter, r *http.Request, user userAccount, _ [32]byte) {
	if !websocket.IsWebSocketUpgrade(r) {
		fail(w, http.StatusUpgradeRequired, "websocket upgrade required")
		return
	}
	room, status := rooms.create(user.ID)
	if room == nil {
		fail(w, status, "unable to create relay room")
		return
	}
	defer rooms.remove(room)
	conn, err := relayUpgrader.Upgrade(w, r, nil)
	if err != nil {
		return
	}
	rooms.serve(room, room.host, conn)
}

func (rooms *relayRooms) join(w http.ResponseWriter, r *http.Request, user userAccount, _ [32]byte) {
	if !websocket.IsWebSocketUpgrade(r) {
		fail(w, http.StatusUpgradeRequired, "websocket upgrade required")
		return
	}
	code := r.PathValue("code")
	if !relayCodePattern.MatchString(code) {
		fail(w, http.StatusNotFound, "relay room not found")
		return
	}
	room, peer, status := rooms.reserve(code, user.ID)
	if peer == nil {
		fail(w, status, "relay room unavailable")
		return
	}
	conn, err := relayUpgrader.Upgrade(w, r, nil)
	if err != nil {
		rooms.unreserve(room, peer)
		return
	}
	defer rooms.remove(room)
	rooms.serve(room, peer, conn)
}

func (rooms *relayRooms) serve(room *relayRoom, peer *relayPeer, conn *websocket.Conn) {
	readerDone := make(chan struct{})
	go func() {
		defer close(readerDone)
		defer room.close()
		relayRead(room, peer, conn)
	}()
	defer func() {
		room.close()
		conn.Close()
		<-readerDone
	}()

	write := func(kind int, body []byte) error {
		if err := conn.SetWriteDeadline(time.Now().Add(relayWrite)); err != nil {
			return err
		}
		return conn.WriteMessage(kind, body)
	}
	if peer == room.host {
		if err := write(websocket.TextMessage, []byte("room:"+room.code)); err != nil {
			return
		}
	}
	rooms.attach(room, peer)
	wait := time.NewTimer(relayWait)
	defer wait.Stop()
	ping := time.NewTicker(relayPongWait / 3)
	defer ping.Stop()

	ready, expires := room.ready, wait.C
	var outbound <-chan []byte
	for {
		select {
		case <-room.done:
			return
		case <-expires:
			conn.WriteControl(websocket.CloseMessage,
				websocket.FormatCloseMessage(websocket.CloseNormalClosure, "room expired"), time.Now().Add(relayWrite))
			return
		case <-ready:
			if err := write(websocket.TextMessage, []byte("ready")); err != nil {
				return
			}
			ready, expires = nil, nil
			wait.Stop()
			outbound = room.host.frames
			if peer == room.host {
				outbound = room.guest.frames
			}
		case <-ping.C:
			if err := conn.WriteControl(websocket.PingMessage, nil, time.Now().Add(relayWrite)); err != nil {
				return
			}
		case data := <-outbound:
			if err := write(websocket.BinaryMessage, data); err != nil {
				return
			}
		}
	}
}

func relayRead(room *relayRoom, peer *relayPeer, conn *websocket.Conn) {
	conn.SetReadLimit(37)
	refresh := func() error { return conn.SetReadDeadline(time.Now().Add(relayPongWait)) }
	conn.SetPongHandler(func(string) error { return refresh() })
	for {
		if err := refresh(); err != nil {
			return
		}
		kind, data, err := conn.ReadMessage()
		if err != nil || kind != websocket.BinaryMessage {
			return
		}
		switch len(data) {
		case 6, 32, 37: // RWL2 input, state digest, and initial handshake.
		default:
			return
		}
		select {
		case peer.frames <- data:
		case <-room.done:
			return
		}
	}
}
