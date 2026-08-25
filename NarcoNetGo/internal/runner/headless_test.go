package runner

import (
	"os"
	"path/filepath"
	"strings"
	"testing"

	"gitlab.com/flir063-spt/narconet/narconetgo/internal/gameroot"
)

// A raid host that syncs without its profile is served every client-side mod a player gets, some of
// which stop it hosting raids. NarcoNet cannot know which, so it stops rather than guessing — and
// stopping is only right for a raid host, since a player falling back to the base configuration
// gets the mods it wanted anyway.

func installAt(t *testing.T, headless bool) gameroot.Install {
	t.Helper()

	root := t.TempDir()

	if headless {
		path := filepath.Join(root, filepath.FromSlash("BepInEx/plugins/Fika"))
		if err := os.MkdirAll(path, 0o755); err != nil {
			t.Fatalf("creating the Fika plugin directory: %v", err)
		}

		if err := os.WriteFile(filepath.Join(path, "Fika.Headless.dll"), []byte("raid host"), 0o644); err != nil {
			t.Fatalf("writing the headless plugin: %v", err)
		}
	}

	return gameroot.Install{Root: root}
}

func TestARaidHostRefusesWhenItsProfileWasNotApplied(t *testing.T) {
	err := refuseUnprofiledHeadless(installAt(t, true), "headless", "")
	if err == nil {
		t.Fatal("a headless whose profile the server did not apply must not sync")
	}

	for _, expected := range []string{"headless", "raid host", "Nothing has been synced"} {
		if !strings.Contains(err.Error(), expected) {
			t.Errorf("the message should mention %q, got:\n%s", expected, err)
		}
	}
}

func TestARaidHostSyncsWhenItsProfileWasApplied(t *testing.T) {
	if err := refuseUnprofiledHeadless(installAt(t, true), "headless", "headless"); err != nil {
		t.Errorf("the profile was applied, so there is nothing to refuse: %v", err)
	}
}

func TestWhatIsInTheProfileIsNotOurBusiness(t *testing.T) {
	// The guard asks whether a profile was applied, not whether it is any good. An admin who defines
	// one that excludes nothing has made a choice, and owns the result — that is a different thing
	// from us shipping a way to skip the profile altogether.
	if err := refuseUnprofiledHeadless(installAt(t, true), "headless", "headless"); err != nil {
		t.Errorf("an applied profile is an applied profile: %v", err)
	}
}

func TestAPlayerClientStillFallsBack(t *testing.T) {
	// Losing a profile costs a player nothing: the base configuration is the full mod list.
	if err := refuseUnprofiledHeadless(installAt(t, false), "ultrawide", ""); err != nil {
		t.Errorf("a player client should keep falling back, got: %v", err)
	}
}

func TestAskingForTheHeadlessProfileIsItselfADeclaration(t *testing.T) {
	// A Fika headless container sets NARCONET_PROFILE=headless. NarcoNetSync runs before the game,
	// and a container that mounts only what it needs may not show the plugin on disk — asking for
	// the well-known name is enough to be taken at your word.
	if err := refuseUnprofiledHeadless(installAt(t, false), "headless", ""); err == nil {
		t.Error("asking to sync as 'headless' must be treated as a raid host")
	}
}

func TestNoProfileAtAllIsNeverRefused(t *testing.T) {
	// An ordinary player runs with no profile; there is nothing for the server to fail to apply.
	if err := refuseUnprofiledHeadless(installAt(t, true), "", ""); err != nil {
		t.Errorf("no profile requested means nothing to refuse, got: %v", err)
	}
}

func TestTheProfileComparisonIgnoresCase(t *testing.T) {
	if err := refuseUnprofiledHeadless(installAt(t, true), "Headless", "headless"); err != nil {
		t.Errorf("the server echoing a different case is the same profile: %v", err)
	}
}

func TestARaidHostWithADifferentProfileNameIsAlsoProtected(t *testing.T) {
	// The install is what makes it a raid host, not the name it asked under.
	if err := refuseUnprofiledHeadless(installAt(t, true), "my-raid-host", ""); err == nil {
		t.Error("a Fika headless must refuse whatever it called its profile")
	}
}
