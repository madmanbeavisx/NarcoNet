package hashing

import (
	"context"
	"os"
	"path/filepath"
	"testing"
	"time"

	"gitlab.com/flir063-spt/narconet/narconetgo/internal/api"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/fileset"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/glob"
)

func exclusions(t *testing.T, local ...string) Exclusions {
	t.Helper()

	remote, err := glob.NewMatcher(nil)
	if err != nil {
		t.Fatal(err)
	}

	localMatcher, err := glob.NewMatcher(local)
	if err != nil {
		t.Fatal(err)
	}

	return Exclusions{Remote: remote, Local: localMatcher}
}

func writeFile(t *testing.T, path, contents string) {
	t.Helper()

	if err := os.MkdirAll(filepath.Dir(path), 0o755); err != nil {
		t.Fatal(err)
	}

	if err := os.WriteFile(path, []byte(contents), 0o644); err != nil {
		t.Fatal(err)
	}
}

// link makes a symbolic link, skipping the test where the platform will not (Windows without
// developer mode).
func link(t *testing.T, target, name string) {
	t.Helper()

	if err := os.MkdirAll(filepath.Dir(name), 0o755); err != nil {
		t.Fatal(err)
	}

	if err := os.Symlink(target, name); err != nil {
		t.Skipf("cannot create symbolic links here: %v", err)
	}
}

func hash(t *testing.T, root, syncPath string, excluded Exclusions) *fileset.Set {
	t.Helper()

	hasher := &Hasher{GameRoot: root}

	results, err := hasher.HashLocal(context.Background(), []api.SyncPath{{Path: syncPath}}, excluded, nil)
	if err != nil {
		t.Fatalf("hashing %s: %v", syncPath, err)
	}

	return results.GetOrEmpty(syncPath)
}

func TestASyncPathThatIsALinkToADirectoryIsWalked(t *testing.T) {
	root, elsewhere := t.TempDir(), t.TempDir()
	writeFile(t, filepath.Join(elsewhere, "SAIN", "package.json"), "{}")
	link(t, elsewhere, filepath.Join(root, "SPT_Runtime", "user", "mods"))

	files := hash(t, root, "SPT_Runtime/user/mods", exclusions(t))

	if !files.Has("SPT_Runtime/user/mods/SAIN/package.json") || files.Len() != 1 {
		t.Errorf("got %v, want the file behind the link", files.Paths())
	}
}

func TestALinkedDirectoryInsideASyncPathIsWalked(t *testing.T) {
	root, elsewhere := t.TempDir(), t.TempDir()
	writeFile(t, filepath.Join(elsewhere, "package.json"), "{}")
	link(t, elsewhere, filepath.Join(root, "SPT_Runtime", "user", "mods", "SAIN"))

	files := hash(t, root, "SPT_Runtime/user", exclusions(t))

	if !files.Has("SPT_Runtime/user/mods/SAIN/package.json") || files.Len() != 1 {
		t.Errorf("got %v, want the file behind the link", files.Paths())
	}
}

func TestAnExcludedLinkedSyncPathHashesNothing(t *testing.T) {
	// The reported setup: the mods folder links to the server's host and is excluded locally.
	root, elsewhere := t.TempDir(), t.TempDir()
	writeFile(t, filepath.Join(elsewhere, "SAIN", "package.json"), "{}")
	link(t, elsewhere, filepath.Join(root, "SPT_Runtime", "user", "mods"))

	files := hash(t, root, "SPT_Runtime/user/mods", exclusions(t, "SPT_Runtime/user/mods"))

	if files.Len() != 0 {
		t.Errorf("got %v, want nothing from an excluded path", files.Paths())
	}
}

func TestAnEmptyLinkedDirectoryIsADirectoryEntry(t *testing.T) {
	root, elsewhere := t.TempDir(), t.TempDir()
	link(t, elsewhere, filepath.Join(root, "BepInEx", "plugins", "Empty"))

	files := hash(t, root, "BepInEx/plugins", exclusions(t))

	entry, ok := files.Get("BepInEx/plugins/Empty")
	if !ok || !entry.File.Directory {
		t.Errorf("got %v, want an empty directory entry", files.Paths())
	}
}

func TestALinkedFileIsHashedForWhatItPointsAt(t *testing.T) {
	root, elsewhere := t.TempDir(), t.TempDir()
	writeFile(t, filepath.Join(elsewhere, "Mod.dll"), "assembly")
	writeFile(t, filepath.Join(root, "BepInEx", "plugins", "Real.dll"), "assembly")
	link(t, filepath.Join(elsewhere, "Mod.dll"), filepath.Join(root, "BepInEx", "plugins", "Mod.dll"))

	files := hash(t, root, "BepInEx/plugins", exclusions(t))

	linked, _ := files.Get("BepInEx/plugins/Mod.dll")
	plain, _ := files.Get("BepInEx/plugins/Real.dll")

	if linked.File.Hash == "" || linked.File.Hash != plain.File.Hash {
		t.Errorf("linked hash %q, want the target's %q", linked.File.Hash, plain.File.Hash)
	}
}

func TestADanglingLinkIsLeftOut(t *testing.T) {
	root := t.TempDir()
	writeFile(t, filepath.Join(root, "BepInEx", "plugins", "Kept.dll"), "assembly")
	link(t, filepath.Join(root, "nowhere"), filepath.Join(root, "BepInEx", "plugins", "Gone.dll"))

	files := hash(t, root, "BepInEx/plugins", exclusions(t))

	if files.Has("BepInEx/plugins/Gone.dll") || !files.Has("BepInEx/plugins/Kept.dll") {
		t.Errorf("got %v, want only the real file", files.Paths())
	}
}

func TestALinkBackUpTheTreeIsNotFollowedForever(t *testing.T) {
	root := t.TempDir()
	writeFile(t, filepath.Join(root, "BepInEx", "plugins", "Mod", "Mod.dll"), "assembly")
	link(t, filepath.Join(root, "BepInEx", "plugins"), filepath.Join(root, "BepInEx", "plugins", "Mod", "loop"))

	done := make(chan *fileset.Set, 1)

	go func() { done <- hash(t, root, "BepInEx/plugins", exclusions(t)) }()

	select {
	case files := <-done:
		if files.Len() != 1 || !files.Has("BepInEx/plugins/Mod/Mod.dll") {
			t.Errorf("got %v, want the one real file", files.Paths())
		}
	case <-time.After(10 * time.Second):
		t.Fatal("the walk followed a link loop")
	}
}
