package runner

import (
	"testing"

	"gitlab.com/flir063-spt/narconet/narconetgo/internal/api"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/syncplan"
)

func path(name string, enforced bool, added ...string) syncplan.PathPlan {
	return syncplan.PathPlan{
		SyncPath: api.SyncPath{Path: name, Name: name, Enabled: true, Enforced: enforced},
		Added:    added,
	}
}

func TestSkippingAnUpdateStillAppliesWhatTheServerPins(t *testing.T) {
	// What the in-game client's SKIP UPDATE does. Declining the optional half must not decline the
	// enforced half — an admin who pinned a path is relying on it landing.
	plan := syncplan.Plan{Paths: []syncplan.PathPlan{
		path("BepInEx/plugins", false, "BepInEx/plugins/Optional.dll"),
		path("BepInEx/config", true, "BepInEx/config/Pinned.json"),
	}}

	kept := enforcedOnly(plan)

	if len(kept.Paths) != 1 {
		t.Fatalf("kept %d paths, want 1", len(kept.Paths))
	}

	if kept.Paths[0].SyncPath.Path != "BepInEx/config" {
		t.Errorf("kept %q, want the enforced path", kept.Paths[0].SyncPath.Path)
	}
}

func TestSkippingWhenEverythingIsPinnedChangesNothing(t *testing.T) {
	// The in-game client hides SKIP UPDATE here, but nothing may depend on the UI for correctness.
	plan := syncplan.Plan{Paths: []syncplan.PathPlan{
		path("BepInEx/config", true, "BepInEx/config/Pinned.json"),
	}}

	if got := len(enforcedOnly(plan).Paths); got != 1 {
		t.Errorf("kept %d paths, want the plan unchanged", got)
	}
}

func TestSkippingAWhollyOptionalUpdateLeavesNothingToDo(t *testing.T) {
	plan := syncplan.Plan{Paths: []syncplan.PathPlan{
		path("BepInEx/plugins", false, "BepInEx/plugins/Optional.dll"),
	}}

	kept := enforcedOnly(plan)

	if !kept.Empty(true) {
		t.Errorf("want an empty plan, got %d paths", len(kept.Paths))
	}
}

func TestKeepingDeletedFilesStillDeletesOnPinnedPaths(t *testing.T) {
	// The promise the in-game checkbox makes: "Enforced deletions will still be applied."
	optional := path("BepInEx/plugins", false)
	optional.Removed = []string{"BepInEx/plugins/Gone.dll"}

	pinned := path("BepInEx/config", true)
	pinned.Removed = []string{"BepInEx/config/Gone.json"}

	plan := syncplan.Plan{Paths: []syncplan.PathPlan{optional, pinned}}

	deletions := plan.Deletions(false)

	if len(deletions) != 1 || deletions[0] != "BepInEx/config/Gone.json" {
		t.Errorf("deletions = %v, want only the enforced one", deletions)
	}
}

func TestAConsoleRunAnswersYesWithoutAsking(t *testing.T) {
	decision, err := Always{}.Confirm(t.Context(), syncplan.Plan{}, true)
	if err != nil {
		t.Fatalf("confirming: %v", err)
	}

	if !decision.Proceed || decision.EnforcedOnly || decision.KeepDeleted {
		t.Errorf("got %+v, want a plain yes so console behaviour is unchanged", decision)
	}
}

func TestAGatedClientProposesNoDeletions(t *testing.T) {
	// A server that finds this client too old serves NarcoNet's own files and nothing else. Every
	// other mod is then missing from the listing, and calling that a removal deletes it — silently,
	// on the console client, which never asks.
	plugins := path("BepInEx/plugins", false, "NarcoNet.dll")
	plugins.Removed = []string{"BepInEx/plugins/SAIN/SAIN.dll"}

	pinned := path("SPT_Runtime/user/mods", true)
	pinned.Removed = []string{"SPT_Runtime/user/mods/fika-server/database"}

	kept := withoutRemovals(syncplan.Plan{Paths: []syncplan.PathPlan{plugins, pinned}})

	if got := kept.Deletions(true); len(got) != 0 {
		t.Errorf("deletions = %v, want none", got)
	}

	// Even the pinned path, since the listing is incomplete rather than authoritative.
	if got := kept.Deletions(false); len(got) != 0 {
		t.Errorf("enforced deletions = %v, want none", got)
	}

	// What it is served still lands, which is the whole point: it can update itself.
	if got := len(kept.Downloads()); got != 1 {
		t.Errorf("downloads = %d, want the one file it was offered", got)
	}
}

func TestOnlyAnOldClientIsGated(t *testing.T) {
	for _, version := range []string{"2.2.0", "2.2.2", "3.0.0"} {
		if tooOldForServer(version) {
			t.Errorf("%s should not be gated", version)
		}
	}

	for _, version := range []string{"0.0.0-dev", "2.1.9", "1.0.0"} {
		if !tooOldForServer(version) {
			t.Errorf("%s should be gated", version)
		}
	}
}

// factRecorder collects what a run states rather than printing it.
type factRecorder struct {
	Reporter
	facts [][2]string
}

func (r *factRecorder) Fact(label, value string) {
	r.facts = append(r.facts, [2]string{label, value})
}

func TestAFactIsStatedRatherThanNarrated(t *testing.T) {
	// The window puts these in a panel of their own. They reach it as a label and a value, so it does
	// not have to pick them back out of prose it was handed.
	recorder := &factRecorder{}
	recorder.Fact("install", `C:\spt410`)
	recorder.Fact("server", "Figaro (figaro.home.arpa:6969)")

	if len(recorder.facts) != 2 {
		t.Fatalf("recorded %d facts", len(recorder.facts))
	}

	if recorder.facts[0] != [2]string{"install", `C:\spt410`} {
		t.Errorf("got %v", recorder.facts[0])
	}
}
