// Command narconetgui is the window over the same runner narconetsync drives from a terminal.
//
// It shows what a server has installed, which needs no key, and lets an admin holding one install
// mods without reaching for scp.
package main

import (
	"embed"
	"log"

	"github.com/wailsapp/wails/v3/pkg/application"
	"github.com/wailsapp/wails/v3/pkg/events"

	"gitlab.com/flir063-spt/narconet/narconetgo/internal/runner"
)

//go:embed all:frontend/dist
var assets embed.FS

func main() {
	// Both before anything loads the webview.
	useBundledWebKit()
	allowWebViewToStart()

	app := application.New(application.Options{
		Name:        "NarcoNet",
		Description: "Mods on this server, and a way to add to them",
		Services: []application.Service{
			application.NewService(&NarcoNetService{}),
		},
		Assets: application.AssetOptions{
			Handler: application.AssetFileServerFS(assets),
		},
	})

	window := app.Window.NewWithOptions(application.WebviewWindowOptions{
		Title:  "NarcoNet " + runner.Version,
		Width:  1000,
		Height: 720,

		// Below this the list has nothing left to drop and starts eating the mod names.
		MinWidth:  640,
		MinHeight: 420,

		// Dropping a handful of archives on the window is the whole point of the upload screen.
		EnableFileDrop: true,
	})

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
