// Package apply carries out a sync plan against the install.
//
// Nothing is locked before the game starts, so files are written in place. RestartRequired does not
// apply here.
package apply

import (
	"context"
	"errors"
	"fmt"
	"io"
	"io/fs"
	"os"
	"path/filepath"
	"sync"

	"golang.org/x/sync/errgroup"

	"gitlab.com/flir063-spt/narconet/narconetgo/internal/client"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/fileset"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/gameroot"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/glob"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/syncplan"
)

// Applier writes a plan into an install.
type Applier struct {
	Install gameroot.Install
	Client  *client.Client

	// Concurrency bounds simultaneous downloads.
	Concurrency int

	// Protected are game-root-relative paths never to write or delete, folded with fileset.Key.
	Protected map[string]struct{}

	// Excluded is the server's exclusion list, re-checked here at the moment of deletion. The
	// comparison already dropped these, but it ran minutes ago — and for a staged update, sessions
	// ago — so this is what makes "an excluded file is never touched" a property of the install
	// rather than of a comparison someone may since have invalidated.
	Excluded *glob.Matcher

	// Owner is who created files should belong to, or nil to leave that to the process. See
	// OwnerFromEnv: it exists for the container that runs the game as root against a bind mount.
	Owner *Owner

	// OnProgress, when set, is called as work completes. It may run on any goroutine.
	OnProgress func(Progress)

	ownOnce sync.Once
	ownErr  error
}

// Progress is one completed action.
type Progress struct {
	Action string
	Path   string
	Done   int
	Total  int
}

// Result is what applying a plan did.
type Result struct {
	Downloaded int
	Deleted    int
	DirsMade   int

	// Kept are removals that were declined: an excluded path, or a directory something has put
	// files into since the comparison.
	Kept []string

	Problems []string
}

// Apply carries out the plan. Downloads run before deletions, so a failed download leaves nothing
// already deleted.
func (a *Applier) Apply(ctx context.Context, plan syncplan.Plan, deleteRemoved bool) (Result, error) {
	var result Result

	downloads := plan.Downloads()
	if err := a.download(ctx, downloads, &result); err != nil {
		return result, err
	}

	for _, directory := range plan.Directories() {
		target, err := a.Install.SafePath(directory)
		if err != nil {
			result.Problems = append(result.Problems, err.Error())
			continue
		}

		if err := a.mkdirAll(target); err != nil {
			result.Problems = append(result.Problems, fmt.Sprintf("creating %s: %v", directory, err))
			continue
		}

		result.DirsMade++
		a.report("created", directory, result.DirsMade, len(plan.Directories()))
	}

	deletions := plan.Deletions(deleteRemoved)
	for index, file := range deletions {
		if a.isProtected(file) {
			continue
		}

		removed, err := a.remove(file)
		if err != nil {
			result.Problems = append(result.Problems, fmt.Sprintf("deleting %s: %v", file, err))
			continue
		}

		if !removed {
			result.Kept = append(result.Kept, file)
			continue
		}

		result.Deleted++
		a.report("deleted", file, index+1, len(deletions))
	}

	result.Problems = append(result.Problems, a.ownershipProblem()...)

	return result, nil
}

func (a *Applier) download(ctx context.Context, files []string, result *Result) error {
	if len(files) == 0 {
		return nil
	}

	group, groupCtx := errgroup.WithContext(ctx)
	group.SetLimit(a.concurrency())

	var mutex sync.Mutex

	for _, file := range files {
		group.Go(func() error {
			if a.isProtected(file) || a.excluded(file) {
				return nil
			}

			if err := a.downloadOne(groupCtx, file); err != nil {
				if groupCtx.Err() != nil {
					return err
				}

				mutex.Lock()
				result.Problems = append(result.Problems, fmt.Sprintf("downloading %s: %v", file, err))
				mutex.Unlock()

				return nil
			}

			mutex.Lock()
			result.Downloaded++
			done := result.Downloaded
			mutex.Unlock()

			a.report("downloaded", file, done, len(files))

			return nil
		})
	}

	return group.Wait()
}

// downloadOne writes to a temporary file beside the destination, then renames it into place.
func (a *Applier) downloadOne(ctx context.Context, relativePath string) error {
	destination, err := a.Install.SafePath(relativePath)
	if err != nil {
		return err
	}

	if err := a.mkdirAll(filepath.Dir(destination)); err != nil {
		return err
	}

	temporary, err := os.CreateTemp(filepath.Dir(destination), "*"+gameroot.PartExtension)
	if err != nil {
		return err
	}

	// Handed over before the rename, so the file is never briefly visible under the wrong owner.
	a.own(temporary.Name())

	cleanup := func() {
		_ = temporary.Close()
		_ = os.Remove(temporary.Name())
	}

	if err := a.Client.Download(ctx, relativePath, temporary, nil); err != nil {
		cleanup()
		return err
	}

	if err := temporary.Close(); err != nil {
		_ = os.Remove(temporary.Name())
		return err
	}

	if err := os.Rename(temporary.Name(), destination); err != nil {
		_ = os.Remove(temporary.Name())
		return err
	}

	return nil
}

// remove carries out one removal, and reports whether it went ahead.
//
// A directory reaches a removal list only while empty — the walk lists an empty directory as an
// entry in its own right and descends into every other one — so anything inside it now arrived after
// the comparison, which is exactly the case a recursive delete used to take with it. A mod that
// writes its state on startup gets its file back that way, sometimes hours later when the staged
// update is finally applied.
func (a *Applier) remove(relativePath string) (bool, error) {
	if a.excluded(relativePath) {
		return false, nil
	}

	target, err := a.Install.SafePath(relativePath)
	if err != nil {
		return false, err
	}

	info, err := os.Lstat(target)
	if errors.Is(err, fs.ErrNotExist) {
		return false, nil
	}

	if err != nil {
		return false, err
	}

	if info.IsDir() {
		entries, readErr := os.ReadDir(target)
		if readErr != nil {
			return false, readErr
		}

		if len(entries) > 0 {
			return false, nil
		}
	}

	if err := os.Remove(target); err != nil {
		return false, err
	}

	return true, nil
}

func (a *Applier) isProtected(relativePath string) bool {
	if a.Protected == nil {
		return false
	}

	_, protected := a.Protected[fileset.Key(relativePath)]

	return protected
}

func (a *Applier) excluded(relativePath string) bool {
	return a.Excluded.Matches(relativePath)
}

func (a *Applier) report(action, path string, done, total int) {
	if a.OnProgress != nil {
		a.OnProgress(Progress{Action: action, Path: path, Done: done, Total: total})
	}
}

func (a *Applier) concurrency() int {
	if a.Concurrency > 0 {
		return a.Concurrency
	}

	return 8
}

// copyFile copies one file, creating the destination's directory.
func (a *Applier) copyFile(source, destination string) error {
	if err := a.mkdirAll(filepath.Dir(destination)); err != nil {
		return err
	}

	in, err := os.Open(source)
	if err != nil {
		return err
	}
	defer func() { _ = in.Close() }()

	out, err := os.Create(destination)
	if err != nil {
		return err
	}

	a.own(destination)

	if _, err := io.Copy(out, in); err != nil {
		_ = out.Close()
		return err
	}

	return out.Close()
}

// ProtectedSet folds paths for the Protected map.
func ProtectedSet(relativePaths ...string) map[string]struct{} {
	protected := make(map[string]struct{}, len(relativePaths))
	for _, path := range relativePaths {
		if path != "" {
			protected[fileset.Key(path)] = struct{}{}
		}
	}

	return protected
}

// SelfPath returns this executable's path relative to the game root, or empty when it sits outside.
func SelfPath(install gameroot.Install) string {
	executable, err := os.Executable()
	if err != nil {
		return ""
	}

	if resolved, resolveErr := filepath.EvalSymlinks(executable); resolveErr == nil {
		executable = resolved
	}

	relative, err := filepath.Rel(install.Root, executable)
	if err != nil || relative == ".." || filepath.IsAbs(relative) {
		return ""
	}

	if len(relative) >= 2 && relative[:2] == ".." {
		return ""
	}

	return filepath.ToSlash(relative)
}
