package apply

import (
	"io/fs"
	"os"
	"path/filepath"
	"strings"
)

// permanent are the folders mods are installed in, besides everything at the top and right under
// BepInEx. Lower case, compared that way.
var permanent = map[string]bool{
	"spt_runtime/user":      true,
	"spt_runtime/user/mods": true,
	"spt/user":              true,
	"spt/user/mods":         true,
	"user/mods":             true,
}

// removeEmptiedAbove removes the folder a removed path was in if nothing is left in it, and then the
// ones above it in the same way. Mirrors EmptiedFolders.RemoveAbove.
//
// The walk lists an empty folder as an entry of its own, so one left behind would be a difference to
// ask about on the next run. A folder that cannot be removed is no reason to call the removal failed.
func (a *Applier) removeEmptiedAbove(removed string) {
	for folder := filepath.Dir(removed); ; folder = filepath.Dir(folder) {
		relative, err := filepath.Rel(a.Install.Root, folder)
		if err != nil || !filepath.IsLocal(relative) || isPermanent(filepath.ToSlash(relative)) {
			return
		}

		// A link is the player's own plumbing, see remove.
		info, err := os.Lstat(folder)
		if err != nil || !info.IsDir() || info.Mode()&(fs.ModeSymlink|fs.ModeIrregular) != 0 {
			return
		}

		// Refuses a folder with anything in it.
		if err := os.Remove(folder); err != nil {
			return
		}
	}
}

func isPermanent(folder string) bool {
	folder = strings.ToLower(folder)
	depth := strings.Count(folder, "/")

	return depth == 0 || (depth == 1 && strings.HasPrefix(folder, "bepinex/")) || permanent[folder]
}
