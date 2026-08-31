package main

import (
	"encoding/json"
	"errors"
	"io/fs"
	"log"
	"os"
	"path/filepath"
	"sync"
	"sync/atomic"
	"time"

	"github.com/wailsapp/wails/v3/pkg/application"
	"github.com/wailsapp/wails/v3/pkg/events"
)

// The window's size on a machine that has never opened it, and the size below which the list has
// nothing left to drop and starts eating the mod names.
const (
	defaultWidth  = 1000
	defaultHeight = 720

	minWidth  = 640
	minHeight = 420
)

// windowStateFile is where the geometry lives between runs. Under the user's config directory
// rather than the install, because the window belongs to the person and opens without an install at
// all.
const windowStateFile = "NarcoNet/window.json"

// saveDelay is how long the window has to settle before its position is written, so a drag across
// the desktop is one write and not a hundred.
const saveDelay = time.Second

// maxDecoration is the largest frame a correction will account for.
const maxDecoration = 200

// windowState is where the window was when it last closed. The zoom is not here: zoom.js keeps that
// in the webview's own storage, on the side that changes it.
type windowState struct {
	// X, Y, Width and Height are the unmaximised geometry, in device-independent pixels. A maximised
	// window keeps them, so unmaximising lands back on the size the person chose.
	X      int `json:"x"`
	Y      int `json:"y"`
	Width  int `json:"width"`
	Height int `json:"height"`

	Maximised bool `json:"maximised"`
}

// defaultWindowState is a window nobody has placed yet.
func defaultWindowState() windowState {
	return windowState{Width: defaultWidth, Height: defaultHeight}
}

// windowStatePath is the file, empty when the system will not say where user configuration goes.
func windowStatePath() string {
	directory, err := os.UserConfigDir()
	if err != nil {
		log.Printf("narconet: no config directory, the window geometry will not be kept: %v", err)
		return ""
	}

	return filepath.Join(directory, filepath.FromSlash(windowStateFile))
}

// loadWindowState reads what the last run left. The second return says whether a position came with
// it: without one the window is centred, which is what a first run wants.
func loadWindowState(path string) (windowState, bool) {
	if path == "" {
		return defaultWindowState(), false
	}

	contents, err := os.ReadFile(path)
	if err != nil {
		if !errors.Is(err, fs.ErrNotExist) {
			log.Printf("narconet: reading %s: %v", path, err)
		}

		return defaultWindowState(), false
	}

	var state windowState
	if err := json.Unmarshal(contents, &state); err != nil {
		log.Printf("narconet: reading %s: %v", path, err)
		return defaultWindowState(), false
	}

	if state.Width <= 0 || state.Height <= 0 {
		return defaultWindowState(), false
	}

	state.Width = max(state.Width, minWidth)
	state.Height = max(state.Height, minHeight)

	return state, true
}

// saveWindowState writes the geometry through a temporary file, so a run cut short mid-write leaves
// the previous one intact.
func saveWindowState(path string, state windowState) error {
	if path == "" {
		return nil
	}

	directory := filepath.Dir(path)
	if err := os.MkdirAll(directory, 0o755); err != nil {
		return err
	}

	contents, err := json.MarshalIndent(state, "", "  ")
	if err != nil {
		return err
	}

	file, err := os.CreateTemp(directory, "window-*.json")
	if err != nil {
		return err
	}

	if _, err := file.Write(contents); err != nil {
		file.Close()
		os.Remove(file.Name())

		return err
	}

	if err := file.Close(); err != nil {
		os.Remove(file.Name())
		return err
	}

	if err := os.Chmod(file.Name(), 0o644); err != nil {
		os.Remove(file.Name())
		return err
	}

	if err := os.Rename(file.Name(), path); err != nil {
		os.Remove(file.Name())
		return err
	}

	return nil
}

// workAreas is where a window may sit on the screens attached now, primary first, with whatever the
// desktop reserves for panels already taken off.
func workAreas(screens []*application.Screen) []application.Rect {
	areas := make([]application.Rect, 0, len(screens))

	for _, screen := range screens {
		if screen != nil && screen.IsPrimary && !screen.WorkArea.IsEmpty() {
			areas = append(areas, screen.WorkArea)
		}
	}

	for _, screen := range screens {
		if screen != nil && !screen.IsPrimary && !screen.WorkArea.IsEmpty() {
			areas = append(areas, screen.WorkArea)
		}
	}

	return areas
}

// fitToScreens brings saved geometry back onto the screens there are now, which is the run after
// someone unplugged a monitor or dropped the resolution. Geometry that is still fully on screen is
// left exactly as it was.
func fitToScreens(state windowState, areas []application.Rect) windowState {
	if len(areas) == 0 {
		return state
	}

	window := application.Rect{X: state.X, Y: state.Y, Width: state.Width, Height: state.Height}

	target := areas[0]
	covered, largest := 0, 0

	for _, area := range areas {
		overlap := window.Intersect(area)
		visible := overlap.Width * overlap.Height

		covered += visible

		if visible > largest {
			target, largest = area, visible
		}
	}

	// Screens never overlap, so the parts add up: the whole window is somewhere on them.
	if covered == window.Width*window.Height {
		return state
	}

	// Whichever screen holds most of it, or the primary when it is off all of them.
	state.Width = min(state.Width, target.Width)
	state.Height = min(state.Height, target.Height)
	state.X = min(max(state.X, target.X), target.X+target.Width-state.Width)
	state.Y = min(max(state.Y, target.Y), target.Y+target.Height-state.Height)

	return state
}

// windowMemory follows the window and writes down where it is.
type windowMemory struct {
	path   string
	window *application.WebviewWindow

	// opened is what the last run left, kept apart from state because the window is put back on
	// this and the toolkit reports its own idea of where it went in the meantime.
	opened   windowState
	restored bool

	// closing stops every question to a window whose surface is going away under it.
	closing atomic.Bool

	// seen counts the move and resize events that arrived, so a run that saved nothing can say
	// whether the toolkit never reported anything or the writing is what failed.
	seen atomic.Int64

	mutex   sync.Mutex
	state   windowState
	pending *time.Timer
}

func newWindowMemory(path string, state windowState, restored bool) *windowMemory {
	return &windowMemory{path: path, opened: state, restored: restored, state: state}
}

// watch puts the window back where it was, on a screen that still exists, and then records every
// move and resize.
func (m *windowMemory) watch(app *application.App, window *application.WebviewWindow) {
	m.window = window

	// A hook rather than a listener: listeners run in their own goroutine, and by the time one
	// asking the window anything is scheduled the surface it would read is already freed.
	//
	// Written here rather than left to the delay or to shutdown. The delay is a second long, so a
	// window moved and then closed inside it loses the move; and OnShutdown does not reliably run on
	// Windows, which is what made this look like the geometry was remembered only sometimes.
	//
	// Nothing is asked of the window: every move and resize has already been recorded by the time
	// its event returned, and only the writing was waiting.
	window.RegisterHook(events.Common.WindowClosing, func(*application.WindowEvent) {
		m.closing.Store(true)
		m.save()
	})

	var once sync.Once

	// Which screens there are is only known once the application is up, so the placement is checked
	// when the window first appears rather than when it is built.
	window.OnWindowEvent(events.Common.WindowShow, func(*application.WindowEvent) {
		once.Do(func() { m.place(app) })
	})

	changes := []events.WindowEventType{
		events.Common.WindowDidMove,
		events.Common.WindowDidResize,
		events.Common.WindowMaximise,
		events.Common.WindowUnMaximise,
	}

	for _, change := range changes {
		window.OnWindowEvent(change, func(*application.WindowEvent) {
			m.seen.Add(1)
			m.note()
			m.scheduleSave()
		})
	}
}

// place moves the window onto the screens attached now. A maximised one already covers one of them.
func (m *windowMemory) place(app *application.App) {
	if !m.restored || m.closing.Load() || m.window.IsMaximised() || m.window.IsFullscreen() {
		return
	}

	fitted := fitToScreens(m.opened, workAreas(app.Screen.GetAll()))
	offset := m.decorationOffset()

	m.window.SetBounds(application.Rect{
		X:      fitted.X - offset.X,
		Y:      fitted.Y - offset.Y,
		Width:  fitted.Width,
		Height: fitted.Height,
	})

	// Written down rather than read back: the window manager carries out the move when it gets round
	// to it, and a window asked before then answers with where it still is.
	m.mutex.Lock()
	m.state.X, m.state.Y = fitted.X, fitted.Y
	m.state.Width, m.state.Height = fitted.Width, fitted.Height
	m.mutex.Unlock()

	m.scheduleSave()
}

// decorationOffset is what a move under X11 loses: the window is moved by its frame and answers
// with the position of its contents, a title bar apart, so a window put back where it was walks
// down the screen a frame at a time, run after run.
//
// The window has already been moved once, to the position it opened with, so the offset is the
// distance between what was asked for and what came back. Where the two agree — every other
// platform — it is zero and nothing is taken off.
func (m *windowMemory) decorationOffset() application.Point {
	landed := m.window.Bounds()

	// A desktop that will not place windows at all answers 0,0 to everything.
	if landed.Width <= 0 || (landed.X == 0 && landed.Y == 0) {
		return application.Point{}
	}

	offset := application.Point{X: landed.X - m.opened.X, Y: landed.Y - m.opened.Y}

	// A frame's worth at most, and never negative. Anything else is the desktop putting the window
	// where it wants it, and arguing with that is how a window ends up somewhere nobody asked for.
	if offset.X < 0 || offset.Y < 0 || offset.X > maxDecoration || offset.Y > maxDecoration {
		return application.Point{}
	}

	return offset
}

// note takes down where the window is now. A maximised, minimised or fullscreen one reports the
// geometry of the state it is in, so only the flag is kept and the geometry stands.
func (m *windowMemory) note() {
	if m.window == nil || m.closing.Load() {
		return
	}

	bounds := m.window.Bounds()

	// A window that will not say where it is leaves what it last said standing.
	if bounds.Width <= 0 || bounds.Height <= 0 {
		return
	}

	maximised := m.window.IsMaximised()
	settled := !maximised && !m.window.IsFullscreen() && !m.window.IsMinimised()

	m.mutex.Lock()
	defer m.mutex.Unlock()

	m.state.Maximised = maximised

	if settled && bounds.Width >= minWidth && bounds.Height >= minHeight {
		m.state.X, m.state.Y = bounds.X, bounds.Y
		m.state.Width, m.state.Height = bounds.Width, bounds.Height
	}
}

// scheduleSave writes once the window has stopped moving.
func (m *windowMemory) scheduleSave() {
	m.mutex.Lock()
	defer m.mutex.Unlock()

	if m.pending == nil {
		m.pending = time.AfterFunc(saveDelay, m.save)
		return
	}

	m.pending.Reset(saveDelay)
}

// flush is what quitting calls: the last move never waits out its delay. It writes what was last
// recorded and asks the window nothing, which by then may be half taken down.
func (m *windowMemory) flush() {
	m.save()
}

func (m *windowMemory) save() {
	m.mutex.Lock()

	if m.pending != nil {
		m.pending.Stop()
	}

	state := m.state
	m.mutex.Unlock()

	if err := saveWindowState(m.path, state); err != nil {
		log.Printf("narconet: saving the window geometry to %q: %v", m.path, err)
		return
	}

	log.Printf("narconet: saved window geometry %dx%d at %d,%d maximised=%v after %d event(s) to %q",
		state.Width, state.Height, state.X, state.Y, state.Maximised, m.seen.Load(), m.path)
}
