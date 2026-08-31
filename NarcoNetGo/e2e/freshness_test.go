//go:build e2e

package e2e

import (
	"os"
	"path/filepath"
	"testing"
	"time"
)

// What the server serves changes while it is running, and what it never serves at all.
//
// Both are claims nothing below this level can settle. The first turns on a file watcher invalidating
// a cache across a bind mount, neither of which exists in a unit test; the second on exclusions the
// config adds to itself, which only matter once a real client compares a real listing.

// serve writes a file into the tree the server serves, at a game-root-relative path.
func serve(t *testing.T, relative, contents string) {
	t.Helper()

	if err := writeFile(filepath.Join("server", filepath.FromSlash(relative)), contents); err != nil {
		t.Fatalf("writing %s on the server: %v", relative, err)
	}
}

func unserve(t *testing.T, relative string) {
	t.Helper()

	if err := os.Remove(filepath.Join("server", filepath.FromSlash(relative))); err != nil && !os.IsNotExist(err) {
		t.Fatalf("removing %s from the server: %v", relative, err)
	}
}

func TestAChangeOnTheServerReachesTheNextSync(t *testing.T) {
	// The watcher is the fast path and the cache age is the backstop. This waits well inside the
	// backstop, so what it proves is that the watcher noticed — not that a stale entry expired.
	const changed = "the copy the admin put there afterwards"

	game := newInstall(t)
	game.run()

	if got := game.read(volatilePath); got != volatileFirst {
		t.Fatalf("precondition: got %q, want the copy the server started with", got)
	}

	serve(t, volatilePath, changed)

	t.Cleanup(func() { serve(t, volatilePath, volatileFirst) })

	// The watcher debounces, so the first sync after the write may still be answered from the entry
	// it is about to invalidate. Retried rather than slept through once, and bounded well under the
	// cache's own expiry so the expiry cannot be what makes this pass.
	deadline := time.Now().Add(20 * time.Second)

	for {
		game.run()

		if game.read(volatilePath) == changed {
			return
		}

		if time.Now().After(deadline) {
			t.Fatalf("a file changed on the server never reached the client: it still holds %q",
				game.read(volatilePath))
		}

		time.Sleep(time.Second)
	}
}

func TestTheServersOwnTransientFilesAreNeverServed(t *testing.T) {
	// NarcoNet writes both while installing: '.part' for a download in progress, '.narconet_old' for
	// a file it could not replace because something had it open. ConfigService excludes them without
	// being asked, because they are its own state rather than anything an admin chose to distribute.
	//
	// A '.part' reaching a client is a half-written file presented as a mod. A '.narconet_old' is
	// tidier and still wrong: every client accumulates a copy of whatever the server could not
	// overwrite, and with deletions on will keep trying to remove its own.
	transient := []string{
		"BepInEx/plugins/AlphaMod/Alpha.dll.narconet_old",
		"BepInEx/plugins/AlphaMod/Alpha.dll.part",
	}

	for _, path := range transient {
		serve(t, path, "server-side leftovers")
	}

	t.Cleanup(func() {
		for _, path := range transient {
			unserve(t, path)
		}
	})

	game := newInstall(t)
	game.run()

	for _, path := range transient {
		if game.exists(path) {
			t.Errorf("%s reached a client", path)
		}
	}

	// The file it is a leftover of still syncs, so this is not passing because the whole folder was
	// withheld.
	if !game.exists("BepInEx/plugins/AlphaMod/Alpha.dll") {
		t.Error("the mod those leftovers belong to should still sync")
	}
}
