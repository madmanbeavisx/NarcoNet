// Package apply carries out a sync plan against the install.
//
// Nothing is locked before the game starts, so files are written in place. RestartRequired does not
// apply here.
package apply

import (
	"context"
	"fmt"
	"io"
	"os"
	"path/filepath"
	"sync"

	"golang.org/x/sync/errgroup"

	"gitlab.com/flir063-spt/narconet/narconetgo/internal/client"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/fileset"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/gameroot"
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

	// OnProgress, when set, is called as work completes. It may run on any goroutine.
	OnProgress func(Progress)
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
	Problems   []string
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
		if err := os.MkdirAll(a.Install.Path(directory), 0o755); err != nil {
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

		if err := os.RemoveAll(a.Install.Path(file)); err != nil {
			result.Problems = append(result.Problems, fmt.Sprintf("deleting %s: %v", file, err))
			continue
		}

		result.Deleted++
		a.report("deleted", file, index+1, len(deletions))
	}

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
			if a.isProtected(file) {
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
	destination := a.Install.Path(relativePath)
	if err := os.MkdirAll(filepath.Dir(destination), 0o755); err != nil {
		return err
	}

	temporary, err := os.CreateTemp(filepath.Dir(destination), ".narconet-*")
	if err != nil {
		return err
	}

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

func (a *Applier) isProtected(relativePath string) bool {
	if a.Protected == nil {
		return false
	}

	_, protected := a.Protected[fileset.Key(relativePath)]

	return protected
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
func copyFile(source, destination string) error {
	if err := os.MkdirAll(filepath.Dir(destination), 0o755); err != nil {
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
