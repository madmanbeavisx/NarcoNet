package runner

import (
	"context"

	"gitlab.com/flir063-spt/narconet/narconetgo/internal/apply"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/gameroot"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/syncplan"
)

// Reporter is where a sync run says what it is doing.
//
// The plan, the progress and the result arrive as the things themselves rather than as sentences
// about them, so a window can draw a table where a terminal prints lines. Only the free-text methods
// are already prose, and those are the ones with nothing to draw.
//
// Every method may be called from the goroutine doing the work, so an implementation that touches a
// UI is responsible for getting itself onto the right thread.
type Reporter interface {
	Heading(message string)
	Headingf(format string, arguments ...any)

	Detail(message string)
	Detailf(format string, arguments ...any)

	// Fact is a standing truth about the run rather than something that happened: which install,
	// which server, which settings file. A terminal prints these among the other lines because that
	// is all a terminal can do; a window can put them somewhere that does not scroll away under the
	// commentary.
	Fact(label, value string)

	Warn(message string)
	Warnf(format string, arguments ...any)

	// Profile says which profile was asked for and which the server applied. They differ when the
	// server does not know the name, which is worth seeing rather than silently syncing as base.
	Profile(requested, applied string)

	// Plan is what the run intends to do, before it does any of it.
	Plan(plan syncplan.Plan, deleteRemoved bool)

	// List shows a set of paths, capped by the implementation at whatever it can usefully show.
	List(paths []string)

	Progress(update apply.Progress)
	Result(result apply.Result)
}

// Confirmer approves a plan before any of it is carried out.
//
// Its own interface for the same reason Chooser is not part of Reporter: telling, asking which, and
// asking whether are three different things, and a front end may be able to do one and not another.
// A scripted run tells and cannot ask; a window can do all three.
//
// Called once the plan is known and before anything is touched, so the whole install is walked and
// hashed once. Asking by running twice — a dry run, then the real thing — would hash it twice.
type Confirmer interface {
	Confirm(ctx context.Context, plan syncplan.Plan, deleteRemoved bool) (Decision, error)
}

// Decision is what to do with a plan that has been put to someone.
//
// Shaped after the question the in-game client already asks (NarcoNet.UI/UpdateWindow.cs), so a
// player meets one set of choices rather than two dialects of the same one: CONTINUE, SKIP UPDATE —
// which applies what the server pins rather than nothing at all — and a "keep deleted files" box
// that spares the removals the server has not pinned.
type Decision struct {
	// Proceed is false for a run that should stop having asked.
	Proceed bool

	// EnforcedOnly keeps just the paths the server marks Enforced. What the in-game client calls
	// SKIP UPDATE: the optional changes are declined, the pinned ones still happen.
	EnforcedOnly bool

	// KeepDeleted leaves removals alone. Enforced paths delete regardless, which is what the
	// in-game checkbox promises with "Enforced deletions will still be applied."
	KeepDeleted bool
}

// Always answers yes without asking, for a front end that has no way to ask and for the console
// client, whose answer has always been yes.
type Always struct{}

// Confirm accepts the plan as it stands.
func (Always) Confirm(context.Context, syncplan.Plan, bool) (Decision, error) {
	return Decision{Proceed: true}, nil
}

// Chooser answers the questions a run cannot answer for itself.
//
// Separate from Reporter because asking is not telling: a headless run has plenty to report and
// nothing it can be asked, and returning the error unanswered is how it says so.
type Chooser interface {
	// ChooseServer picks between the servers a launcher knows about. Returning the error it was
	// given means "not something I can ask", which is what a headless or scripted run does.
	ChooseServer(ctx context.Context, ambiguous *gameroot.AmbiguousServerError) (gameroot.Server, error)
}
