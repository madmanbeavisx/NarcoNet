// Package console is the terminal frontend: what a sync run has to say, printed.
package console

import (
	"fmt"
	"os"
	"sort"
	"strings"

	"gitlab.com/flir063-spt/narconet/narconetgo/internal/apply"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/listing"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/runner"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/syncplan"
)

// maxListed caps how many paths are printed per category before summarising.
const maxListed = 20

// Reporter prints what a run is doing.
type Reporter struct {
	quiet bool
}

// NewReporter returns a reporter; quiet drops everything but headings and warnings.
func NewReporter(quiet bool) *Reporter {
	return &Reporter{quiet: quiet}
}

// Heading starts a section.
func (r *Reporter) Heading(message string) {
	fmt.Println()
	fmt.Println(message)
}

// Headingf is [Reporter.Heading] with formatting.
func (r *Reporter) Headingf(format string, arguments ...any) {
	r.Heading(fmt.Sprintf(format, arguments...))
}

// Detail says something only a curious reader wants; suppressed when quiet.
func (r *Reporter) Detail(message string) {
	if r.quiet {
		return
	}

	fmt.Println(" ", message)
}

// Detailf is [Reporter.Detail] with formatting.
func (r *Reporter) Detailf(format string, arguments ...any) {
	r.Detail(fmt.Sprintf(format, arguments...))
}

// Fact prints "label: value", which is what these lines have always been here.
func (r *Reporter) Fact(label, value string) {
	r.Detail(label + ": " + value)
}

// Warn says something worth reading even when quiet.
func (r *Reporter) Warn(message string) {
	fmt.Fprintln(os.Stderr, "  warning:", message)
}

// Warnf is [Reporter.Warn] with formatting.
func (r *Reporter) Warnf(format string, arguments ...any) {
	r.Warn(fmt.Sprintf(format, arguments...))
}

// Profile says which profile this client claimed and whether the server honoured it.
func (r *Reporter) Profile(requested, applied string) {
	switch {
	case requested == "":
		r.Detail("profile: none, syncing as a standard client")
	case strings.EqualFold(requested, applied):
		r.Detailf("profile: %s", requested)
	default:
		r.Warnf("this client asked to sync as profile %q but the server did not apply it — "+
			"either it is not defined in the server config, or the server predates profiles", requested)
	}
}

// Plan prints what the run intends to do, before it does any of it.
func (r *Reporter) Plan(plan syncplan.Plan, deleteRemoved bool) {
	for _, wipe := range plan.FullWipes() {
		if wipe.WipeRefused {
			r.Warnf("refusing to delete %d file(s) under %q: the server lists no files at all there, "+
				"which usually means the path is missing or misconfigured on the server. "+
				"Ask your admin to check it, or pass --allow-full-path-wipes if the deletion is intended",
				wipe.FullWipe, wipe.SyncPath.Path)
			continue
		}

		r.Warnf("deleting all %d file(s) under %q because the server lists none and full path wipes are allowed",
			wipe.FullWipe, wipe.SyncPath.Path)
	}

	if skipped := plan.Skipped(); len(skipped) > 0 {
		r.Headingf("%d file(s) left for the in-game client, which can replace them:", len(skipped))
		r.List(skipped)
	}

	for _, path := range plan.Paths {
		if !path.Uninstalling {
			continue
		}

		reason := "switched off here"
		if path.SyncPath.Retired {
			reason = "removed from the server"
		}

		if path.SyncPath.Path == listing.GroupPath {
			reason = "only for a group you are no longer in"
		}

		r.Detailf("uninstalling %q (%s): %d file(s) to remove", path.SyncPath.Path, reason, len(path.Removed))

		// Named, not counted. "I removed the mod and there are still files there" is the obvious
		// next question, and the answer is that NarcoNet did not put them there.
		if len(path.Kept) > 0 {
			r.Detailf("%d file(s) under it are not ours and stay:", len(path.Kept))
			r.List(path.Kept)
		}
	}

	downloads := plan.DownloadPaths()
	deletions := plan.Deletions(deleteRemoved)
	directories := plan.Directories()

	if len(downloads)+len(deletions)+len(directories) == 0 {
		return
	}

	r.Headingf("%d change(s) to make:", len(downloads)+len(deletions)+len(directories))

	if len(downloads) > 0 {
		r.Detailf("%d file(s) to download", len(downloads))
		r.List(downloads)
	}

	if len(directories) > 0 {
		r.Detailf("%d directory/directories to create", len(directories))
		r.List(directories)
	}

	if len(deletions) > 0 {
		r.Detailf("%d file(s) to delete", len(deletions))
		r.List(deletions)
	}
}

// List prints paths, summarising once there are more than a reader will take in.
func (r *Reporter) List(paths []string) {
	if r.quiet {
		return
	}

	sorted := make([]string, len(paths))
	copy(sorted, paths)
	sort.Strings(sorted)

	for index, path := range sorted {
		if index == maxListed {
			fmt.Printf("      … and %d more\n", len(sorted)-maxListed)
			break
		}

		fmt.Println("     ", path)
	}
}

// Progress prints one step of the work.
func (r *Reporter) Progress(update apply.Progress) {
	if r.quiet {
		return
	}

	fmt.Printf("  [%d/%d] %s %s\n", update.Done, update.Total, update.Action, update.Path)
}

// Result prints what the run came to.
func (r *Reporter) Result(result apply.Result) {
	for _, problem := range result.Problems {
		r.Warn(problem)
	}

	for _, kept := range result.Kept {
		r.Detailf("left %s alone: it is excluded, or something has written to it since", kept)
	}

	r.Headingf("Done: %d downloaded, %d created, %d deleted.",
		result.Downloaded, result.DirsMade, result.Deleted)

	if len(result.Problems) > 0 {
		r.Headingf("%d problem(s) above were not resolved; the in-game client will report what is left.",
			len(result.Problems))
	}
}

// The terminal is one of two frontends over the same run; this is where a drift between them
// becomes a compile error rather than a nil method at the call site.
var _ runner.Reporter = (*Reporter)(nil)
