package gameroot_test

import (
	"testing"

	"gitlab.com/flir063-spt/narconet/narconetgo/internal/gameroot"
)

// Both clients read the same [Synced Paths] section. The in-game plugin stores a toggle under its
// sync path; a config it has not rewritten yet still stores it under the path's name. This client
// runs before the game, so on the first launch after an upgrade the old key is the only one there
// is — reading only the new one would silently ignore every choice the player has made.
func TestPathEnabledReadsBothKeyForms(t *testing.T) {
	const (
		path = "BepInEx/plugins/HollywoodGraphics"
		name = "Optional: Eye candy"
	)

	cases := []struct {
		label   string
		saved   map[string]bool
		want    bool
		comment string
	}{
		{
			label: "stored by path",
			saved: map[string]bool{"bepinex/plugins/hollywoodgraphics": false},
			want:  false,
		},
		{
			label:   "stored by name, not yet rewritten",
			saved:   map[string]bool{"optional: eye candy": false},
			want:    false,
			comment: "the upgrade case",
		},
		{
			label:   "both present",
			saved:   map[string]bool{"bepinex/plugins/hollywoodgraphics": false, "optional: eye candy": true},
			want:    false,
			comment: "the path is the one the plugin writes now, so it wins",
		},
		{
			label: "neither present",
			saved: map[string]bool{"something/else": false},
			want:  true,
		},
	}

	for _, testCase := range cases {
		settings := gameroot.ClientSettings{EnabledPaths: testCase.saved}

		if got := settings.PathEnabled(path, name, true, false); got != testCase.want {
			t.Errorf("%s: got %v, want %v %s", testCase.label, got, testCase.want, testCase.comment)
		}
	}
}

func TestPathEnabledAlwaysSyncsAnEnforcedPath(t *testing.T) {
	settings := gameroot.ClientSettings{
		EnabledPaths: map[string]bool{"bepinex/plugins": false, "plugins": false},
	}

	if !settings.PathEnabled("BepInEx/plugins", "Plugins", false, true) {
		t.Error("an enforced path syncs whatever the player saved")
	}
}

func TestPathEnabledFallsBackBeforeTheFirstRun(t *testing.T) {
	// No config file yet, so no opinion either way: the server's default stands.
	var settings gameroot.ClientSettings

	if !settings.PathEnabled("BepInEx/plugins", "Plugins", true, false) {
		t.Error("want the server default of true")
	}

	if settings.PathEnabled("BepInEx/plugins", "Plugins", false, false) {
		t.Error("want the server default of false")
	}
}
