// Package hashing walks the game install and hashes what it finds.
//
// Port of Sync.HashLocalFiles and Sync.GetFilesInDirectory in NarcoNet/Sync.cs. It must select
// exactly the same files as the C#.
package hashing

import (
	"context"
	"crypto/sha256"
	"encoding/hex"
	"errors"
	"io"
	"io/fs"
	"os"
	"path/filepath"
	"runtime"
	"strings"

	"golang.org/x/sync/errgroup"

	"gitlab.com/flir063-spt/narconet/narconetgo/internal/api"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/fileset"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/glob"
)

// Exclusions are the two layers a sync path is filtered through. Local ones do not apply to an
// enforced path.
type Exclusions struct {
	Remote *glob.Matcher
	Local  *glob.Matcher
}

func (e Exclusions) excludes(relativePath string, enforced bool) bool {
	if e.Remote.Matches(relativePath) {
		return true
	}

	return !enforced && e.Local.Matches(relativePath)
}

// Hasher walks and hashes an install rooted at GameRoot.
type Hasher struct {
	GameRoot string

	// Concurrency bounds how many files are read at once. Zero picks a default from the machine.
	Concurrency int

	// OnFile, when set, is called once per hashed file. It may run on any goroutine.
	OnFile func(relativePath string)
}

// HashLocal walks every sync path and hashes the active ones.
//
// A file covered by two overlapping paths is attributed to the first one, as in the C#. The server
// orders paths longest-first, so the more specific wins — and this must be handed that same order,
// or the two ends disagree about which path a file belongs to.
//
// isActive says which paths the caller actually wants back; nil means all of them. An inactive path
// is still walked, and still claims its files. Skipping it outright would leave them unclaimed for
// the catch-all above to pick up, and then a mod the player installed by hand under an opt-in path
// looks like a file the catch-all holds and the server does not — which reads as a removal. The
// server walks inactive paths for exactly this reason; the client has to agree with it.
func (h *Hasher) HashLocal(
	ctx context.Context, syncPaths []api.SyncPath, exclusions Exclusions, isActive func(api.SyncPath) bool,
) (*fileset.ByPath, error) {
	results := fileset.NewByPath()
	seen := make(map[string]struct{})

	for _, syncPath := range syncPaths {
		target := filepath.Join(h.GameRoot, filepath.FromSlash(syncPath.Path))

		found, err := h.collect(target, exclusions, syncPath.Enforced)
		if err != nil {
			return nil, err
		}

		fresh := make([]string, 0, len(found))
		for _, absolute := range found {
			key := fileset.Key(absolute)
			if _, already := seen[key]; already {
				continue
			}

			seen[key] = struct{}{}
			fresh = append(fresh, absolute)
		}

		// Claimed above, and that is all an inactive path is here for. Hashing is the expensive
		// half and there is nobody to give the result to.
		if isActive != nil && !isActive(syncPath) {
			continue
		}

		files, err := h.hashAll(ctx, fresh)
		if err != nil {
			return nil, err
		}

		results.Set(syncPath.Path, files)
	}

	return results, nil
}

// collect lists the files a sync path covers, excluding as it descends.
//
// Symbolic links are followed, as the C# does: Directory.Exists and Directory.GetDirectories see
// through them. A player who points a sync path, or a folder inside one, at storage elsewhere — a
// mods folder shared with the machine running the server, say — still has those files where the
// game reads them, so they are what has to be compared. Taking the link itself for a file handed
// a directory to the hasher, which failed the whole run with "read …: is a directory".
func (h *Hasher) collect(target string, exclusions Exclusions, enforced bool) ([]string, error) {
	info, err := os.Stat(target)
	if errors.Is(err, fs.ErrNotExist) {
		// A sync path the client does not have yet, or a link to something that is gone.
		return nil, nil
	}

	if err != nil {
		return nil, err
	}

	// A sync path may name a single file, for mods with assemblies outside BepInEx.
	if !info.IsDir() {
		return []string{target}, nil
	}

	return h.walk(target, exclusions, enforced, []os.FileInfo{info})
}

// walk lists what a directory holds. ancestors are the directories it was reached through, the
// directory itself last: a link back to one of them would otherwise be descended forever.
func (h *Hasher) walk(
	directory string, exclusions Exclusions, enforced bool, ancestors []os.FileInfo,
) ([]string, error) {
	entries, err := os.ReadDir(directory)
	if err != nil {
		return nil, err
	}

	var found []string

	for _, entry := range entries {
		absolute := filepath.Join(directory, entry.Name())
		if exclusions.excludes(h.relative(absolute), enforced) {
			continue
		}

		info, err := resolveDirectory(absolute, entry)
		if errors.Is(err, fs.ErrNotExist) {
			// A dangling link: nothing to hash, and nothing the game can read either. Left out
			// rather than failing the run; a file the server has there is written over it.
			continue
		}

		if err != nil {
			return nil, err
		}

		if info == nil {
			found = append(found, absolute)
			continue
		}

		if loops(info, ancestors) {
			continue
		}

		children, err := os.ReadDir(absolute)
		if err != nil {
			return nil, err
		}

		// An empty directory is an entry in its own right.
		if len(children) == 0 {
			found = append(found, absolute)
			continue
		}

		nested, err := h.walk(absolute, exclusions, enforced, append(ancestors[:len(ancestors):len(ancestors)], info))
		if err != nil {
			return nil, err
		}

		found = append(found, nested...)
	}

	return found, nil
}

// resolveDirectory returns the directory an entry is once any link is followed, or nil for anything
// else. A plain file costs nothing beyond the listing; a directory or a link costs one stat, which
// the loop check needs.
func resolveDirectory(absolute string, entry fs.DirEntry) (fs.FileInfo, error) {
	if !entry.IsDir() && entry.Type()&fs.ModeSymlink == 0 {
		return nil, nil
	}

	info, err := os.Stat(absolute)
	if err != nil || !info.IsDir() {
		return nil, err
	}

	return info, nil
}

// loops reports whether a directory is one the walk is already inside, which only a link can bring
// about. The C# has no such guard and would recurse until the path grew too long.
func loops(directory fs.FileInfo, ancestors []os.FileInfo) bool {
	for _, ancestor := range ancestors {
		if os.SameFile(directory, ancestor) {
			return true
		}
	}

	return false
}

// hashAll hashes files concurrently and returns them keyed by game-root-relative path.
func (h *Hasher) hashAll(ctx context.Context, absolutePaths []string) (*fileset.Set, error) {
	files := fileset.NewWithCapacity(len(absolutePaths))
	if len(absolutePaths) == 0 {
		return files, nil
	}

	type result struct {
		path string
		file api.ModFile
	}

	group, groupCtx := errgroup.WithContext(ctx)
	group.SetLimit(h.concurrency())

	hashed := make([]result, len(absolutePaths))

	for index, absolute := range absolutePaths {
		group.Go(func() error {
			if err := groupCtx.Err(); err != nil {
				return err
			}

			file, err := hashOne(absolute)
			if err != nil {
				return err
			}

			hashed[index] = result{path: h.relative(absolute), file: file}

			if h.OnFile != nil {
				h.OnFile(hashed[index].path)
			}

			return nil
		})
	}

	if err := group.Wait(); err != nil {
		return nil, err
	}

	for _, entry := range hashed {
		files.Add(entry.path, entry.file)
	}

	return files, nil
}

func hashOne(absolute string) (api.ModFile, error) {
	// Stat, not Lstat: an empty directory reached through a link is still a directory.
	info, err := os.Stat(absolute)
	if err != nil {
		return api.ModFile{}, err
	}

	if info.IsDir() {
		return api.ModFile{Directory: true}, nil
	}

	handle, err := os.Open(absolute)
	if err != nil {
		return api.ModFile{}, err
	}
	defer func() { _ = handle.Close() }()

	digest := sha256.New()
	if _, err := io.Copy(digest, handle); err != nil {
		return api.ModFile{}, err
	}

	return api.ModFile{Hash: hex.EncodeToString(digest.Sum(nil))}, nil
}

// relative turns an absolute path into the game-root-relative, forward-slash form.
func (h *Hasher) relative(absolute string) string {
	trimmed := strings.TrimPrefix(absolute, h.GameRoot)
	trimmed = strings.TrimPrefix(trimmed, string(os.PathSeparator))

	return filepath.ToSlash(trimmed)
}

func (h *Hasher) concurrency() int {
	if h.Concurrency > 0 {
		return h.Concurrency
	}

	if workers := runtime.NumCPU() * 4; workers > 0 {
		return workers
	}

	return 1
}
