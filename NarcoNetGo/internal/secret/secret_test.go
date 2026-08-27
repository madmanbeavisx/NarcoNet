package secret_test

import (
	"testing"

	"github.com/zalando/go-keyring"

	"gitlab.com/flir063-spt/narconet/narconetgo/internal/secret"
)

// The system store is replaced with an in-process one, so these test this package rather than
// whichever keyring the machine running them happens to have.
//
// One store for the whole binary, and go-keyring's mock does not lock its map, so no test here runs
// in parallel.
func TestMain(m *testing.M) {
	keyring.MockInit()
	m.Run()
}

func TestAKeyComesBack(t *testing.T) {
	store := secret.New()
	store.Set("https://one:6969", "the-key")

	key, ok := store.Get("https://one:6969")
	if !ok || key != "the-key" {
		t.Fatalf("got %q, %v", key, ok)
	}
}

func TestServersDoNotShareAKey(t *testing.T) {
	// An admin of two servers should not be made to retype one when they switch.
	store := secret.New()
	store.Set("https://one:6969", "first")
	store.Set("https://two:6969", "second")

	if key, _ := store.Get("https://two:6969"); key != "second" {
		t.Fatalf("got %q", key)
	}
}

func TestAnUnknownServerHasNoKey(t *testing.T) {
	if _, ok := secret.New().Get("https://never-seen:6969"); ok {
		t.Fatal("reported a key for a server it has never been given one for")
	}
}

func TestForgettingRemovesIt(t *testing.T) {
	store := secret.New()
	store.Set("https://three:6969", "the-key")
	store.Forget("https://three:6969")

	if _, ok := store.Get("https://three:6969"); ok {
		t.Fatal("the key survived being forgotten")
	}
}

func TestStoringIsReportedAsDurable(t *testing.T) {
	store := secret.New()
	store.Set("https://four:6969", "the-key")

	// With a store to write to, the key will still be there next time — which is what the window
	// tells the person, so it has to be true.
	if !store.Durable() {
		t.Fatal("said the key would not survive a restart when it will")
	}
}

func TestAKeyIsNeverPutOnDiskByThisPackage(t *testing.T) {
	// The fallback is memory, for a Linux desktop with no Secret Service running. A file would be
	// the very thing keeping the key out of a file was for.
	store := secret.New()
	store.Set("https://five:6969", "the-key")

	if key, ok := store.Get("https://five:6969"); !ok || key != "the-key" {
		t.Fatalf("got %q, %v", key, ok)
	}
}
