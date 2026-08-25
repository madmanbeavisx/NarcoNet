// Package secret keeps the upload key somewhere better than a file next to the binary.
//
// The system store where there is one — Credential Manager on Windows, Keychain on macOS, the Secret
// Service on Linux. Where there is not, the key lives in memory for the session and the caller is
// told so, because a key silently written to disk is exactly what this exists to avoid.
package secret

import (
	"errors"
	"sync"

	"github.com/zalando/go-keyring"
)

// service is what the key is filed under in the system store.
const service = "NarcoNet"

// Store holds the upload key for one server.
//
// Keyed by server, so an admin of two servers is not made to retype one when they switch.
type Store struct {
	mu       sync.Mutex
	fallback map[string]string

	// durable is false once the system store has refused us, which is a fact worth telling the
	// person rather than discovering at the next start.
	durable bool
	asked   bool
}

// New returns a store that has not yet tried the system keyring.
func New() *Store {
	return &Store{fallback: map[string]string{}, durable: true}
}

// Durable reports whether what Set stored will still be there next time.
//
// Only meaningful after a Get or Set: until one of them has tried, there is nothing to report.
func (s *Store) Durable() bool {
	s.mu.Lock()
	defer s.mu.Unlock()

	return s.durable
}

// Get returns the key held for a server, and whether there is one.
func (s *Store) Get(server string) (string, bool) {
	s.mu.Lock()
	defer s.mu.Unlock()

	if key, err := keyring.Get(service, server); err == nil {
		s.asked, s.durable = true, true

		return key, true
	} else if !errors.Is(err, keyring.ErrNotFound) {
		// Not "no key for this server" but "no store to ask", which is the case worth remembering.
		s.asked, s.durable = true, false
	} else {
		s.asked = true
	}

	key, ok := s.fallback[server]

	return key, ok
}

// Set files a key against a server, in the system store when there is one.
//
// Never returns an error: failing to store a key the caller already has is a reason to say the
// storage is not durable, not a reason to fail whatever the key was for.
func (s *Store) Set(server, key string) {
	s.mu.Lock()
	defer s.mu.Unlock()

	s.asked = true

	if err := keyring.Set(service, server, key); err != nil {
		s.durable = false
		s.fallback[server] = key

		return
	}

	s.durable = true
	delete(s.fallback, server)
}

// Forget drops the key for a server from wherever it is held.
func (s *Store) Forget(server string) {
	s.mu.Lock()
	defer s.mu.Unlock()

	_ = keyring.Delete(service, server)
	delete(s.fallback, server)
}
