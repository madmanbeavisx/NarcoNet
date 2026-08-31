package main

import (
	"os"
	"path/filepath"
	"testing"

	"github.com/wailsapp/wails/v3/pkg/application"
)

// A laptop screen with a panel down the top, and a second one to its right.
var (
	laptop   = application.Rect{X: 0, Y: 40, Width: 1920, Height: 1040}
	external = application.Rect{X: 1920, Y: 0, Width: 2560, Height: 1440}
)

func TestGeometryOnAScreenIsLeftAlone(t *testing.T) {
	state := windowState{X: 300, Y: 200, Width: 1000, Height: 720}

	if fitted := fitToScreens(state, []application.Rect{laptop, external}); fitted != state {
		t.Errorf("moved a window that was already on screen: %+v became %+v", state, fitted)
	}
}

func TestAWindowSpanningTwoScreensIsLeftAlone(t *testing.T) {
	state := windowState{X: 1500, Y: 300, Width: 1000, Height: 720}

	if fitted := fitToScreens(state, []application.Rect{laptop, external}); fitted != state {
		t.Errorf("split a window across the two screens it was on: %+v became %+v", state, fitted)
	}
}

func TestAWindowOnAScreenThatHasGoneComesBack(t *testing.T) {
	// Where it sat on the external screen, which has since been unplugged.
	state := windowState{X: 2400, Y: 500, Width: 1000, Height: 720}

	fitted := fitToScreens(state, []application.Rect{laptop})

	if fitted.Width != 1000 || fitted.Height != 720 {
		t.Errorf("resized a window that still fits: %+v", fitted)
	}

	if fitted.X+fitted.Width > laptop.X+laptop.Width || fitted.X < laptop.X {
		t.Errorf("left the window off the side of the screen: %+v", fitted)
	}

	if fitted.Y+fitted.Height > laptop.Y+laptop.Height || fitted.Y < laptop.Y {
		t.Errorf("left the window off the top or bottom of the screen: %+v", fitted)
	}
}

func TestAWindowLargerThanTheScreenIsShrunkToIt(t *testing.T) {
	// Sized on the external screen, opened on the laptop after the resolution dropped.
	state := windowState{X: 2000, Y: 100, Width: 2400, Height: 1300}

	small := application.Rect{X: 0, Y: 0, Width: 1280, Height: 800}
	fitted := fitToScreens(state, []application.Rect{small})

	if fitted.Width != small.Width || fitted.Height != small.Height {
		t.Errorf("expected the window cut down to %dx%d, got %dx%d",
			small.Width, small.Height, fitted.Width, fitted.Height)
	}

	if fitted.X != 0 || fitted.Y != 0 {
		t.Errorf("expected the window at the screen's origin, got %d,%d", fitted.X, fitted.Y)
	}
}

func TestAWindowHangingOffTheBottomIsPulledOn(t *testing.T) {
	state := windowState{X: 100, Y: 900, Width: 1000, Height: 720}

	fitted := fitToScreens(state, []application.Rect{laptop})

	if fitted.X != 100 {
		t.Errorf("moved the window sideways for no reason: %+v", fitted)
	}

	if fitted.Y+fitted.Height != laptop.Y+laptop.Height {
		t.Errorf("expected the window against the bottom of the screen, got %+v", fitted)
	}
}

func TestGeometryIsKeptWhenThereAreNoScreensToCheckAgainst(t *testing.T) {
	state := windowState{X: 2400, Y: 500, Width: 1000, Height: 720}

	if fitted := fitToScreens(state, nil); fitted != state {
		t.Errorf("changed the geometry with nothing to compare it to: %+v", fitted)
	}
}

func TestTheWorkAreasPutThePrimaryScreenFirst(t *testing.T) {
	screens := []*application.Screen{
		{WorkArea: external},
		{WorkArea: laptop, IsPrimary: true},
		{WorkArea: application.Rect{}},
	}

	areas := workAreas(screens)

	if len(areas) != 2 {
		t.Fatalf("expected the two screens with a work area, got %d", len(areas))
	}

	if areas[0] != laptop {
		t.Errorf("expected the primary screen first, got %+v", areas[0])
	}
}

func TestGeometrySurvivesAWriteAndARead(t *testing.T) {
	path := filepath.Join(t.TempDir(), "sub", "window.json")
	state := windowState{X: 40, Y: 60, Width: 1200, Height: 800, Maximised: true}

	if err := saveWindowState(path, state); err != nil {
		t.Fatalf("saving: %v", err)
	}

	read, restored := loadWindowState(path)

	if !restored {
		t.Fatal("what was just written did not read back as a placed window")
	}

	if read != state {
		t.Errorf("expected %+v, got %+v", state, read)
	}
}

func TestAMissingOrUnreadableFileGivesTheDefaultWindow(t *testing.T) {
	directory := t.TempDir()

	missing := filepath.Join(directory, "window.json")

	if state, restored := loadWindowState(missing); restored || state != defaultWindowState() {
		t.Errorf("expected the default window with nothing saved, got %+v", state)
	}

	damaged := filepath.Join(directory, "damaged.json")
	if err := os.WriteFile(damaged, []byte("{\"x\": "), 0o644); err != nil {
		t.Fatal(err)
	}

	if state, restored := loadWindowState(damaged); restored || state != defaultWindowState() {
		t.Errorf("expected the default window from a half-written file, got %+v", state)
	}
}

func TestASavedWindowIsNeverSmallerThanTheMinimum(t *testing.T) {
	path := filepath.Join(t.TempDir(), "window.json")

	if err := saveWindowState(path, windowState{X: 10, Y: 10, Width: 200, Height: 100}); err != nil {
		t.Fatalf("saving: %v", err)
	}

	state, _ := loadWindowState(path)

	if state.Width != minWidth || state.Height != minHeight {
		t.Errorf("expected the window opened at %dx%d, got %dx%d", minWidth, minHeight, state.Width, state.Height)
	}
}

// A window moved and then closed within the save delay is the ordinary case, not a corner: the
// delay is a second and closing a window takes less. Nothing may be waiting on a timer by then, and
// nothing may be asked of a window that is going away — so what closing writes is what the last
// move already recorded.
func TestClosingWritesWhatIsStillWaitingOnTheDelay(t *testing.T) {
	path := filepath.Join(t.TempDir(), "window.json")
	moved := windowState{X: 457, Y: 470, Width: 1082, Height: 851}

	memory := newWindowMemory(path, defaultWindowState(), false)

	// What a move and a resize leave behind: recorded, with only the writing outstanding.
	memory.state = moved
	memory.scheduleSave()

	// Closing, in the order the hook does it.
	memory.closing.Store(true)
	memory.save()

	read, restored := loadWindowState(path)

	if !restored {
		t.Fatal("closing wrote nothing, so the move was lost")
	}

	if read != moved {
		t.Errorf("expected %+v, got %+v", moved, read)
	}
}
