package apply

import (
	"context"
	"encoding/json"
	"os"
	"path/filepath"
	"testing"

	"gitlab.com/flir063-spt/narconet/narconetgo/internal/api"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/gameroot"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/glob"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/syncplan"
)

// newInstall lays out a game root and returns an applier over it.
func newInstall(t *testing.T, exclusions ...string) (*Applier, string) {
	t.Helper()

	root := t.TempDir()

	matcher, err := glob.NewMatcher(exclusions)
	if err != nil {
		t.Fatalf("compiling %v: %v", exclusions, err)
	}

	return &Applier{Install: gameroot.Install{Root: root}, Excluded: matcher}, root
}

func write(t *testing.T, root, relative, contents string) {
	t.Helper()

	full := filepath.Join(root, filepath.FromSlash(relative))
	if err := os.MkdirAll(filepath.Dir(full), 0o755); err != nil {
		t.Fatal(err)
	}

	if err := os.WriteFile(full, []byte(contents), 0o644); err != nil {
		t.Fatal(err)
	}
}

func exists(root, relative string) bool {
	_, err := os.Lstat(filepath.Join(root, filepath.FromSlash(relative)))

	return err == nil
}

func removalPlan(removed ...string) syncplan.Plan {
	return syncplan.Plan{Paths: []syncplan.PathPlan{{
		SyncPath: api.SyncPath{Name: "Plugins", Path: "BepInEx/plugins", Enabled: true},
		Removed:  removed,
	}}}
}

func TestAnEmptyDirectoryIsStillRemoved(t *testing.T) {
	applier, root := newInstall(t)
	if err := os.MkdirAll(filepath.Join(root, "BepInEx", "plugins", "Gone"), 0o755); err != nil {
		t.Fatal(err)
	}

	result, err := applier.Apply(context.Background(), removalPlan("BepInEx/plugins/Gone"), true)
	if err != nil {
		t.Fatal(err)
	}

	if exists(root, "BepInEx/plugins/Gone") {
		t.Error("an empty directory the server no longer lists should be removed")
	}

	if result.Deleted != 1 {
		t.Errorf("Deleted = %d, want 1", result.Deleted)
	}
}

func TestADirectoryRefilledSinceTheComparisonIsLeftAlone(t *testing.T) {
	// The walk only ever queues an empty directory, so anything in it now arrived after the
	// comparison. A recursive delete took those files with it — for a staged update, hours later.
	applier, root := newInstall(t)
	write(t, root, "BepInEx/plugins/SAIN/EditorDefaults.json", "written at startup")

	result, err := applier.Apply(context.Background(), removalPlan("BepInEx/plugins/SAIN"), true)
	if err != nil {
		t.Fatal(err)
	}

	if !exists(root, "BepInEx/plugins/SAIN/EditorDefaults.json") {
		t.Fatal("a file written since the comparison must not be deleted with its directory")
	}

	if result.Deleted != 0 || len(result.Kept) != 1 {
		t.Errorf("Deleted = %d, Kept = %v; want the directory left alone", result.Deleted, result.Kept)
	}
}

func TestAnExcludedRemovalIsRefused(t *testing.T) {
	applier, root := newInstall(t, "BepInEx/plugins/SAIN/EditorDefaults.json")
	write(t, root, "BepInEx/plugins/SAIN/EditorDefaults.json", "the client's own")

	result, err := applier.Apply(context.Background(), removalPlan("BepInEx/plugins/SAIN/EditorDefaults.json"), true)
	if err != nil {
		t.Fatal(err)
	}

	if !exists(root, "BepInEx/plugins/SAIN/EditorDefaults.json") {
		t.Fatal("an excluded file must never be deleted, however it reached the removal list")
	}

	if len(result.Kept) != 1 {
		t.Errorf("Kept = %v, want the excluded file", result.Kept)
	}
}

func TestAnOrdinaryRemovalStillHappens(t *testing.T) {
	applier, root := newInstall(t, "BepInEx/plugins/SAIN/EditorDefaults.json")
	write(t, root, "BepInEx/plugins/Stray.dll", "left over from an uninstall")

	if _, err := applier.Apply(context.Background(), removalPlan("BepInEx/plugins/Stray.dll"), true); err != nil {
		t.Fatal(err)
	}

	if exists(root, "BepInEx/plugins/Stray.dll") {
		t.Error("a file the server does not have should still be deleted")
	}
}

// stage writes a staged update the way the in-game client leaves one behind.
func stage(t *testing.T, root string, manifest pendingManifest, staged map[string]string) {
	t.Helper()

	for relative, contents := range staged {
		write(t, root, filepath.ToSlash(filepath.Join(gameroot.PendingUpdateDir, relative)), contents)
	}

	if len(staged) == 0 {
		if err := os.MkdirAll(filepath.Join(root, filepath.FromSlash(gameroot.PendingUpdateDir)), 0o755); err != nil {
			t.Fatal(err)
		}
	}

	encoded, err := json.Marshal(manifest)
	if err != nil {
		t.Fatal(err)
	}

	write(t, root, gameroot.PendingManifest, string(encoded))
}

func TestAStagedRemovalObeysTheExclusionsItWasBuiltUnder(t *testing.T) {
	// The manifest is applied before this run has asked the server anything, so the patterns have to
	// travel with it.
	applier, root := newInstall(t)
	write(t, root, "BepInEx/plugins/SAIN/EditorDefaults.json", "the client's own")
	stage(t, root, pendingManifest{
		FilesToRemove: []string{"BepInEx/plugins/SAIN/EditorDefaults.json"},
		Exclusions:    []string{"BepInEx/plugins/SAIN/EditorDefaults.json"},
	}, nil)

	result, err := applier.ResumePending()
	if err != nil {
		t.Fatal(err)
	}

	if !exists(root, "BepInEx/plugins/SAIN/EditorDefaults.json") {
		t.Fatal("a staged removal of an excluded file must be refused")
	}

	if result.FilesRemoved != 0 || len(result.Kept) != 1 {
		t.Errorf("FilesRemoved = %d, Kept = %v", result.FilesRemoved, result.Kept)
	}
}

func TestAStagedRemovalOfARefilledDirectoryIsLeftAlone(t *testing.T) {
	applier, root := newInstall(t)
	write(t, root, "BepInEx/plugins/SAIN/EditorDefaults.json", "written between the two sessions")
	stage(t, root, pendingManifest{FilesToRemove: []string{"BepInEx/plugins/SAIN"}}, nil)

	if _, err := applier.ResumePending(); err != nil {
		t.Fatal(err)
	}

	if !exists(root, "BepInEx/plugins/SAIN/EditorDefaults.json") {
		t.Error("a directory filled since the update was staged must not be deleted recursively")
	}
}

func TestAStagedFileIsStillCopied(t *testing.T) {
	applier, root := newInstall(t)
	stage(t, root, pendingManifest{}, map[string]string{"BepInEx/plugins/BetaMod.dll": "beta v2"})

	result, err := applier.ResumePending()
	if err != nil {
		t.Fatal(err)
	}

	if result.FilesCopied != 1 {
		t.Fatalf("FilesCopied = %d, want 1", result.FilesCopied)
	}

	contents, err := os.ReadFile(filepath.Join(root, "BepInEx", "plugins", "BetaMod.dll"))
	if err != nil || string(contents) != "beta v2" {
		t.Errorf("staged file did not land: %q, %v", contents, err)
	}

	if exists(root, gameroot.PendingManifest) {
		t.Error("a manifest that applied cleanly should be cleared")
	}
}

func TestAStagedFileThatIsNowExcludedIsNotCopiedOver(t *testing.T) {
	applier, root := newInstall(t)
	write(t, root, "BepInEx/plugins/SAIN/EditorDefaults.json", "the client's own")
	stage(t, root,
		pendingManifest{Exclusions: []string{"BepInEx/plugins/SAIN/EditorDefaults.json"}},
		map[string]string{"BepInEx/plugins/SAIN/EditorDefaults.json": "the server's"})

	if _, err := applier.ResumePending(); err != nil {
		t.Fatal(err)
	}

	contents, err := os.ReadFile(filepath.Join(root, "BepInEx", "plugins", "SAIN", "EditorDefaults.json"))
	if err != nil || string(contents) != "the client's own" {
		t.Errorf("an excluded file was overwritten by a staged copy: %q, %v", contents, err)
	}
}

func TestALinkToAnEmptyDirectoryIsNotRemoved(t *testing.T) {
	// The walk sees through the link to an empty directory; removing that would delete the link,
	// which is the player's own plumbing, not something the server put there.
	applier, root := newInstall(t)
	elsewhere := t.TempDir()

	if err := os.MkdirAll(filepath.Join(root, "BepInEx", "plugins"), 0o755); err != nil {
		t.Fatal(err)
	}

	if err := os.Symlink(elsewhere, filepath.Join(root, "BepInEx", "plugins", "Linked")); err != nil {
		t.Skipf("cannot create symbolic links here: %v", err)
	}

	result, err := applier.Apply(context.Background(), removalPlan("BepInEx/plugins/Linked"), true)
	if err != nil {
		t.Fatal(err)
	}

	if !exists(root, "BepInEx/plugins/Linked") {
		t.Error("a link to a directory must not be removed")
	}

	if result.Deleted != 0 {
		t.Errorf("Deleted = %d, want 0", result.Deleted)
	}
}

func TestARemovalKeepsALinkToTheFolderItEmptied(t *testing.T) {
	applier, root := newInstall(t)
	elsewhere := t.TempDir()
	write(t, elsewhere, "a.bundle", "a")
	write(t, root, "BepInEx/plugins/Mod.dll", "a")

	if err := os.Symlink(elsewhere, filepath.Join(root, "BepInEx", "plugins", "Linked")); err != nil {
		t.Skipf("cannot create symbolic links here: %v", err)
	}

	if _, err := applier.Apply(context.Background(), removalPlan("BepInEx/plugins/Linked/a.bundle"), true); err != nil {
		t.Fatal(err)
	}

	if exists(elsewhere, "a.bundle") {
		t.Error("the file itself should be gone")
	}

	if !exists(root, "BepInEx/plugins/Linked") {
		t.Error("a link to a directory must not be removed")
	}
}

func TestARemovalTakesTheFoldersItEmptiedAlong(t *testing.T) {
	applier, root := newInstall(t)
	write(t, root, "BepInEx/plugins/Gone/assets/a.bundle", "a")
	write(t, root, "BepInEx/plugins/Mod/old.dll", "old")
	write(t, root, "BepInEx/plugins/Mod/new.dll", "new")
	write(t, root, "SPT_Runtime/user/mods/Gone/Gone.dll", "a")

	_, err := applier.Apply(context.Background(), removalPlan(
		"BepInEx/plugins/Gone/assets/a.bundle", "BepInEx/plugins/Mod/old.dll", "SPT_Runtime/user/mods/Gone/Gone.dll"), true)
	if err != nil {
		t.Fatal(err)
	}

	for _, gone := range []string{"BepInEx/plugins/Gone", "SPT_Runtime/user/mods/Gone"} {
		if exists(root, gone) {
			t.Errorf("%s was left behind empty", gone)
		}
	}

	for _, kept := range []string{"BepInEx/plugins/Mod/new.dll", "BepInEx/plugins", "SPT_Runtime/user/mods"} {
		if !exists(root, kept) {
			t.Errorf("%s must stay", kept)
		}
	}
}
