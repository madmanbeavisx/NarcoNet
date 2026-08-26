package main

import (
	"context"
	"testing"
	"time"

	"gitlab.com/flir063-spt/narconet/narconetgo/internal/api"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/runner"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/syncplan"
)

func planPath(name string, enforced bool, added, removed []string) syncplan.PathPlan {
	return syncplan.PathPlan{
		SyncPath: api.SyncPath{Path: name, Name: name, Enabled: true, Enforced: enforced},
		Added:    added,
		Removed:  removed,
	}
}

func TestThePlanIsSplitTheWayTheInGameClientSplitsIt(t *testing.T) {
	// Which half a change falls in is what SKIP UPDATE acts on, so the window has to be told.
	plan := syncplan.Plan{Paths: []syncplan.PathPlan{
		planPath("BepInEx/plugins", false, []string{"Optional.dll"}, nil),
		planPath("BepInEx/config", true, []string{"Pinned.json"}, nil),
	}}

	optional, required := partition(plan, true)

	if len(optional) != 1 || optional[0].Path != "Optional.dll" {
		t.Errorf("optional = %v", optional)
	}

	if len(required) != 1 || required[0].Path != "Pinned.json" {
		t.Errorf("required = %v", required)
	}
}

func TestRemovalsAreOnlyListedWhereTheyWouldHappen(t *testing.T) {
	// With removals off, an unpinned path deletes nothing, so listing it as a pending change would
	// promise something the run will not do.
	plan := syncplan.Plan{Paths: []syncplan.PathPlan{
		planPath("BepInEx/plugins", false, nil, []string{"Gone.dll"}),
	}}

	if optional, _ := partition(plan, false); len(optional) != 0 {
		t.Errorf("optional = %v, want nothing", optional)
	}

	if optional, _ := partition(plan, true); len(optional) != 1 {
		t.Errorf("optional = %v, want the removal", optional)
	}
}

func TestAPinnedPathDeletesEvenWithRemovalsOff(t *testing.T) {
	// "Enforced deletions will still be applied", as the in-game checkbox promises.
	plan := syncplan.Plan{Paths: []syncplan.PathPlan{
		planPath("BepInEx/config", true, nil, []string{"Gone.json"}),
	}}

	if _, required := partition(plan, false); len(required) != 1 {
		t.Errorf("required = %v, want the enforced removal", required)
	}
}

func TestTheRunTakesTheAnswerTheWindowGives(t *testing.T) {
	service := &NarcoNetService{answers: make(chan runner.Decision, 1)}

	go service.ConfirmSync(true, true, true)

	decision, err := guiConfirmer{service: service}.Confirm(t.Context(), syncplan.Plan{}, true)
	if err != nil {
		t.Fatalf("confirming: %v", err)
	}

	if !decision.Proceed || !decision.EnforcedOnly || !decision.KeepDeleted {
		t.Errorf("got %+v, want the window's answer carried through", decision)
	}
}

func TestAnUnansweredQuestionGivesUpWithItsRun(t *testing.T) {
	// A window closed on the question. Blocking forever would hold the one-at-a-time claim for the
	// life of the process.
	service := &NarcoNetService{answers: make(chan runner.Decision, 1)}

	ctx, cancel := context.WithCancel(t.Context())
	done := make(chan error, 1)

	go func() {
		_, err := guiConfirmer{service: service}.Confirm(ctx, syncplan.Plan{}, true)
		done <- err
	}()

	cancel()

	select {
	case err := <-done:
		if err == nil {
			t.Error("want the cancellation reported")
		}
	case <-time.After(time.Second):
		t.Fatal("the confirmer ignored its context")
	}
}

func TestAnAnswerToAGivenUpRunIsNotTakenByTheNext(t *testing.T) {
	service := &NarcoNetService{answers: make(chan runner.Decision, 1)}

	// A run asked, was abandoned, and the answer arrived anyway.
	service.ConfirmSync(true, true, true)

	ctx, err := service.claimRun()
	if err != nil {
		t.Fatalf("claiming: %v", err)
	}

	defer service.releaseRun()

	// The stale answer must not be waiting for this run to pick up.
	answered := make(chan struct{})

	go func() {
		_, _ = guiConfirmer{service: service}.Confirm(ctx, syncplan.Plan{}, true)
		close(answered)
	}()

	select {
	case <-answered:
		t.Error("a new run took an answer meant for an abandoned one")
	case <-time.After(100 * time.Millisecond):
	}
}

func TestOnlyOneRunAtATime(t *testing.T) {
	service := &NarcoNetService{answers: make(chan runner.Decision, 1)}

	if _, err := service.claimRun(); err != nil {
		t.Fatalf("first claim: %v", err)
	}

	if _, err := service.claimRun(); err == nil {
		t.Error("two syncs over one install would race over every file they both wanted")
	}

	service.releaseRun()

	if _, err := service.claimRun(); err != nil {
		t.Errorf("the claim should be free again: %v", err)
	}

	service.releaseRun()
}

func TestEachChangeSaysWhatWillHappenToIt(t *testing.T) {
	// A list of bare paths reads as one undifferentiated pile. What a reader wants first is whether
	// a line is arriving, changing or going away.
	path := planPath("BepInEx/plugins", false, []string{"New.dll"}, []string{"Gone.dll"})
	path.Updated = []string{"Changed.dll"}
	path.CreatedDirectories = []string{"BepInEx/plugins/EmptyFolder"}

	optional, _ := partition(syncplan.Plan{Paths: []syncplan.PathPlan{path}}, true)

	kinds := map[string]string{}
	for _, change := range optional {
		kinds[change.Path] = change.Kind
	}

	for path, want := range map[string]string{
		"New.dll":                     "add",
		"Changed.dll":                 "update",
		"Gone.dll":                    "delete",
		"BepInEx/plugins/EmptyFolder": "add",
	} {
		if kinds[path] != want {
			t.Errorf("%s = %q, want %q", path, kinds[path], want)
		}
	}
}
