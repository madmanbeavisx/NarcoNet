//go:build e2e

package e2e

import (
	"strings"
	"testing"
)

// Syncing BepInEx/config is a supported thing to want — a mod only behaves if the whole server
// agrees on its bot difficulty or loot tables. But BepInEx names every plugin's settings file after
// its GUID, so NarcoNet's own lands in the same folder, and that one holds the player's sync-path
// choices. The server has no copy of it, which makes it a local file the server does not have —
// a removal. Losing it resets every choice at once, and with opt-in paths that silently installs
// mods the player declined.
const (
	pluginSettings = "BepInEx/config/com.madmanbeavis.narconet.cfg"
	legacySettings = "BepInEx/config/com.madmanbeavis.narconet.client.cfg"
	sharedSetting  = "BepInEx/config/SharedMod.cfg"
)

func TestAModSettingFileSyncs(t *testing.T) {
	game := newInstall(t)
	game.run()

	if got := game.read(sharedSetting); got != "difficulty=hard" {
		t.Errorf("a mod setting the server holds should sync, got %q", got)
	}
}

func TestTheClientsOwnSettingsSurviveAConfigSync(t *testing.T) {
	game := newInstall(t)

	// The player has switched a sync path off. That choice lives in the file about to be at risk.
	game.clientConfig(toggles(optOutPath))
	game.run()

	if !game.exists(pluginSettings) {
		t.Fatal("NarcoNet's own settings file was deleted by a config sync")
	}

	if got := game.read(pluginSettings); got != toggles(optOutPath) {
		t.Errorf("the player's choices were overwritten:\n got: %q\nwant: %q", got, toggles(optOutPath))
	}

	// And the choice still took effect, which is the thing that actually matters to the player.
	if game.exists(optOutFile) {
		t.Error("the unticked path should still have been uninstalled")
	}
}

func TestTheLegacySettingsFileIsAlsoSpared(t *testing.T) {
	// Releases up to 1.2.1 named it after a suffixed GUID, and those files are still on disk.
	game := newInstall(t)
	game.write(legacySettings, "[Synced Paths]\n")

	game.run()

	if !game.exists(legacySettings) {
		t.Error("the pre-1.2.1 settings file must be spared too")
	}
}

func TestAConfigSyncSettles(t *testing.T) {
	// If our own settings file were being deleted and rewritten each run, this would never settle —
	// and the in-game client would prompt for a restart forever.
	game := newInstall(t)
	game.clientConfig(toggles())
	game.run()

	if out := game.run(); !strings.Contains(out, "Already in step with the server") {
		t.Errorf("a second run should find nothing outstanding, got:\n%s", out)
	}
}
