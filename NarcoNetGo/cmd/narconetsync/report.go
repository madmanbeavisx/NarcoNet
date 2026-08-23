package main

import (
	"fmt"
	"os"
	"sort"
	"strings"

	"gitlab.com/flir063-spt/narconet/narconetgo/internal/apply"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/syncplan"
)

// maxListed caps how many paths are printed per category before summarising.
const maxListed = 20

type reporter struct {
	quiet bool
}

func newReporter(quiet bool) *reporter {
	return &reporter{quiet: quiet}
}

func (r *reporter) heading(message string) {
	fmt.Println()
	fmt.Println(message)
}

func (r *reporter) headingf(format string, arguments ...any) {
	r.heading(fmt.Sprintf(format, arguments...))
}

func (r *reporter) detail(message string) {
	if r.quiet {
		return
	}

	fmt.Println(" ", message)
}

func (r *reporter) detailf(format string, arguments ...any) {
	r.detail(fmt.Sprintf(format, arguments...))
}

func (r *reporter) warn(message string) {
	fmt.Fprintln(os.Stderr, "  warning:", message)
}

func (r *reporter) warnf(format string, arguments ...any) {
	r.warn(fmt.Sprintf(format, arguments...))
}

// describeProfile says which profile this client claimed and whether the server honoured it.
func (r *reporter) describeProfile(requested, applied string) {
	switch {
	case requested == "":
		r.detail("profile: none, syncing as a standard client")
	case strings.EqualFold(requested, applied):
		r.detailf("profile: %s", requested)
	default:
		r.warnf("this client asked to sync as profile %q but the server did not apply it — "+
			"either it is not defined in the server config, or the server predates profiles", requested)
	}
}

func (r *reporter) describePlan(plan syncplan.Plan, deleteRemoved bool) {
	for _, wipe := range plan.FullWipes() {
		if wipe.WipeRefused {
			r.warnf("refusing to delete %d file(s) under %q: the server lists no files at all there, "+
				"which usually means the path is missing or misconfigured on the server. "+
				"Ask your admin to check it, or pass --allow-full-path-wipes if the deletion is intended",
				wipe.FullWipe, wipe.SyncPath.Path)
			continue
		}

		r.warnf("deleting all %d file(s) under %q because the server lists none and full path wipes are allowed",
			wipe.FullWipe, wipe.SyncPath.Path)
	}

	if skipped := plan.Skipped(); len(skipped) > 0 {
		r.headingf("%d file(s) left for the in-game client, which can replace them:", len(skipped))
		r.list(skipped)
	}

	for _, path := range plan.Paths {
		if !path.Uninstalling {
			continue
		}

		reason := "switched off here"
		if path.SyncPath.Retired {
			reason = "removed from the server"
		}

		r.detailf("uninstalling %q (%s): %d file(s) to remove", path.SyncPath.Path, reason, len(path.Removed))

		// Named, not counted. "I removed the mod and there are still files there" is the obvious
		// next question, and the answer is that NarcoNet did not put them there.
		if len(path.Kept) > 0 {
			r.detailf("%d file(s) under it are not ours and stay:", len(path.Kept))
			r.list(path.Kept)
		}
	}

	downloads := plan.DownloadPaths()
	deletions := plan.Deletions(deleteRemoved)
	directories := plan.Directories()

	if len(downloads)+len(deletions)+len(directories) == 0 {
		return
	}

	r.headingf("%d change(s) to make:", len(downloads)+len(deletions)+len(directories))

	if len(downloads) > 0 {
		r.detailf("%d file(s) to download", len(downloads))
		r.list(downloads)
	}

	if len(directories) > 0 {
		r.detailf("%d directory/directories to create", len(directories))
		r.list(directories)
	}

	if len(deletions) > 0 {
		r.detailf("%d file(s) to delete", len(deletions))
		r.list(deletions)
	}
}

func (r *reporter) list(paths []string) {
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

func (r *reporter) progress(update apply.Progress) {
	if r.quiet {
		return
	}

	fmt.Printf("  [%d/%d] %s %s\n", update.Done, update.Total, update.Action, update.Path)
}

func (r *reporter) describeResult(result apply.Result) {
	for _, problem := range result.Problems {
		r.warn(problem)
	}

	for _, kept := range result.Kept {
		r.detailf("left %s alone: it is excluded, or something has written to it since", kept)
	}

	r.headingf("Done: %d downloaded, %d created, %d deleted.",
		result.Downloaded, result.DirsMade, result.Deleted)

	if len(result.Problems) > 0 {
		r.headingf("%d problem(s) above were not resolved; the in-game client will report what is left.",
			len(result.Problems))
	}
}
