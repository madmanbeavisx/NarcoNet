//go:build !windows

package apply

import (
	"context"
	"os"
	"path/filepath"
	"strings"
	"syscall"
	"testing"

	"gitlab.com/flir063-spt/narconet/narconetgo/internal/api"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/syncplan"
)

func ownerOf(t *testing.T, path string) (uint32, uint32) {
	t.Helper()

	info, err := os.Lstat(path)
	if err != nil {
		t.Fatal(err)
	}

	stat, ok := info.Sys().(*syscall.Stat_t)
	if !ok {
		t.Fatalf("no stat information for %s", path)
	}

	return stat.Uid, stat.Gid
}

// TestCreatedFilesAreHandedOver only proves the chown reaches every path this run creates: a test
// process is not root, so the one owner it may hand a file to is the one it already has.
func TestCreatedFilesAreHandedOver(t *testing.T) {
	applier, root := newInstall(t)
	applier.Owner = &Owner{UID: os.Getuid(), GID: os.Getgid()}

	stage(t, root, pendingManifest{
		DirectoriesToCreate: []string{"BepInEx/plugins/Made/Up"},
	}, map[string]string{"BepInEx/plugins/NewMod/New.dll": "new"})

	result, err := applier.ResumePending()
	if err != nil {
		t.Fatal(err)
	}

	if len(result.Problems) > 0 {
		t.Fatalf("unexpected problems: %v", result.Problems)
	}

	for _, relative := range []string{
		"BepInEx/plugins/NewMod/New.dll", // copied file
		"BepInEx/plugins/NewMod",         // directory made for it
		"BepInEx/plugins/Made/Up",        // directory the manifest asked for
		"BepInEx/plugins/Made",           // and its parent
	} {
		uid, gid := ownerOf(t, filepath.Join(root, filepath.FromSlash(relative)))
		if uid != uint32(os.Getuid()) || gid != uint32(os.Getgid()) {
			t.Errorf("%s is owned by %d:%d", relative, uid, gid)
		}
	}
}

func TestOwnershipIsLeftAloneWhenNoOwnerIsSet(t *testing.T) {
	applier, root := newInstall(t)

	stage(t, root, pendingManifest{}, map[string]string{"BepInEx/plugins/NewMod/New.dll": "new"})

	if _, err := applier.ResumePending(); err != nil {
		t.Fatal(err)
	}

	if !exists(root, "BepInEx/plugins/NewMod/New.dll") {
		t.Error("the staged file should still have landed")
	}
}

// An install NarcoNet cannot hand over is still an install that has to be synced.
func TestAnOwnershipFailureIsReportedOnceAndDoesNotStopTheSync(t *testing.T) {
	if os.Getuid() == 0 {
		t.Skip("running as root, which is allowed to hand files to anyone")
	}

	applier, root := newInstall(t)
	applier.Owner = &Owner{UID: 0, GID: Keep}

	if err := os.MkdirAll(filepath.Join(root, "BepInEx", "plugins"), 0o755); err != nil {
		t.Fatal(err)
	}

	plan := syncplan.Plan{Paths: []syncplan.PathPlan{{
		SyncPath:           api.SyncPath{Name: "Plugins", Path: "BepInEx/plugins", Enabled: true},
		CreatedDirectories: []string{"BepInEx/plugins/One", "BepInEx/plugins/Two"},
	}}}

	result, err := applier.Apply(context.Background(), plan, true)
	if err != nil {
		t.Fatal(err)
	}

	if result.DirsMade != 2 || !exists(root, "BepInEx/plugins/Two") {
		t.Errorf("the directories should have been created anyway: made %d", result.DirsMade)
	}

	if len(result.Problems) != 1 {
		t.Fatalf("want exactly one ownership problem, got %v", result.Problems)
	}

	if !strings.Contains(result.Problems[0], "needs root") {
		t.Errorf("the problem should say why it failed, got %q", result.Problems[0])
	}
}
