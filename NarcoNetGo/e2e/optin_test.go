//go:build e2e

package e2e

import (
	"encoding/json"
	"os"
	"strings"
	"testing"
)

const (
	optOutPath = "BepInEx/plugins/OptOut"
	optOutFile = "BepInEx/plugins/OptOut/Opt.dll"
	optInPath  = "BepInEx/plugins/OptIn"
	optInFile  = "BepInEx/plugins/OptIn/OptIn.dll"
)

// toggles writes the settings file with the given sync paths switched off. Keyed by path, which is
// how the in-game plugin stores them.
func toggles(off ...string) string {
	body := strings.Builder{}
	body.WriteString("[Synced Paths]\n")

	for _, path := range off {
		body.WriteString(path + " = false\n")
	}

	return body.String()
}

// TestAnOptInPathIsNotSyncedUntilAskedFor is the leak the whole ownership design exists to prevent.
// OptIn/ sits inside the BepInEx/plugins catch-all, so if the server did not attribute its files to
// the opt-in path, the catch-all would serve them to everyone and the toggle would mean nothing.
func TestAnOptInPathIsNotSyncedUntilAskedFor(t *testing.T) {
	game := newInstall(t)
	game.run()

	if game.exists(optInFile) {
		t.Error("an opt-in path must not sync to a client that has not switched it on")
	}

	// The rest of the catch-all still arrives, so this is not just "nothing synced".
	if !game.exists("BepInEx/plugins/BetaMod.dll") {
		t.Error("the rest of BepInEx/plugins should still have synced")
	}
}

func TestAnOptInPathSyncsOnceSwitchedOn(t *testing.T) {
	game := newInstall(t)
	game.clientConfig("[Synced Paths]\n" + optInPath + " = true\n")

	game.run()

	if got := game.read(optInFile); got != "opt-in mod, nobody gets this by default" {
		t.Errorf("switching an opt-in path on should install it, got %q", got)
	}
}

// TestUntickingUninstallsWhatNarcoNetInstalled is the other half of a real switch: off has to mean
// the mod goes away, or the toggle only ever works in one direction.
func TestUntickingUninstallsWhatNarcoNetInstalled(t *testing.T) {
	game := newInstall(t)

	game.run()
	if !game.exists(optOutFile) {
		t.Fatal("the opt-out mod syncs by default, so it should be here before we untick it")
	}

	game.clientConfig(toggles(optOutPath))
	game.run()

	if game.exists(optOutFile) {
		t.Error("unticking a path should uninstall what NarcoNet put there")
	}
}

// TestUntickingLeavesFilesNarcoNetNeverInstalled is why the record exists at all. Everything under
// the path looks removable once the server stops being asked about it; only what NarcoNet actually
// installed is NarcoNet's to delete.
func TestUntickingLeavesFilesNarcoNetNeverInstalled(t *testing.T) {
	game := newInstall(t)
	game.run()

	game.write(optOutPath+"/my-own-settings.cfg", "the player put this here")

	game.clientConfig(toggles(optOutPath))
	output := game.run()

	if game.exists(optOutFile) {
		t.Error("the synced file should have been uninstalled")
	}

	if !game.exists(optOutPath + "/my-own-settings.cfg") {
		t.Fatal("a file NarcoNet never installed must survive the uninstall")
	}

	if got := game.read(optOutPath + "/my-own-settings.cfg"); got != "the player put this here" {
		t.Errorf("the player's file was modified: %q", got)
	}

	if !strings.Contains(output, "not ours and stay") {
		t.Errorf("the run should say which files it left behind, got:\n%s", output)
	}
}

// TestUntickingAPathNarcoNetNeverSyncedRemovesNothing covers the install that had the mod by hand
// before the admin ever offered it. There is no record for the path, so nothing under it is ours.
func TestUntickingAPathNarcoNetNeverSyncedRemovesNothing(t *testing.T) {
	game := newInstall(t)
	game.write(optInPath+"/hand-installed.dll", "installed by hand, long before the server offered it")

	// Opt-in and never switched on, so the first run neither installs nor records it.
	game.run()

	if !game.exists(optInPath + "/hand-installed.dll") {
		t.Fatal("a path NarcoNet has never synced holds nothing of ours to remove")
	}

	if got := game.read(optInPath + "/hand-installed.dll"); got != "installed by hand, long before the server offered it" {
		t.Errorf("the hand-installed file was touched: %q", got)
	}
}

// TestSwitchingBackOnReinstalls proves the switch works in both directions and that forgetting the
// path did not leave the client unable to get it back.
func TestSwitchingBackOnReinstalls(t *testing.T) {
	game := newInstall(t)
	game.run()

	game.clientConfig(toggles(optOutPath))
	game.run()

	if game.exists(optOutFile) {
		t.Fatal("precondition: the mod should be uninstalled at this point")
	}

	game.clientConfig("[Synced Paths]\n")
	game.run()

	if got := game.read(optOutFile); got != "opt-out mod" {
		t.Errorf("switching back on should reinstall the mod, got %q", got)
	}
}

func TestTheInstalledRecordNamesWhatWasSynced(t *testing.T) {
	game := newInstall(t)
	game.run()

	contents, err := os.ReadFile(game.path("NarcoNet_Data/InstalledFiles.json"))
	if err != nil {
		t.Fatalf("the record should exist after a sync: %v", err)
	}

	var record struct {
		Paths map[string][]string `json:"paths"`
	}

	if err := json.Unmarshal(contents, &record); err != nil {
		t.Fatalf("parsing the record: %v", err)
	}

	files, ok := record.Paths[optOutPath]
	if !ok {
		t.Fatalf("the record should cover %q, has %v", optOutPath, record.Paths)
	}

	if len(files) != 1 || files[0] != optOutFile {
		t.Errorf("the record for %q holds %v, want just %q", optOutPath, files, optOutFile)
	}
}

// TestUntickingHonoursTheDeletionSetting: "Delete Removed Files" is the player's blanket "do not
// delete my files" switch, and an uninstall is still a deletion.
func TestUntickingHonoursTheDeletionSetting(t *testing.T) {
	game := newInstall(t)
	game.run()

	game.clientConfig(toggles(optOutPath) + "\n[General]\nDelete Removed Files = false\n")
	game.run()

	if !game.exists(optOutFile) {
		t.Error("with deletions switched off, unticking should not remove anything")
	}
}
