//go:build e2e

package e2e

import (
	"os"
	"path/filepath"
	"strings"
	"testing"
)

// 'enabled: auto' — a sync path the admin never switches on, which turns itself on once the files
// it names are on the server.
//
// Three outcomes, and the third is the one worth the machinery. Once this server has served a path,
// disk stops being the question: the files vanishing means the admin has lost sight of them, and
// resolving to off there would tell every client the mod was retired and take it away from all of
// them. It stays on instead, so the empty listing meets the client's full-wipe guard — which
// refuses and says so, rather than obeying.

const (
	autoPresentFile = "BepInEx/plugins/AutoPresent/Auto.dll"
	autoAbsentPath  = "BepInEx/plugins/AutoAbsent"
)

// advertised is the sync paths the server offers, as a client is told about them.
func advertised(t *testing.T) map[string]bool {
	t.Helper()

	var syncPaths []struct {
		Path    string `json:"path"`
		Enabled bool   `json:"enabled"`
	}

	getJSON(t, "/narconet/syncpaths", &syncPaths)

	offered := make(map[string]bool, len(syncPaths))
	for _, syncPath := range syncPaths {
		offered[syncPath.Path] = syncPath.Enabled
	}

	return offered
}

func TestAnAutoPathIsOnWhileItsFilesAreThere(t *testing.T) {
	if enabled, offered := advertised(t)["BepInEx/plugins/AutoPresent"]; !offered || !enabled {
		t.Errorf("an auto path whose files are on the server should be on, offered=%v enabled=%v",
			offered, enabled)
	}

	game := newInstall(t)
	game.run()

	if !game.exists(autoPresentFile) {
		t.Error("an auto path that resolved on should have synced")
	}
}

func TestAnAutoPathIsOffUntilItsFilesArrive(t *testing.T) {
	// Nothing to switch on and nothing to switch off: the admin puts the files there and it starts
	// syncing. Until then it must not reach a client, and must not read as a path gone empty.
	if enabled := advertised(t)["BepInEx/plugins/AutoAbsent"]; enabled {
		t.Error("an auto path this server has never had should not be on")
	}

	game := newInstall(t)
	game.run()

	if game.exists(autoAbsentPath) {
		t.Errorf("%s reached a client the server has nothing under", autoAbsentPath)
	}

	// The catch-all it sits inside still arrives, so this is not simply "nothing synced".
	if !game.exists("BepInEx/plugins/BetaMod.dll") {
		t.Error("the rest of BepInEx/plugins should still have synced")
	}
}

func TestAnAutoPathStaysOnOnceServedEvenIfItsFilesVanish(t *testing.T) {
	// A client takes the mod while the files are there. Then they disappear from the server — a
	// moved install, a wrong NARCONET_SERVER_DIR — and the server is restarted, which is when auto
	// paths are resolved. Off would mean every client that has this mod loses it.
	game := newInstall(t)
	game.run()

	if !game.exists(autoPresentFile) {
		t.Fatal("precondition: the mod should have synced while its files were on the server")
	}

	served := filepath.Join("server", filepath.FromSlash("BepInEx/plugins/AutoPresent"))

	kept, err := os.ReadFile(filepath.Join("server", filepath.FromSlash(autoPresentFile)))
	if err != nil {
		t.Fatalf("reading the served mod: %v", err)
	}

	t.Cleanup(func() {
		if err := writeFile(filepath.Join("server", filepath.FromSlash(autoPresentFile)), string(kept)); err != nil {
			t.Errorf("restoring the served mod: %v", err)
		}

		restartServer(t)
	})

	if err := os.RemoveAll(served); err != nil {
		t.Fatalf("removing the served mod: %v", err)
	}

	restartServer(t)

	if enabled := advertised(t)["BepInEx/plugins/AutoPresent"]; !enabled {
		t.Fatal("a path this server has served must stay on when its files go, or every client loses the mod")
	}

	// On with nothing behind it is an empty listing, which is what the full-wipe guard is for. The
	// client keeps what it has and says why, rather than obeying an answer the server did not mean.
	output := game.run()

	if !game.exists(autoPresentFile) {
		t.Error("the client deleted a mod because the server lost sight of its files")
	}

	if !strings.Contains(output, "refusing to delete") {
		t.Errorf("the refusal should be reported, got:\n%s", output)
	}
}
