package runner

import (
	"context"
	"strings"

	"gitlab.com/flir063-spt/narconet/narconetgo/internal/apply"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/client"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/gameroot"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/settings"
)

// storeSettings keeps the server's rules for mod settings for the patcher, which applies them when the
// game starts. Whatever goes wrong, the old rules stay and the sync goes on.
func storeSettings(ctx context.Context, server *client.Client, address, player string, applier *apply.Applier, out Reporter) {
	player = strings.TrimSpace(player)
	if player == "" || server.ServerID() == "" {
		return
	}

	rules, known, err := server.Settings(ctx)
	if err == nil && known {
		err = settings.Store(applier.Install.Path(gameroot.StoredSettings), address, server.ServerID(), player, rules, applier)
	}

	if err != nil {
		out.Warnf("could not take the server's mod settings (%v). What the server sent before still counts.", err)
	}
}
