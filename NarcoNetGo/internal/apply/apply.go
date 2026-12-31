// Package apply carries out a sync plan against the install.
//
// Nothing is locked before the game starts, so files are written in place. RestartRequired does not
// apply here.
package apply

import (
	"context"
	"crypto/sha256"
	"encoding/hex"
	"errors"
	"fmt"
	"hash"
	"io"
	"io/fs"
	"os"
	"path/filepath"
	"strings"
	"sync"
	"time"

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

	// RetryDelay is the step in the backoff between download attempts: the nth retry waits n times
	// this. Zero picks a default. Tests set it negative to retry without waiting.
	RetryDelay time.Duration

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

	// Failed is the per-file half of Problems: which file, what was being done to it, and why it
	// did not happen. Structured so a caller can list them the way it listed the plan, rather than
	// having to pick paths back out of prose.
	Failed []Failure
}

// Failure is one file the run could not do what it intended to.
type Failure struct {
	Path string

	// Action is download, delete or create — the same words the plan used for it.
	Action string

	Reason string
}

// underway is each action as the prose line names it. Spelled out rather than derived: "delete"
// plus "ing" is not a word.
var underway = map[string]string{
	"download": "downloading",
	"delete":   "deleting",
	"create":   "creating",
}

// fail records one file the run could not carry out, both structured and as the prose line callers
// have always printed.
func (r *Result) fail(path, action string, err error) {
	r.Failed = append(r.Failed, Failure{Path: path, Action: action, Reason: err.Error()})
	r.Problems = append(r.Problems, fmt.Sprintf("%s %s: %v", underway[action], path, err))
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

		if err := a.MkdirAll(target); err != nil {
			result.fail(directory, "create", err)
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
			result.fail(file, "delete", err)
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

func (a *Applier) download(ctx context.Context, files []syncplan.Download, result *Result) error {
	if len(files) == 0 {
		return nil
	}

	group, groupCtx := errgroup.WithContext(ctx)
	group.SetLimit(a.concurrency())

	var mutex sync.Mutex

	for _, file := range files {
		group.Go(func() error {
			if a.isProtected(file.Path) || a.excluded(file.Path) {
				return nil
			}

			if err := a.downloadOne(groupCtx, file); err != nil {
				if groupCtx.Err() != nil {
					return err
				}

				mutex.Lock()
				result.fail(file.Path, "download", err)
				mutex.Unlock()

				return nil
			}

			mutex.Lock()
			result.Downloaded++
			done := result.Downloaded
			mutex.Unlock()

			a.report("downloaded", file.Path, done, len(files))

			return nil
		})
	}

	return group.Wait()
}

// downloadAttempts is how many times one file is fetched before it is called a failure.
const downloadAttempts = 5

// downloadOne fetches one file, retrying a failed or mangled transfer.
//
// The retry lives here rather than in the client because every attempt needs a scratch file of its
// own: retrying into a writer that already holds a partial body appends to it, and two half
// downloads stuck together is not something a hash check should have to be the last line against.
func (a *Applier) downloadOne(ctx context.Context, file syncplan.Download) error {
	destination, err := a.Install.SafePath(file.Path)
	if err != nil {
		return err
	}

	if err := a.MkdirAll(filepath.Dir(destination)); err != nil {
		return err
	}

	var (
		lastErr   error
		reasked   bool
		attempted int
	)

	for attempt := 1; attempt <= downloadAttempts; attempt++ {
		attempted = attempt

		if err := ctx.Err(); err != nil {
			return err
		}

		if wait := time.Duration(attempt-1) * a.retryDelay(); attempt > 1 && wait > 0 {
			select {
			case <-ctx.Done():
				return ctx.Err()
			case <-time.After(wait):
			}
		}

		err := a.downloadAttempt(ctx, file, destination)
		if err == nil {
			return nil
		}

		if errors.Is(err, context.Canceled) || errors.Is(err, context.DeadlineExceeded) {
			return err
		}

		lastErr = err

		// A mismatch may not be a mangled transfer at all: the file can have changed on the server
		// after it was listed, and then every attempt compares fresh bytes against an expectation
		// that was already out of date. Ask once what the hash is now, and if the answer moved,
		// carry on against the new one — otherwise the retries are certain to fail the same way.
		var mismatch *MismatchError
		if errors.As(err, &mismatch) && !reasked {
			reasked = true

			if fresh, ok := a.currentHash(ctx, file); ok && !strings.EqualFold(fresh, file.Hash) {
				file.Hash = fresh
				lastErr = nil

				// Not counted as an attempt: nothing was wrong with the transfer, only with what it
				// was being held to.
				attempt--
			}
		}
	}

	return fmt.Errorf("downloading %s after %d attempts: %w", file.Path, attempted, lastErr)
}

// downloadAttempt is one try, from an empty scratch file beside the destination.
//
// What arrived is checked against the hash the server advertised before the rename, so a body
// mangled in transit is discarded rather than installed: the install keeps the copy it already had.
func (a *Applier) downloadAttempt(ctx context.Context, file syncplan.Download, destination string) error {
	temporary, err := os.CreateTemp(filepath.Dir(destination), "*"+gameroot.PartExtension)
	if err != nil {
		return err
	}

	// Handed over before the rename, so the file is never briefly visible under the wrong owner.
	a.Own(temporary.Name())

	discard := func(cause error) error {
		_ = temporary.Close()
		_ = os.Remove(temporary.Name())

		return cause
	}

	// The body is written and hashed in one pass, so verifying costs no extra read.
	digest := sha256.New()

	if err := a.Client.DownloadOnce(ctx, file.Path, io.MultiWriter(temporary, digest), nil); err != nil {
		return discard(err)
	}

	if err := temporary.Close(); err != nil {
		_ = os.Remove(temporary.Name())
		return err
	}

	if err := verifyDownload(file, digest); err != nil {
		_ = os.Remove(temporary.Name())
		return err
	}

	if err := os.Rename(temporary.Name(), destination); err != nil {
		_ = os.Remove(temporary.Name())
		return err
	}

	return nil
}

// currentHash re-asks the server what this file hashes to now.
//
// Scoped to the one sync path it was listed under rather than the whole server, so the extra request
// costs one path's listing and only on a mismatch.
func (a *Applier) currentHash(ctx context.Context, file syncplan.Download) (string, bool) {
	if a.Client == nil || file.SyncPath == "" {
		return "", false
	}

	hashes, err := a.Client.Hashes(ctx, []string{file.SyncPath})
	if err != nil {
		return "", false
	}

	files, listed := hashes[file.SyncPath]
	if !listed {
		return "", false
	}

	current, held := files[file.Path]
	if !held || current.Hash == "" {
		return "", false
	}

	return current.Hash, true
}

// verifyDownload compares what arrived with what was advertised.
//
// An empty advertised hash is not a failure: the contract defines it as "the server could not read
// this file", so there is nothing to compare against and refusing would make the file impossible to
// download at all.
func verifyDownload(file syncplan.Download, digest hash.Hash) error {
	if file.Hash == "" {
		return nil
	}

	actual := hex.EncodeToString(digest.Sum(nil))
	if strings.EqualFold(actual, file.Hash) {
		return nil
	}

	return &MismatchError{Path: file.Path, Expected: file.Hash, Actual: actual}
}

// MismatchError is a download that did not come to what it was offered as.
//
// Typed because the two causes want different handling: a mangled transfer is worth retrying as-is,
// while a file the server changed after it listed it is worth asking about again. They are told
// apart by whether the server still advertises the same hash.
type MismatchError struct {
	Path     string
	Expected string
	Actual   string
}

func (e *MismatchError) Error() string {
	return fmt.Sprintf(
		"%s does not match what the server advertised (expected %s, got %s); discarded rather than installed",
		e.Path, e.Expected, e.Actual)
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

	// A link to a directory is the player's own plumbing — a folder kept on other storage — and
	// the walk saw it as the directory it points at. Removing that empty directory would take the
	// link with it, not the directory, so it is left alone. A link to a file is removed like the
	// file: it is the link that sits where the server says nothing should be.
	if info.Mode()&fs.ModeSymlink != 0 {
		if resolved, statErr := os.Stat(target); statErr == nil && resolved.IsDir() {
			return false, nil
		}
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

	a.removeEmptiedAbove(target)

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

func (a *Applier) retryDelay() time.Duration {
	if a.RetryDelay == 0 {
		return time.Second
	}

	return a.RetryDelay
}

func (a *Applier) concurrency() int {
	if a.Concurrency > 0 {
		return a.Concurrency
	}

	return 8
}

// copyFile copies one file, creating the destination's directory.
func (a *Applier) copyFile(source, destination string) error {
	if err := a.MkdirAll(filepath.Dir(destination)); err != nil {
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

	a.Own(destination)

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
	executable, err := gameroot.Executable()
	if err != nil {
		return ""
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
