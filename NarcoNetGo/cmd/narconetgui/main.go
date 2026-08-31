// Command narconetgui is the window over the same runner narconetsync drives from a terminal.
//
// It shows what a server has installed, which needs no key, and lets an admin holding one install
// mods without reaching for scp.
package main

import (
	"embed"
	"errors"
	"fmt"
	"log"
	"os"

	flags "github.com/jessevdk/go-flags"
	"github.com/wailsapp/wails/v3/pkg/application"
	"github.com/wailsapp/wails/v3/pkg/events"

	"gitlab.com/flir063-spt/narconet/narconetgo/internal/runner"
)

//go:embed all:frontend/dist
var assets embed.FS

func main() {
	// First, so that everything after it — including a failure to parse the options — is written
	// somewhere readable on a build with no console.
	startLogging()

	// Both before anything loads the webview.
	useBundledWebKit()
	allowWebViewToStart()

	// The same options the console client resolves, from the same three places. This is what makes
	// a per-server shortcut work here: "narconetgui --server-name Friends" comes up on Friends.
	options, err := runner.ParseOptions(os.Args[1:])
	if err != nil {
		var help *flags.Error
		if errors.As(err, &help) && errors.Is(help.Type, flags.ErrHelp) {
			return
		}

		// Fatal rather than shown in the window: every later step reads these, so a window opened
		// on options that would not parse would be showing something nobody asked for.
		log.Fatalln("narconetgui:", err)
	}

	// Listed in --help, which is the console client's, so it has to do what it says rather than open
	// a window.
	if options.Version {
		fmt.Println("NarcoNet", runner.Version)
		return
	}

	narconet := &NarcoNetService{options: options, answers: make(chan runner.Decision, 1)}

	statePath := windowStatePath()
	state, restored := loadWindowState(statePath)
	memory := newWindowMemory(statePath, state, restored)

	log.Printf("narconet: window state %q, restored=%v, %dx%d at %d,%d maximised=%v",
		statePath, restored, state.Width, state.Height, state.X, state.Y, state.Maximised)

	app := application.New(application.Options{
		Name:        "NarcoNet",
		Description: "Mods on this server, and a way to add to them",
		Services: []application.Service{
			application.NewService(narconet),
		},
		Assets: application.AssetOptions{
			Handler: application.AssetFileServerFS(assets),
		},

		// Quitting is the last chance to write down where the window ended up.
		OnShutdown: memory.flush,
	})

	geometry := application.WebviewWindowOptions{
		Title:  "NarcoNet " + runner.Version,
		Width:  state.Width,
		Height: state.Height,

		// Below this the list has nothing left to drop and starts eating the mod names.
		MinWidth:  minWidth,
		MinHeight: minHeight,

		// Dropping a handful of archives on the window is the whole point of the upload screen.
		EnableFileDrop: true,
	}

	// Without a remembered position the window is centred, which is what the toolkit does anyway.
	if restored {
		geometry.InitialPosition = application.WindowXY
		geometry.X, geometry.Y = state.X, state.Y
	}

	if state.Maximised {
		geometry.StartState = application.WindowStateMaximised
	}

	window := app.Window.NewWithOptions(geometry)

	memory.watch(app, window)

	narconet.app = app

	// Forwarded as an event rather than returned from a call, because nothing asked for it: the
	// files arrive when the person lets go of the mouse.
	window.OnWindowEvent(events.Common.WindowFilesDropped, func(event *application.WindowEvent) {
		files := event.Context().DroppedFiles()

		// Logged because a drop crosses GTK, wails and the webview before it reaches Elm, and
		// without this the only symptom is that nothing happens anywhere along the way.
		log.Printf("narconet: %d file(s) dropped: %v", len(files), files)

		app.Event.Emit(FilesDroppedEvent, files)
	})

	if err := app.Run(); err != nil {
		log.Fatal(err)
	}
}
