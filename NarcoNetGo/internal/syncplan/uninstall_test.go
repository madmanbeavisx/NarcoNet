package syncplan_test

import (
	"testing"

	"gitlab.com/flir063-spt/narconet/narconetgo/internal/api"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/fileset"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/installed"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/syncplan"
)

const modPath = "BepInEx/plugins/FancyMod"

func localHolding(files ...string) *fileset.ByPath {
	set := fileset.New()
	for _, file := range files {
		set.Add(file, api.ModFile{Hash: "whatever"})
	}

	byPath := fileset.NewByPath()
	byPath.Set(modPath, set)

	return byPath
}

func uninstallOptions(record *installed.Record) syncplan.Options {
	return syncplan.Options{
		Uninstalling: map[string]struct{}{modPath: {}},
		Installed:    record,
	}
}

func recordHolding(files ...string) *installed.Record {
	record := installed.New()
	record.Set(modPath, files)

	return record
}

// The whole reason the record exists. Once a path stops being asked about, every file under it looks
// removable — and most of them may be the player's.
func TestUninstallRemovesOnlyWhatTheRecordVouchesFor(t *testing.T) {
	local := localHolding(modPath+"/Fancy.dll", modPath+"/my-own-settings.cfg")
	record := recordHolding(modPath + "/Fancy.dll")

	plan := syncplan.Build(
		[]api.SyncPath{{Path: modPath}}, local, fileset.NewByPath(), uninstallOptions(record))

	path := plan.Paths[0]

	if len(path.Removed) != 1 || path.Removed[0] != modPath+"/Fancy.dll" {
		t.Errorf("Removed = %v, want just the file NarcoNet installed", path.Removed)
	}

	if len(path.Kept) != 1 || path.Kept[0] != modPath+"/my-own-settings.cfg" {
		t.Errorf("Kept = %v, want the player's own file", path.Kept)
	}
}

func TestUninstallAddsAndUpdatesNothing(t *testing.T) {
	local := localHolding(modPath + "/Fancy.dll")

	plan := syncplan.Build(
		[]api.SyncPath{{Path: modPath}}, local, fileset.NewByPath(),
		uninstallOptions(recordHolding(modPath+"/Fancy.dll")))

	path := plan.Paths[0]

	if len(path.Added) != 0 || len(path.Updated) != 0 || len(path.CreatedDirectories) != 0 {
		t.Errorf("a path on the way out installs nothing: %+v", path)
	}

	if !path.Uninstalling {
		t.Error("the plan should mark this path as being uninstalled")
	}
}

// An empty listing is exactly what the full-wipe guard exists to refuse, and exactly what an
// uninstall looks like. The record is the stronger guarantee, so the guard steps aside.
func TestUninstallDoesNotTripTheFullWipeGuard(t *testing.T) {
	local := localHolding(modPath + "/Fancy.dll")

	plan := syncplan.Build(
		[]api.SyncPath{{Path: modPath}}, local, fileset.NewByPath(),
		uninstallOptions(recordHolding(modPath+"/Fancy.dll")))

	if plan.Paths[0].WipeRefused {
		t.Error("an uninstall must not be mistaken for a server that lost its files")
	}

	if len(plan.Deletions(true)) != 1 {
		t.Errorf("Deletions = %v, want the recorded file", plan.Deletions(true))
	}
}

// The same empty listing, without the uninstall marker, is the misconfiguration case — and there the
// guard must still fire.
func TestAnEmptyListingWithoutTheMarkerIsStillRefused(t *testing.T) {
	local := localHolding(modPath + "/Fancy.dll")

	plan := syncplan.Build(
		[]api.SyncPath{{Path: modPath}}, local, fileset.NewByPath(), syncplan.Options{})

	if !plan.Paths[0].WipeRefused {
		t.Error("a server listing nothing for an active path is a misconfiguration, and must be refused")
	}
}

func TestUninstallWithNoRecordRemovesNothing(t *testing.T) {
	// A path NarcoNet has never synced: everything under it is the player's.
	local := localHolding(modPath+"/hand-installed.dll", modPath+"/notes.txt")

	plan := syncplan.Build(
		[]api.SyncPath{{Path: modPath}}, local, fileset.NewByPath(), uninstallOptions(installed.New()))

	if len(plan.Paths[0].Removed) != 0 {
		t.Errorf("Removed = %v, want nothing", plan.Paths[0].Removed)
	}

	if len(plan.Paths[0].Kept) != 2 {
		t.Errorf("Kept = %v, want both of the player's files", plan.Paths[0].Kept)
	}
}

func TestUninstallLeavesProtectedFilesAlone(t *testing.T) {
	local := localHolding(modPath + "/NarcoNetSync")

	options := uninstallOptions(recordHolding(modPath + "/NarcoNetSync"))
	options.Protected = map[string]struct{}{fileset.Key(modPath + "/NarcoNetSync"): {}}

	plan := syncplan.Build([]api.SyncPath{{Path: modPath}}, local, fileset.NewByPath(), options)

	if len(plan.Paths[0].Removed) != 0 {
		t.Errorf("Removed = %v, want nothing — the client cannot delete its own executable",
			plan.Paths[0].Removed)
	}

	if len(plan.Paths[0].Skipped) != 1 {
		t.Errorf("Skipped = %v, want the protected file", plan.Paths[0].Skipped)
	}
}
