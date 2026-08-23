//go:build e2e

package e2e

import (
	"strings"
	"testing"
)

// NarcoNet_Data is the client's own folder: the record of what it installed, staged updates waiting
// for a restart, the standalone client's settings. None of it exists on the server, and none of it
// should — it is per-install state, not content.
//
// Nothing stops an admin pointing a sync path at it, though, and the e2e config does exactly that.
// Without protection every file in there reads as "local file the server does not have", which is
// the definition of a removal. Losing InstalledFiles.json is the worst of them: it is what licenses
// an uninstall, so a client that lost it silently stops being able to remove anything ever again —
// and it is written at the end of a sync, so the very next run is when it would go.
const (
	installedRecord = "NarcoNet_Data/InstalledFiles.json"
	serverNote      = "NarcoNet_Data/ServerNote.txt"
)

func TestTheInstalledRecordSurvivesTheNextSync(t *testing.T) {
	game := newInstall(t)

	game.run()
	if !game.exists(installedRecord) {
		t.Fatal("precondition: the first sync should have written the record")
	}

	before := game.read(installedRecord)

	// The run that would delete it: the record now exists locally, the server has never heard of it,
	// and a sync path covers the folder it is in.
	game.run()

	if !game.exists(installedRecord) {
		t.Fatal("the installed-files record was deleted by a sync — uninstalls would stop working from here")
	}

	if got := game.read(installedRecord); got != before {
		t.Errorf("the record was rewritten by the sync:\n got: %s\nwant: %s", got, before)
	}
}

func TestTheClientsOwnDataFolderIsNeverTouched(t *testing.T) {
	game := newInstall(t)
	game.run()

	// Everything NarcoNet keeps in there, plus a file only the standalone client writes.
	game.write("NarcoNet_Data/NarcoNetSync.ini", "; this install's own settings\n")
	game.localExclusions("BepInEx/plugins/Something/")

	game.run()

	for _, path := range []string{
		installedRecord,
		"NarcoNet_Data/NarcoNetSync.ini",
		"NarcoNet_Data/Exclusions.json",
	} {
		if !game.exists(path) {
			t.Errorf("%s was deleted: the client's own state is not the server's to remove", path)
		}
	}

	if got := game.read("NarcoNet_Data/NarcoNetSync.ini"); got != "; this install's own settings\n" {
		t.Errorf("NarcoNetSync.ini was modified: %q", got)
	}
}

// The folder is off-limits in both directions, and that includes a file the server genuinely holds
// there. Protecting only the names NarcoNet writes today would leave a list to keep in step with
// every new state file, and forgetting one is silent data loss. The whole folder is NarcoNet's
// namespace on the client; the server has no business in it, and the admin is told so at startup.
func TestAFileTheServerHoldsInThatFolderIsNotSynced(t *testing.T) {
	game := newInstall(t)
	game.run()

	if game.exists(serverNote) {
		t.Error("the client's own data folder is off-limits, so nothing is delivered into it either")
	}
}

func TestTheDataFolderIsNotReportedAsChangingEveryRun(t *testing.T) {
	// If the client's own files were being deleted and rewritten each run, the sync would never
	// settle — and "already in step" is what the in-game client relies on to not prompt forever.
	game := newInstall(t)
	game.run()

	output := game.run()
	if !strings.Contains(output, "Already in step with the server") {
		t.Errorf("a second run should find nothing outstanding, got:\n%s", output)
	}
}
