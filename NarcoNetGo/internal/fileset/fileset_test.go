package fileset_test

import (
	"testing"

	"gitlab.com/flir063-spt/narconet/narconetgo/internal/api"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/fileset"
)

// A current server sends one spelling, but an older one may still send both, and Go randomises map
// iteration. Without a fixed order the survivor is re-rolled every run, so the file the client kept
// last launch looks changed this launch and downloads again — forever, on roughly half of them.
func TestFromRemoteKeepsTheSameSpellingEveryTime(t *testing.T) {
	t.Parallel()

	remote := map[string]map[string]api.ModFile{
		"BepInEx/plugins": {
			"BepInEx/plugins/Mod.dll": {Hash: "upper"},
			"BepInEx/plugins/mod.dll": {Hash: "lower"},
		},
	}

	// Repeated because a single pass can agree with an unstable implementation by luck.
	for range 50 {
		files := fileset.FromRemote(remote).GetOrEmpty("BepInEx/plugins")

		if files.Len() != 1 {
			t.Fatalf("two spellings of one path should fold to one entry, got %d", files.Len())
		}

		entry, ok := files.Get("BepInEx/plugins/mod.dll")
		if !ok {
			t.Fatal("folded lookup should find the entry whichever spelling won")
		}

		// Ordinal-first, the same rule the server applies when it picks what to serve.
		if entry.Path != "BepInEx/plugins/Mod.dll" {
			t.Fatalf("expected the ordinally first spelling to win, got %q", entry.Path)
		}
	}
}

func TestFromRemoteLeavesDistinctPathsAlone(t *testing.T) {
	t.Parallel()

	remote := map[string]map[string]api.ModFile{
		"BepInEx/plugins": {
			"BepInEx/plugins/one.dll": {Hash: "a"},
			"BepInEx/plugins/two.dll": {Hash: "b"},
		},
	}

	if got := fileset.FromRemote(remote).GetOrEmpty("BepInEx/plugins").Len(); got != 2 {
		t.Fatalf("expected both files, got %d", got)
	}
}
