package installed_test

import (
	"os"
	"path/filepath"
	"testing"

	"gitlab.com/flir063-spt/narconet/narconetgo/internal/installed"
)

const (
	modPath = "BepInEx/plugins/FancyMod"
	modFile = "BepInEx/plugins/FancyMod/Fancy.dll"
)

func recordPath(t *testing.T) string {
	t.Helper()

	return filepath.Join(t.TempDir(), "NarcoNet_Data", "InstalledFiles.json")
}

func TestARecordSurvivesARoundTrip(t *testing.T) {
	path := recordPath(t)

	record := installed.New()
	record.Set(modPath, []string{modFile})

	if err := installed.Save(path, record); err != nil {
		t.Fatalf("saving: %v", err)
	}

	loaded, err := installed.Load(path)
	if err != nil {
		t.Fatalf("loading: %v", err)
	}

	if !loaded.Owns(modPath, modFile) {
		t.Error("the record should still vouch for the file it was given")
	}
}

// Every failure direction is the same: vouch for nothing. A record we cannot read must cost a
// cleanup, never cause a deletion.
func TestAnUnreadableRecordVouchesForNothing(t *testing.T) {
	t.Run("missing", func(t *testing.T) {
		record, err := installed.Load(recordPath(t))
		if err != nil {
			t.Fatalf("a missing record is not an error: %v", err)
		}

		if record.Owns(modPath, modFile) || record.Knows(modPath) {
			t.Error("a missing record knows nothing")
		}
	})

	t.Run("corrupt", func(t *testing.T) {
		path := recordPath(t)
		if err := os.MkdirAll(filepath.Dir(path), 0o755); err != nil {
			t.Fatal(err)
		}

		if err := os.WriteFile(path, []byte("{ this is not json"), 0o644); err != nil {
			t.Fatal(err)
		}

		record, err := installed.Load(path)
		if err == nil {
			t.Error("a corrupt record should be reported, so the run can say why nothing was removed")
		}

		if record == nil || record.Owns(modPath, modFile) {
			t.Error("a corrupt record must still return something that vouches for nothing")
		}
	})
}

// Knowing a path and owning a file under it are different questions. A path NarcoNet has synced but
// which is now empty still counts as known: it has nothing left to remove, not nothing to say.
func TestKnowsIsSeparateFromOwns(t *testing.T) {
	record := installed.New()
	record.Set(modPath, nil)

	if !record.Knows(modPath) {
		t.Error("a path that was synced and is now empty is still known")
	}

	if record.Owns(modPath, modFile) {
		t.Error("it owns nothing, though")
	}

	if record.Knows("BepInEx/plugins/NeverSynced") {
		t.Error("a path never synced is not known")
	}
}

func TestForgetDropsAPathEntirely(t *testing.T) {
	record := installed.New()
	record.Set(modPath, []string{modFile})
	record.Forget(modPath)

	if record.Knows(modPath) || record.Owns(modPath, modFile) {
		t.Error("a forgotten path holds nothing of ours")
	}
}

// The in-game client writes the same file on Windows, where the filesystem does not care about case.
func TestOwnershipIgnoresCase(t *testing.T) {
	record := installed.New()
	record.Set(modPath, []string{modFile})

	if !record.Owns(modPath, "BepInEx/Plugins/FancyMod/fancy.dll") {
		t.Error("a file that differs only in case is the same file")
	}
}

func TestSaveCreatesTheDataFolder(t *testing.T) {
	path := recordPath(t)

	if err := installed.Save(path, installed.New()); err != nil {
		t.Fatalf("saving into a folder that does not exist yet: %v", err)
	}

	if _, err := os.Stat(path); err != nil {
		t.Errorf("the record should be on disk: %v", err)
	}
}
