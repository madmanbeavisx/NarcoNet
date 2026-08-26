package main

import (
	"context"
	"errors"
	"fmt"

	"github.com/wailsapp/wails/v3/pkg/application"

	"gitlab.com/flir063-spt/narconet/narconetgo/internal/apply"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/gameroot"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/runner"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/syncplan"
)

// SyncEvent is what a run says as it goes, for the window to draw.
//
// One shape for every kind of thing a run can say rather than an event name each: the frontend keeps
// a single list of them in arrival order, which is what a log is, and a new kind costs a branch
// rather than a port.
const SyncEventName = "narconet:sync"

// SyncEvent is one thing a run had to say.
type SyncEvent struct {
	// Kind is note, plan, progress or result.
	Kind string `json:"kind"`

	// Level distinguishes the notes: heading, detail or warn.
	Level string `json:"level,omitempty"`
	Text  string `json:"text,omitempty"`

	// A fact: which install, which server, which settings file.
	Label string `json:"label,omitempty"`
	Value string `json:"value,omitempty"`

	// Progress.
	Action string `json:"action,omitempty"`
	Path   string `json:"path,omitempty"`
	Done   int    `json:"done,omitempty"`
	Total  int    `json:"total,omitempty"`

	// Plan, before any of it is carried out. Split the way the in-game client splits it, because
	// declining the optional half is a different answer from declining everything.
	Downloads int      `json:"downloads,omitempty"`
	Deletions int      `json:"deletions,omitempty"`
	Paths     []string `json:"paths,omitempty"`
	Optional  []Change `json:"optional,omitempty"`
	Required  []Change `json:"required,omitempty"`

	// HasRemovals decides whether the window offers "Keep deleted files" at all.
	HasRemovals bool `json:"hasRemovals,omitempty"`

	// Result.
	Deleted  int       `json:"deleted,omitempty"`
	DirsMade int       `json:"dirsMade,omitempty"`
	Kept     []string  `json:"kept,omitempty"`
	Problems []string  `json:"problems,omitempty"`
	Failed   []Failure `json:"failed,omitempty"`
}

// Change is one thing a run intends to do to one file.
//
// The kind travels with the path because a list of bare paths reads as one undifferentiated pile:
// what a reader wants to know first is whether a line is arriving, changing or going away.
type Change struct {
	Path string `json:"path"`

	// Kind is add, update or delete.
	Kind string `json:"kind"`
}

// Failure is one file a run could not do what it intended to.
type Failure struct {
	Path   string `json:"path"`
	Action string `json:"action"`
	Reason string `json:"reason"`
}

// SyncOutcome is what the call itself returns, once the run is over.
//
// Separate from the events: those are a running commentary that a window may miss the start of, and
// this is the answer to "did it work".
type SyncOutcome struct {
	// DryRun says whether anything was actually changed.
	DryRun bool `json:"dryRun"`

	Changed bool   `json:"changed"`
	Failure string `json:"failure,omitempty"`
}

// syncReporter turns what a run says into events the frontend can draw.
//
// Every method may be called from the goroutine doing the work. Wails queues an emit rather than
// touching the webview from the caller's thread, so there is nothing to hop onto here.
type syncReporter struct {
	app *application.App
}

func (r syncReporter) emit(event SyncEvent) {
	if r.app != nil {
		r.app.Event.Emit(SyncEventName, event)
	}
}

// emit is the same, for the parts of a run that are not the reporter.
func (s *NarcoNetService) emit(event SyncEvent) {
	if s.app != nil {
		s.app.Event.Emit(SyncEventName, event)
	}
}

func (r syncReporter) note(level, message string) {
	r.emit(SyncEvent{Kind: "note", Level: level, Text: message})
}

func (r syncReporter) Heading(message string) { r.note("heading", message) }

func (r syncReporter) Headingf(format string, arguments ...any) {
	r.note("heading", fmt.Sprintf(format, arguments...))
}

func (r syncReporter) Detail(message string) { r.note("detail", message) }

func (r syncReporter) Detailf(format string, arguments ...any) {
	r.note("detail", fmt.Sprintf(format, arguments...))
}

func (r syncReporter) Warn(message string) { r.note("warn", message) }

// Fact goes to the window's own panel rather than into the running commentary, where it would
// scroll away under the file list and be read as something that just happened.
func (r syncReporter) Fact(label, value string) {
	r.emit(SyncEvent{Kind: "fact", Label: label, Value: value})
}

func (r syncReporter) Warnf(format string, arguments ...any) {
	r.note("warn", fmt.Sprintf(format, arguments...))
}

// Profile is only worth saying when the server did not give what was asked for. Saying "synced as
// base" on every run of an install that has no profile is noise.
func (r syncReporter) Profile(requested, applied string) {
	if requested != "" && requested != applied {
		r.Warnf("asked for profile %q, the server applied %q", requested, applied)
	}
}

func (r syncReporter) Plan(plan syncplan.Plan, deleteRemoved bool) {
	optional, required := partition(plan, deleteRemoved)

	r.emit(SyncEvent{
		Kind:        "plan",
		Downloads:   len(plan.Downloads()),
		Deletions:   len(plan.Deletions(deleteRemoved)),
		Optional:    optional,
		Required:    required,
		HasRemovals: len(plan.Deletions(true)) > 0,
	})
}

// partition splits a plan the way the in-game client lists it: what the server pins, and what it
// merely offers. Which half a change is in decides whether SKIP UPDATE would still apply it.
func partition(plan syncplan.Plan, deleteRemoved bool) (optional, required []Change) {
	for _, path := range plan.Paths {
		changed := make([]Change, 0, len(path.Added)+len(path.Updated)+len(path.Removed))

		changed = append(changed, mark(path.Added, "add")...)

		// An empty directory the server lists and this install lacks. Arriving, like a file.
		changed = append(changed, mark(path.CreatedDirectories, "add")...)
		changed = append(changed, mark(path.Updated, "update")...)

		// Listed only where they would actually happen, so the list does not promise a deletion the
		// run will not carry out.
		if deleteRemoved || path.SyncPath.Enforced {
			changed = append(changed, mark(path.Removed, "delete")...)
		}

		if path.SyncPath.Enforced {
			required = append(required, changed...)
		} else {
			optional = append(optional, changed...)
		}
	}

	return optional, required
}

func mark(paths []string, kind string) []Change {
	changes := make([]Change, 0, len(paths))
	for _, path := range paths {
		changes = append(changes, Change{Path: path, Kind: kind})
	}

	return changes
}

func (r syncReporter) List(paths []string) {
	r.emit(SyncEvent{Kind: "note", Level: "detail", Paths: paths})
}

func (r syncReporter) Progress(update apply.Progress) {
	r.emit(SyncEvent{
		Kind:   "progress",
		Action: update.Action,
		Path:   update.Path,
		Done:   update.Done,
		Total:  update.Total,
	})
}

func (r syncReporter) Result(result apply.Result) {
	failed := make([]Failure, 0, len(result.Failed))
	for _, failure := range result.Failed {
		failed = append(failed, Failure{Path: failure.Path, Action: failure.Action, Reason: failure.Reason})
	}

	r.emit(SyncEvent{
		Kind:      "result",
		Downloads: result.Downloaded,
		Deleted:   result.Deleted,
		DirsMade:  result.DirsMade,
		Kept:      result.Kept,
		Problems:  result.Problems,
		Failed:    failed,
	})
}

// ConfirmSyncEvent is what the window is asked on, and ConfirmSync is how it answers.
const ConfirmSyncEvent = "narconet:sync-confirm"

// guiConfirmer puts the plan to the window and waits.
//
// The run is on its own goroutine with nothing else to do until this is answered, so blocking is
// what it should do — the alternative is tearing the run in half around a callback.
type guiConfirmer struct {
	service *NarcoNetService
}

func (c guiConfirmer) Confirm(
	ctx context.Context, _ syncplan.Plan, _ bool,
) (runner.Decision, error) {
	// The plan itself already went out as an event, so the window has what it needs to ask.
	c.service.emit(SyncEvent{Kind: "confirm"})

	select {
	case decision := <-c.service.answers:
		return decision, nil
	case <-ctx.Done():
		return runner.Decision{}, ctx.Err()
	}
}

// ConfirmSync is the window's answer to the question a run stopped to ask.
//
// Dropped rather than queued when nothing is waiting: an answer to a run that has already given up
// belongs to nothing, and holding it would let it be taken by the next run instead.
func (s *NarcoNetService) ConfirmSync(proceed, enforcedOnly, keepDeleted bool) {
	select {
	case s.answers <- runner.Decision{
		Proceed:      proceed,
		EnforcedOnly: enforcedOnly,
		KeepDeleted:  keepDeleted,
	}:
	default:
	}
}

// guiChooser cannot yet ask, so it says so the way a headless run does.
//
// The window is the one front end that could put the question on screen, but doing that needs a
// round trip through the frontend in the middle of a run. Until then this reports the same thing
// Server() already does for the same install.
type guiChooser struct{}

func (guiChooser) ChooseServer(
	_ context.Context, ambiguous *gameroot.AmbiguousServerError,
) (gameroot.Server, error) {
	return gameroot.Server{}, ambiguous
}

// Sync brings this install in step with its server, which is what the console client does and the
// only reason it exists as a separate window at all.
//
// The same runner.Run the console client calls, with the same options resolved the same way — the
// command line, the environment, then NarcoNet_Data/NarcoNetSync.ini — so an install already
// configured for one behaves identically under the other. Nothing about syncing is reimplemented
// here; only where it says what it is doing.
func (s *NarcoNetService) Sync(dryRun bool) (SyncOutcome, error) {
	ctx, err := s.claimRun()
	if err != nil {
		return SyncOutcome{}, err
	}

	defer s.releaseRun()

	// The options this window was started with, not a fresh parse: a shortcut carrying --profile or
	// --force means them for the sync, and re-reading without the command line would drop them.
	options := s.options

	options.DryRun = dryRun

	// Both belong to a console that has to be kept on screen and read.
	options.Quiet = false
	options.NoPause = true

	// Pinned to what the window is showing. Without this a run would resolve the server for itself
	// and could sync one while the list on screen describes another.
	server, err := s.selected()
	if err != nil {
		return SyncOutcome{}, err
	}

	options.Server = server

	reporter := syncReporter{app: s.app}

	if err := runner.Run(ctx, options, reporter, guiChooser{}, guiConfirmer{service: s}); err != nil {
		// Reported rather than returned as a failed call: the events leading up to it are on screen
		// and this is the last of them, not a reason the window could not ask.
		reporter.Warn(err.Error())

		return SyncOutcome{DryRun: dryRun, Failure: err.Error()}, nil
	}

	return SyncOutcome{DryRun: dryRun, Changed: !dryRun}, nil
}

// claimRun allows one run at a time. Two syncs over one install would race each other over every
// file they both wanted.
func (s *NarcoNetService) claimRun() (context.Context, error) {
	s.running.Lock()
	defer s.running.Unlock()

	if s.syncing {
		return nil, errors.New("a sync is already running")
	}

	// An answer left over from a run that gave up belongs to nothing. Taking it would have this run
	// act on a decision made about a different plan.
	select {
	case <-s.answers:
	default:
	}

	ctx, cancel := context.WithCancel(context.Background())
	s.cancel = cancel
	s.syncing = true

	return ctx, nil
}

func (s *NarcoNetService) releaseRun() {
	s.running.Lock()
	defer s.running.Unlock()

	if s.cancel != nil {
		s.cancel()
		s.cancel = nil
	}

	s.syncing = false
}

// CancelSync stops a run that is waiting to be answered or partway through downloading.
//
// A window can be closed on a question, and a run blocked on an answer that will never come would
// hold the one-at-a-time claim for the life of the process.
func (s *NarcoNetService) CancelSync() {
	s.running.Lock()
	defer s.running.Unlock()

	if s.cancel != nil {
		s.cancel()
	}
}
