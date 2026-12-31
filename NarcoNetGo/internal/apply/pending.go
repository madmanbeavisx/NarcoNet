package apply

import (
	"encoding/json"
	"errors"
	"fmt"
	"io/fs"
	"os"
	"path/filepath"
	"strings"

	"gitlab.com/flir063-spt/narconet/narconetgo/internal/gameroot"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/glob"
)

// pendingManifest is the non-file half of a staged update. Mirrors NarcoNet/PendingUpdateManifest.cs.
type pendingManifest struct {
	DirectoriesToCreate []string `json:"DirectoriesToCreate"`
	FilesToRemove       []string `json:"FilesToRemove"`

	// Exclusions the manifest was built under. Carried in the file because a staged update is
	// applied before this run has asked the server anything, and a removal decided last week must
	// still answer to what is excluded. Absent in a manifest an older client staged.
	Exclusions []string `json:"Exclusions"`
}

// PendingResult is what resuming a staged update did.
type PendingResult struct {
	FilesCopied  int
	DirsCreated  int
	FilesRemoved int

	// Kept are removals that were declined: an excluded path, or a directory something has put
	// files into since the update was staged.
	Kept []string

	Problems []string
}

// Applied reports whether anything was staged.
func (r PendingResult) Applied() bool {
	return r.FilesCopied+r.DirsCreated+r.FilesRemoved > 0
}

// ResumePending applies an update the in-game client staged but never got to apply, then clears the
// staging area. Run before comparing anything, or the in-game client later copies stale files over
// this run's work.
func (a *Applier) ResumePending() (PendingResult, error) {
	var result PendingResult

	staging := a.Install.Path(gameroot.PendingUpdateDir)
	manifestPath := a.Install.Path(gameroot.PendingManifest)

	info, err := os.Stat(staging)
	if errors.Is(err, fs.ErrNotExist) {
		// A manifest with no staged files is leftover state.
		if removeErr := os.Remove(manifestPath); removeErr != nil && !errors.Is(removeErr, fs.ErrNotExist) {
			result.Problems = append(result.Problems, fmt.Sprintf("removing %s: %v", gameroot.PendingManifest, removeErr))
		}

		return result, nil
	}

	if err != nil {
		return result, fmt.Errorf("looking at %s: %w", gameroot.PendingUpdateDir, err)
	}

	if !info.IsDir() {
		return result, fmt.Errorf("%s is not a directory", gameroot.PendingUpdateDir)
	}

	manifest := a.readPendingManifest(manifestPath, &result)
	excluded := a.stagedExclusions(manifest, &result)

	if err := a.copyStaged(staging, excluded, &result); err != nil {
		return result, err
	}

	for _, directory := range manifest.DirectoriesToCreate {
		if err := a.MkdirAll(a.Install.Path(directory)); err != nil {
			result.Problems = append(result.Problems, fmt.Sprintf("creating %s: %v", directory, err))
			continue
		}

		result.DirsCreated++
	}

	for _, file := range manifest.FilesToRemove {
		if a.isProtected(file) {
			continue
		}

		if excluded.Matches(file) {
			result.Kept = append(result.Kept, file)
			continue
		}

		removed, err := a.remove(file)
		if err != nil {
			result.Problems = append(result.Problems, fmt.Sprintf("removing %s: %v", file, err))
			continue
		}

		if !removed {
			result.Kept = append(result.Kept, file)
			continue
		}

		result.FilesRemoved++
	}

	// Cleared only once everything landed, so a failure is retried.
	if len(result.Problems) == 0 {
		if err := os.RemoveAll(staging); err != nil {
			return result, fmt.Errorf("clearing %s: %w", gameroot.PendingUpdateDir, err)
		}

		if err := os.Remove(manifestPath); err != nil && !errors.Is(err, fs.ErrNotExist) {
			return result, fmt.Errorf("removing %s: %w", gameroot.PendingManifest, err)
		}
	}

	// After the staging area is cleared: the files landed, so ownership we could not set is worth
	// saying and not worth replaying the whole update over.
	result.Problems = append(result.Problems, a.ownershipProblem()...)

	return result, nil
}

// readPendingManifest loads the manifest. An unreadable one is not fatal, only its deletions are
// lost.
func (a *Applier) readPendingManifest(path string, result *PendingResult) pendingManifest {
	var manifest pendingManifest

	contents, err := os.ReadFile(path)
	if errors.Is(err, fs.ErrNotExist) {
		return manifest
	}

	if err != nil {
		result.Problems = append(result.Problems, fmt.Sprintf("reading %s: %v", gameroot.PendingManifest, err))
		return manifest
	}

	if err := json.Unmarshal(contents, &manifest); err != nil {
		result.Problems = append(result.Problems, fmt.Sprintf("parsing %s: %v", gameroot.PendingManifest, err))
	}

	return manifest
}

// stagedExclusions compiles the exclusions the manifest was written under, falling back to this
// run's own list for a manifest from a client that did not record them. A pattern that will not
// compile is reported and dropped: the staged update still has to land.
func (a *Applier) stagedExclusions(manifest pendingManifest, result *PendingResult) *glob.Matcher {
	if len(manifest.Exclusions) == 0 {
		return a.Excluded
	}

	matcher, err := glob.NewMatcher(manifest.Exclusions)
	if err != nil {
		result.Problems = append(result.Problems,
			fmt.Sprintf("reading the exclusions in %s: %v", gameroot.PendingManifest, err))

		return a.Excluded
	}

	return matcher
}

// copyStaged copies the staged mirror over the game root.
func (a *Applier) copyStaged(staging string, excluded *glob.Matcher, result *PendingResult) error {
	return filepath.WalkDir(staging, func(source string, entry fs.DirEntry, err error) error {
		if err != nil {
			return err
		}

		if entry.IsDir() {
			return nil
		}

		relative, err := filepath.Rel(staging, source)
		if err != nil {
			return err
		}

		if a.isProtected(filepath.ToSlash(relative)) || excluded.Matches(filepath.ToSlash(relative)) {
			return nil
		}

		// Walked out of the staging mirror, so it cannot hold ".." — unless a link put it there.
		// Checked anyway: this copies over the game folder, and the check costs nothing next to it.
		destination, err := a.Install.SafePath(filepath.ToSlash(relative))
		if err != nil {
			result.Problems = append(result.Problems, err.Error())
			return nil
		}

		if err := a.copyFile(source, destination); err != nil {
			result.Problems = append(result.Problems, fmt.Sprintf("applying staged %s: %v", relative, err))
			return nil
		}

		result.FilesCopied++

		return nil
	})
}

// SweepTransient removes the scratch files a previous run left inside the sync paths: a
// .narconet_old the in-game client renamed aside because it could not replace it, and a
// .narconet_part from a download that was killed before it could be renamed into place. Mirrors
// NarcoPlugin.CleanupTransientFiles.
func (a *Applier) SweepTransient(syncPaths []string) (int, error) {
	removed := 0
	suffixes := []string{gameroot.OldExtension, gameroot.PartExtension}

	for _, syncPath := range syncPaths {
		root, err := a.Install.SafePath(syncPath)
		if err != nil {
			return removed, err
		}

		err = filepath.WalkDir(root, func(path string, entry fs.DirEntry, err error) error {
			if err != nil {
				if errors.Is(err, fs.ErrNotExist) {
					return nil
				}

				return err
			}

			if entry.IsDir() || !hasAnySuffix(entry.Name(), suffixes) {
				return nil
			}

			if removeErr := os.Remove(path); removeErr != nil {
				return nil //nolint:nilerr // a leftover we cannot remove is not worth failing over
			}

			removed++
			a.removeEmptiedAbove(path)

			return nil
		})
		if err != nil && !errors.Is(err, fs.ErrNotExist) {
			return removed, fmt.Errorf("sweeping %s for leftover files: %w", syncPath, err)
		}
	}

	return removed, nil
}

func hasAnySuffix(name string, suffixes []string) bool {
	for _, suffix := range suffixes {
		if strings.HasSuffix(name, suffix) {
			return true
		}
	}

	return false
}
