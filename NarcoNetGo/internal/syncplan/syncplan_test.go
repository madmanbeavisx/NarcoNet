package syncplan_test

import (
	"testing"

	"gitlab.com/flir063-spt/narconet/narconetgo/internal/api"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/fileset"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/syncplan"
)

// These mirror NarcoNet.Tests/Unit/SyncTests.cs and NarcoNet.Tests/Services/FullWipeGuardTests.cs.

func syncPath(path string, options ...func(*api.SyncPath)) api.SyncPath {
	result := api.SyncPath{Name: path, Path: path, Enabled: true}
	for _, option := range options {
		option(&result)
	}

	return result
}

func enforced(path *api.SyncPath) { path.Enforced = true }

func files(entries map[string]api.ModFile) *fileset.Set {
	set := fileset.New()
	for path, file := range entries {
		set.Add(path, file)
	}

	return set
}

func byPath(path string, entries *fileset.Set) *fileset.ByPath {
	result := fileset.NewByPath()
	result.Set(path, entries)

	return result
}

func file(hash string) api.ModFile              { return api.ModFile{Hash: hash} }
func directory() api.ModFile                    { return api.ModFile{Directory: true} }
func plainOptions() syncplan.Options            { return syncplan.Options{GameRoot: "/nonexistent"} }
func only(plan syncplan.Plan) syncplan.PathPlan { return plan.Paths[0] }

func assertPaths(t *testing.T, label string, got, want []string) {
	t.Helper()

	if len(got) != len(want) {
		t.Fatalf("%s: got %v, want %v", label, got, want)
	}

	for index := range want {
		if got[index] != want[index] {
			t.Fatalf("%s: got %v, want %v", label, got, want)
		}
	}
}

func TestDirectoriesAreNotCountedAsAddedFiles(t *testing.T) {
	path := syncPath("mods")
	remote := byPath("mods", files(map[string]api.ModFile{
		"mods/new.dll": file("aaa"),
		"mods/empty":   directory(),
	}))

	plan := only(syncplan.Build([]api.SyncPath{path}, fileset.NewByPath(), remote, plainOptions()))

	assertPaths(t, "added", plan.Added, []string{"mods/new.dll"})
	assertPaths(t, "createdDirectories", plan.CreatedDirectories, []string{"mods/empty"})
}

func TestOnlyDifferingHashesCountAsUpdates(t *testing.T) {
	path := syncPath("mods")
	local := byPath("mods", files(map[string]api.ModFile{
		"mods/same.dll":    file("aaa"),
		"mods/changed.dll": file("aaa"),
	}))
	remote := byPath("mods", files(map[string]api.ModFile{
		"mods/same.dll":    file("aaa"),
		"mods/changed.dll": file("bbb"),
	}))

	plan := only(syncplan.Build([]api.SyncPath{path}, local, remote, plainOptions()))

	assertPaths(t, "updated", plan.Updated, []string{"mods/changed.dll"})
	assertPaths(t, "added", plan.Added, nil)
	assertPaths(t, "removed", plan.Removed, nil)
}

func TestCaseDiffersButTheFileIsTheSame(t *testing.T) {
	// The game's filesystem is case-insensitive.
	path := syncPath("mods")
	local := byPath("mods", files(map[string]api.ModFile{"mods/Mod.dll": file("aaa")}))
	remote := byPath("mods", files(map[string]api.ModFile{"mods/mod.dll": file("aaa")}))

	plan := only(syncplan.Build([]api.SyncPath{path}, local, remote, plainOptions()))

	assertPaths(t, "added", plan.Added, nil)
	assertPaths(t, "updated", plan.Updated, nil)
	assertPaths(t, "removed", plan.Removed, nil)
}

func TestFilesTheServerCouldNotReadAreLeftAlone(t *testing.T) {
	// An empty hash is the server saying so. Nothing to compare against, and not a removal either.
	path := syncPath("mods")
	local := byPath("mods", files(map[string]api.ModFile{"mods/live.db": file("aaa")}))
	remote := byPath("mods", files(map[string]api.ModFile{
		"mods/live.db":   file(""),
		"mods/locked.db": file(""),
	}))

	plan := only(syncplan.Build([]api.SyncPath{path}, local, remote, plainOptions()))

	assertPaths(t, "added", plan.Added, nil)
	assertPaths(t, "updated", plan.Updated, nil)
	assertPaths(t, "removed", plan.Removed, nil)
}

func TestLocalFilesTheServerDoesNotHaveAreRemovals(t *testing.T) {
	path := syncPath("mods")
	local := byPath("mods", files(map[string]api.ModFile{
		"mods/kept.dll": file("aaa"),
		"mods/gone.dll": file("bbb"),
	}))
	remote := byPath("mods", files(map[string]api.ModFile{"mods/kept.dll": file("aaa")}))

	plan := only(syncplan.Build([]api.SyncPath{path}, local, remote, plainOptions()))

	assertPaths(t, "removed", plan.Removed, []string{"mods/gone.dll"})
}

func TestEmptyRemoteListingWithLocalFilesIsRefusedAsAFullWipe(t *testing.T) {
	// An empty listing usually means the path is misconfigured server-side.
	path := syncPath("mods")
	local := byPath("mods", files(map[string]api.ModFile{
		"mods/a.dll": file("aaa"),
		"mods/b.dll": file("bbb"),
	}))

	plan := only(syncplan.Build([]api.SyncPath{path}, local, fileset.NewByPath(), plainOptions()))

	assertPaths(t, "removed", plan.Removed, nil)
	if !plan.WipeRefused || plan.FullWipe != 2 {
		t.Fatalf("expected a refused wipe of 2 files, got refused=%v count=%d", plan.WipeRefused, plan.FullWipe)
	}
}

func TestAFullWipeIsObeyedWhenTheClientOptsIn(t *testing.T) {
	path := syncPath("mods")
	local := byPath("mods", files(map[string]api.ModFile{"mods/a.dll": file("aaa")}))

	options := plainOptions()
	options.AllowFullPathWipes = true

	plan := only(syncplan.Build([]api.SyncPath{path}, local, fileset.NewByPath(), options))

	assertPaths(t, "removed", plan.Removed, []string{"mods/a.dll"})
	if plan.WipeRefused {
		t.Fatal("the wipe was opted into, so it must not be refused")
	}

	if plan.FullWipe != 1 {
		t.Fatalf("a wipe that is obeyed is still worth reporting, got %d", plan.FullWipe)
	}
}

func TestPartialCleanupIsNotAFullWipe(t *testing.T) {
	path := syncPath("mods")
	local := byPath("mods", files(map[string]api.ModFile{
		"mods/kept.dll": file("aaa"),
		"mods/gone.dll": file("bbb"),
	}))
	remote := byPath("mods", files(map[string]api.ModFile{"mods/kept.dll": file("aaa")}))

	plan := only(syncplan.Build([]api.SyncPath{path}, local, remote, plainOptions()))

	assertPaths(t, "removed", plan.Removed, []string{"mods/gone.dll"})
	if plan.FullWipe != 0 {
		t.Fatalf("a server still listing files is doing a normal cleanup, got FullWipe=%d", plan.FullWipe)
	}
}

func TestAClientWithNoLocalFilesIsNotAWipe(t *testing.T) {
	path := syncPath("mods")

	plan := only(syncplan.Build([]api.SyncPath{path}, fileset.NewByPath(), fileset.NewByPath(), plainOptions()))

	if plan.FullWipe != 0 || plan.WipeRefused {
		t.Fatalf("nothing to delete is not a wipe, got count=%d refused=%v", plan.FullWipe, plan.WipeRefused)
	}
}

func TestEachSyncPathIsJudgedIndependently(t *testing.T) {
	wiped := syncPath("wiped")
	healthy := syncPath("healthy")

	local := fileset.NewByPath()
	local.Set("wiped", files(map[string]api.ModFile{"wiped/a.dll": file("aaa")}))
	local.Set("healthy", files(map[string]api.ModFile{"healthy/b.dll": file("bbb")}))

	remote := fileset.NewByPath()
	remote.Set("wiped", fileset.New())
	remote.Set("healthy", files(map[string]api.ModFile{"healthy/b.dll": file("bbb")}))

	plan := syncplan.Build([]api.SyncPath{wiped, healthy}, local, remote, plainOptions())

	if !plan.Paths[0].WipeRefused {
		t.Error("the empty path should have been refused")
	}

	if plan.Paths[1].FullWipe != 0 {
		t.Error("the healthy path should be untouched by the guard")
	}
}

func TestDeletionsHonourThePolicyAndEnforcedPaths(t *testing.T) {
	optional := syncPath("optional")
	mandatory := syncPath("mandatory", enforced)

	local := fileset.NewByPath()
	local.Set("optional", files(map[string]api.ModFile{
		"optional/gone.dll": file("aaa"),
		"optional/kept.dll": file("bbb"),
	}))
	local.Set("mandatory", files(map[string]api.ModFile{
		"mandatory/gone.dll": file("ccc"),
		"mandatory/kept.dll": file("ddd"),
	}))

	remote := fileset.NewByPath()
	remote.Set("optional", files(map[string]api.ModFile{"optional/kept.dll": file("bbb")}))
	remote.Set("mandatory", files(map[string]api.ModFile{"mandatory/kept.dll": file("ddd")}))

	plan := syncplan.Build([]api.SyncPath{optional, mandatory}, local, remote, plainOptions())

	assertPaths(t, "deletions with the policy on", plan.Deletions(true),
		[]string{"optional/gone.dll", "mandatory/gone.dll"})

	assertPaths(t, "deletions with the policy off", plan.Deletions(false), []string{"mandatory/gone.dll"})
}

func TestProtectedFilesAreReportedRatherThanTouched(t *testing.T) {
	// The executable lives inside BepInEx/plugins and cannot replace itself while running.
	path := syncPath("BepInEx/plugins")
	executable := "BepInEx/plugins/MadManBeavis-NarcoNet/NarcoNetSync.exe"

	local := byPath("BepInEx/plugins", files(map[string]api.ModFile{executable: file("old")}))
	remote := byPath("BepInEx/plugins", files(map[string]api.ModFile{executable: file("new")}))

	options := plainOptions()
	options.Protected = map[string]struct{}{fileset.Key(executable): {}}

	plan := only(syncplan.Build([]api.SyncPath{path}, local, remote, options))

	assertPaths(t, "updated", plan.Updated, nil)
	assertPaths(t, "removed", plan.Removed, nil)
	assertPaths(t, "skipped", plan.Skipped, []string{executable})
}

func TestAProtectedFileTheServerDroppedIsNotDeleted(t *testing.T) {
	path := syncPath("BepInEx/plugins")
	executable := "BepInEx/plugins/MadManBeavis-NarcoNet/NarcoNetSync.exe"

	local := byPath("BepInEx/plugins", files(map[string]api.ModFile{
		executable:                  file("old"),
		"BepInEx/plugins/Other.dll": file("aaa"),
	}))
	remote := byPath("BepInEx/plugins", files(map[string]api.ModFile{
		"BepInEx/plugins/Other.dll": file("aaa"),
	}))

	options := plainOptions()
	options.Protected = map[string]struct{}{fileset.Key(executable): {}}

	plan := only(syncplan.Build([]api.SyncPath{path}, local, remote, options))

	assertPaths(t, "removed", plan.Removed, nil)
	assertPaths(t, "skipped", plan.Skipped, []string{executable})
}
