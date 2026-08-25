// Command narconetgui is the window over the same runner narconetsync drives from a terminal.
//
// It shows what a server has installed, which needs no key, and lets an admin holding one install
// mods without reaching for scp.
package main

import (
	"embed"
	"log"

	"github.com/wailsapp/wails/v3/pkg/application"

	"gitlab.com/flir063-spt/narconet/narconetgo/internal/runner"
)

//go:embed all:frontend/dist
var assets embed.FS

func main() {
	// Before anything loads the webview.
	useBundledWebKit()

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

	app.Window.NewWithOptions(application.WebviewWindowOptions{
		Title:  "NarcoNet " + runner.Version,
		Width:  1000,
		Height: 720,
	})

	if err := app.Run(); err != nil {
		log.Fatal(err)
	}
}
