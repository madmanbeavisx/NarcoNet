package main

import (
	"context"
	"encoding/json"
	"errors"
	"fmt"

	"gitlab.com/flir063-spt/narconet/narconetgo/internal/client"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/gameroot"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/runner"
)

// NarcoNetService is what the Elm frontend calls.
//
// A thin shell over what the console client already does: every decision belongs to the frontend, so
// this only ever fetches something or performs one operation.
type NarcoNetService struct{}

// Server names the server this install syncs against, for the window to show.
//
// Nothing to choose between here: where a launcher lists several and has not recorded which was
// played last, the window says so rather than picking one behind the player's back.
func (s *NarcoNetService) Server() (string, error) {
	install := gameroot.Install{}

	server, err := install.SelectServer("")
	if err != nil {
		var ambiguous *gameroot.AmbiguousServerError
		if errors.As(err, &ambiguous) {
			return "", fmt.Errorf("this launcher knows several servers and has not recorded which was played last")
		}

		return "", err
	}

	return server.String(), nil
}

// Mods is what the server has installed, as JSON the frontend decodes itself.
//
// Passed through rather than re-modelled in Go: the shape is the contract's, and a struct here would
// be a third copy of it to keep in step with the spec and the Elm.
func (s *NarcoNetService) Mods() (json.RawMessage, error) {
	install := gameroot.Install{}

	server, err := install.SelectServer("")
	if err != nil {
		return nil, err
	}

	api, err := client.New(client.Options{ServerURL: server.URL(), Version: runner.Version})
	if err != nil {
		return nil, err
	}

	return api.Mods(context.Background())
}
