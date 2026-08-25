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

// Chooser answers the questions a run cannot answer for itself.
//
// Separate from Reporter because asking is not telling: a headless run has plenty to report and
// nothing it can be asked, and returning the error unanswered is how it says so.
type Chooser interface {
	// ChooseServer picks between the servers a launcher knows about. Returning the error it was
	// given means "not something I can ask", which is what a headless or scripted run does.
	ChooseServer(ctx context.Context, ambiguous *gameroot.AmbiguousServerError) (gameroot.Server, error)
}
