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
)

// pendingManifest is the non-file half of a staged update. Mirrors NarcoNet/PendingUpdateManifest.cs.
type pendingManifest struct {
	DirectoriesToCreate []string `json:"DirectoriesToCreate"`
	FilesToRemove       []string `json:"FilesToRemove"`
}

// PendingResult is what resuming a staged update did.
type PendingResult struct {
	FilesCopied  int
	DirsCreated  int
	FilesRemoved int
	Problems     []string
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

	if err := a.copyStaged(staging, &result); err != nil {
		return result, err
	}

	for _, directory := range manifest.DirectoriesToCreate {
		if err := os.MkdirAll(a.Install.Path(directory), 0o755); err != nil {
			result.Problems = append(result.Problems, fmt.Sprintf("creating %s: %v", directory, err))
			continue
		}

		result.DirsCreated++
	}

	for _, file := range manifest.FilesToRemove {
		if a.isProtected(file) {
			continue
		}

		if err := os.RemoveAll(a.Install.Path(file)); err != nil {
			result.Problems = append(result.Problems, fmt.Sprintf("removing %s: %v", file, err))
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

// copyStaged copies the staged mirror over the game root.
func (a *Applier) copyStaged(staging string, result *PendingResult) error {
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

		if a.isProtected(filepath.ToSlash(relative)) {
			return nil
		}

		if err := copyFile(source, a.Install.Path(filepath.ToSlash(relative))); err != nil {
			result.Problems = append(result.Problems, fmt.Sprintf("applying staged %s: %v", relative, err))
			return nil
		}

		result.FilesCopied++

		return nil
	})
}

// SweepRenamed removes the .narconet_old files the in-game client leaves behind. Mirrors
// NarcoPlugin.CleanupRenamedFiles.
func (a *Applier) SweepRenamed(syncPaths []string) (int, error) {
	removed := 0

	for _, syncPath := range syncPaths {
		root := a.Install.Path(syncPath)

		err := filepath.WalkDir(root, func(path string, entry fs.DirEntry, err error) error {
			if err != nil {
				if errors.Is(err, fs.ErrNotExist) {
					return nil
				}

				return err
			}

			if entry.IsDir() || !strings.HasSuffix(entry.Name(), gameroot.OldExtension) {
				return nil
			}

			if removeErr := os.Remove(path); removeErr != nil {
				return nil //nolint:nilerr // a leftover we cannot remove is not worth failing over
			}

			removed++

			return nil
		})
		if err != nil && !errors.Is(err, fs.ErrNotExist) {
			return removed, fmt.Errorf("sweeping %s for %s files: %w", syncPath, gameroot.OldExtension, err)
		}
	}

	return removed, nil
}
