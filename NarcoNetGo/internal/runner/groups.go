package runner

import (
	"os"

	"gitlab.com/flir063-spt/narconet/narconetgo/internal/api"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/apply"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/client"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/fileset"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/gameroot"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/installed"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/listing"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/syncplan"
)

// groupRules applies the rules for first-time and group files, and keeps their record. Nil does
// nothing, for a server that has neither.
type groupRules struct {
	path    string
	record  *installed.Delivered
	intact  bool
	run     listing.Run
	applier *apply.Applier
	out     Reporter
}

func newGroupRules(install gameroot.Install, server *client.Client, applier *apply.Applier, out Reporter) *groupRules {
	if server.ServerID() == "" {
		return nil
	}

	path := install.Path(gameroot.DeliveredRecord)

	record, err := installed.LoadDelivered(path)
	if err != nil {
		out.Warnf("%v — files you were given once are left as they are", err)
	}

	return &groupRules{
		path:    path,
		record:  record,
		intact:  err == nil,
		applier: applier,
		out:     out,
		run: listing.Run{
			Server:      server.ServerID(),
			PlayerKnown: server.PlayerKnown(),

			// An excluded file counts as absent: its removal would be refused, and asked for again on
			// every run.
			Exists: func(relative string) bool {
				target, err := install.SafePath(relative)
				if err != nil || applier.Excluded.Matches(relative) {
					return false
				}

				info, err := os.Stat(target)

				return err == nil && !info.IsDir()
			},
		},
	}
}

func (g *groupRules) exclusions(served []string) []string {
	if g == nil {
		return served
	}

	return listing.Exclusions(served, g.record, g.run)
}

func (g *groupRules) apply(local, remote *fileset.ByPath, syncPaths, enabled []api.SyncPath) []string {
	if g == nil {
		return nil
	}

	active := pathSet(enabled)

	var switchedOff []string

	for _, syncPath := range syncPaths {
		if _, ok := active[syncPath.Path]; !ok {
			switchedOff = append(switchedOff, syncPath.Path)
		}
	}

	return listing.Apply(local, remote, g.record, g.run, g.intact, pathStrings(enabled), switchedOff)
}

func (g *groupRules) note(remote *fileset.ByPath, fetched []string) {
	if g == nil {
		return
	}

	listing.Note(remote, fetched, g.record, g.run)

	if err := installed.SaveDelivered(g.path, g.record, g.applier); err != nil {
		g.out.Warnf("could not record what the server gave you (%v). It may offer files again that you already had.", err)
	}
}

// withoutGroup is the work of taking out what came through a group. Enforced, so it does not depend on
// whether this install lets NarcoNet delete files.
func withoutGroup(files []string, protected map[string]struct{}) syncplan.PathPlan {
	plan := syncplan.PathPlan{
		SyncPath:     api.SyncPath{Path: listing.GroupPath, Name: "Mods you no longer have access to", Enforced: true},
		Uninstalling: true,
	}

	for _, file := range files {
		if _, ok := protected[fileset.Key(file)]; ok {
			plan.Skipped = append(plan.Skipped, file)
			continue
		}

		plan.Removed = append(plan.Removed, file)
	}

	return plan
}

// fetchedFiles is what a run really downloaded.
func fetchedFiles(plan syncplan.Plan, result apply.Result) []string {
	failed := map[string]struct{}{}
	for _, failure := range result.Failed {
		failed[failure.Path] = struct{}{}
	}

	var fetched []string

	for _, path := range plan.DownloadPaths() {
		if _, ok := failed[path]; !ok {
			fetched = append(fetched, path)
		}
	}

	return fetched
}
