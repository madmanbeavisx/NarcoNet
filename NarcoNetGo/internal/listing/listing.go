// Package listing holds the rules for files a player is given once and for files of their group.
//
// Port of NarcoNet/ListingRules.cs, which works on the same record in the same install. The rules
// change the two listings before they are compared, so the comparison itself knows nothing of them:
// a file that is to be left alone is made to look the same on both sides.
package listing

import (
	"slices"
	"strings"

	"gitlab.com/flir063-spt/narconet/narconetgo/internal/api"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/fileset"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/installed"
)

// GroupPath stands in for a sync path when group files are taken out.
const GroupPath = "NarcoNet: group files"

// Run is what the rules have to know about one sync.
type Run struct {
	// Server is the server's ID.
	Server string

	// PlayerKnown is whether the server could tell who is asking.
	PlayerKnown bool

	// Exists reports whether a file is there, listed or not.
	Exists func(path string) bool
}

// Exclusions is what to sync with. A server that does not know who is asking sends only what applies
// to everyone, so the ones it sent when it did still hold: they may be those of the player's group,
// and what they protect would be replaced or removed.
func Exclusions(served []string, record *installed.Delivered, run Run) []string {
	if run.PlayerKnown {
		record.SetExclusions(run.Server, served)
		return served
	}

	all := append([]string{}, served...)
	for _, earlier := range record.Exclusions(run.Server) {
		if !slices.Contains(all, earlier) {
			all = append(all, earlier)
		}
	}

	return all
}

// Apply changes both listings, and returns the files of a group this player is no longer in, which
// are to be removed.
//
// remote is the server's answer for the asked sync paths, before the player's own exclusions are
// taken out of it: a file the player excluded is still one the server offers. switchedOff are the
// sync paths it was not asked about, whose uninstall deals with the files under them. readable is
// false when there was a record and it was damaged.
func Apply(
	local, remote *fileset.ByPath, record *installed.Delivered, run Run, readable bool, asked, switchedOff []string,
) []string {
	all := append(append([]string{}, asked...), switchedOff...)
	listed := fileset.New()

	// Signed in here before and not now. A file may be first-time only for their group.
	notNow := !run.PlayerKnown && record.Exclusions(run.Server) != nil

	for _, syncPath := range asked {
		files := remote.GetOrEmpty(syncPath)

		for _, entry := range files.Entries() {
			listed.Add(entry.Path, entry.File)

			if round(entry.File) == 0 && (!notNow || record.RoundOf(run.Server, entry.Path) == 0) {
				continue
			}

			held, holds := find(local, all, entry.Path)
			if isDue(entry, held, holds, record, run, readable) {
				continue
			}

			// An empty hash is the contract's "nothing to compare", which both leaves the file alone
			// and keeps it from counting as one the server dropped.
			left := entry.File
			left.Hash = held.Hash
			files.Add(entry.Path, left)
		}
	}

	overlook := func(path string) {
		for _, syncPath := range all {
			local.GetOrEmpty(syncPath).Remove(path)
		}
	}

	// Of any server: one that does not have the file would delete the player's copy, and the one that
	// gave it would not give it again.
	for _, path := range record.OnceFiles() {
		if !listed.Has(path) {
			overlook(path)
		}
	}

	var lost []string

	for _, path := range record.GroupFiles(run.Server) {
		if listed.Has(path) || isUnder(switchedOff, path) && !isUnder(asked, path) {
			continue
		}

		overlook(path)

		if run.PlayerKnown && record.RoundOf(run.Server, path) == 0 && run.Exists(path) {
			lost = append(lost, path)
		}
	}

	return lost
}

// isDue reports whether a first-time file is to be fetched, noting what is already settled.
func isDue(
	offered fileset.Entry, held api.ModFile, holds bool, record *installed.Delivered, run Run, readable bool,
) bool {
	if offered.File.Hash == "" {
		return false
	}

	// Without the record there is no telling a new file from one the player deleted, so all of them
	// count as given. A higher round still reaches everyone.
	if !readable {
		record.SetRound(run.Server, offered.Path, round(offered.File))
		return false
	}

	given := record.RoundOf(run.Server, offered.Path)
	if holds || run.Exists(offered.Path) {
		given = max(given, 1)
	}

	// Already what this round would bring.
	if holds && held.Hash == offered.File.Hash {
		given = max(given, round(offered.File))
	}

	if given > 0 {
		record.SetRound(run.Server, offered.Path, given)
	}

	return round(offered.File) > given
}

// Note records what a finished sync has given the player. remote is the server's listing after
// Apply, and fetched the files that were downloaded: one the player declined is not among them, and
// is offered again.
func Note(remote *fileset.ByPath, fetched []string, record *installed.Delivered, run Run) {
	got := fileset.New()
	for _, path := range fetched {
		got.Add(path, api.ModFile{})
	}

	listed := fileset.New()

	var group []string

	for _, entry := range remote.All() {
		listed.Add(entry.Path, entry.File)

		if round(entry.File) > 0 && got.Has(entry.Path) {
			record.SetRound(run.Server, entry.Path, round(entry.File))
		}

		if entry.File.Group != nil && *entry.File.Group && (got.Has(entry.Path) || run.Exists(entry.Path)) {
			group = append(group, entry.Path)
		}
	}

	// Kept while it is on disk: a removal can fail, and is then tried again. For an unknown player
	// nothing is dropped at all.
	for _, path := range record.GroupFiles(run.Server) {
		if !run.PlayerKnown || !listed.Has(path) && run.Exists(path) {
			group = append(group, path)
		}
	}

	record.SetGroupFiles(run.Server, group)
}

func round(file api.ModFile) int {
	if file.Once == nil {
		return 0
	}

	return *file.Once
}

func find(files *fileset.ByPath, syncPaths []string, path string) (api.ModFile, bool) {
	for _, syncPath := range syncPaths {
		if entry, ok := files.GetOrEmpty(syncPath).Get(path); ok {
			return entry.File, true
		}
	}

	return api.ModFile{}, false
}

func isUnder(syncPaths []string, path string) bool {
	for _, syncPath := range syncPaths {
		root := strings.TrimRight(fileset.Key(syncPath), "/")
		if key := fileset.Key(path); key == root || strings.HasPrefix(key, root+"/") {
			return true
		}
	}

	return false
}
