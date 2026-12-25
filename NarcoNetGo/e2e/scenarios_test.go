//go:build e2e

package e2e

import (
	"os"
	"os/exec"
	"path/filepath"
	"strings"
	"testing"
)

// everything is what a standard client ends up holding: the whole server tree minus the server's
// own exclusions (BepInEx/plugins/sptushonka/, **/*.log, the mod's own folder and ServerOnlyMod/state/).
//
// The SPT_Runtime/ entries are the alias under test. The server reads them from /opt/spt/user/mods
// inside the container and the client writes them here — if the on-disk name ever leaked onto the
// wire these would land under spt/ instead and this list would not match.
var everything = []string{
	"BepInEx/patchers/Patcher.dll",
	"BepInEx/plugins/AlphaMod/Alpha.dll",
	"BepInEx/plugins/AutoPresent/Auto.dll",
	"BepInEx/plugins/AlphaMod/data/nested.js",
	"BepInEx/plugins/BetaMod.dll",
	"BepInEx/plugins/EnemyMarkers/EnemyMarkers.dll",
	"BepInEx/plugins/OptOut/Opt.dll",
	"BepInEx/plugins/MadManBeavis-NarcoNet/NarcoNetSync",
	"BepInEx/plugins/PlayerOnly/Client.dll",
	"BepInEx/plugins/Volatile/Volatile.dll",
	"SPT_Runtime/user/mods/ServerOnlyMod/Server.dll",
	"SPT_Runtime/user/mods/ServerOnlyMod/db/items.json",
}

func TestFreshInstallSyncsEverythingAndSettles(t *testing.T) {
	game := newInstall(t)

	game.run()
	game.assertFiles(everything...)

	if got := game.read("BepInEx/plugins/AlphaMod/Alpha.dll"); got != "alpha v1" {
		t.Errorf("Alpha.dll holds %q", got)
	}

	// The whole point: a second look finds nothing left to do, which is what the in-game client
	// will find too.
	output := game.run()
	if !strings.Contains(output, "Already in step with the server") {
		t.Errorf("a second run should find nothing outstanding, got:\n%s", output)
	}
}

func TestServerExclusionsNeverReachTheClient(t *testing.T) {
	game := newInstall(t)
	game.run()

	if game.exists("BepInEx/plugins/sptushonka/SPTushonka.Custom.dll") {
		t.Error("BepInEx/plugins/sptushonka/ is excluded server-side and must never sync")
	}

	if game.exists("BepInEx/plugins/noisy.log") {
		t.Error("**/*.log is excluded server-side")
	}
}

func TestAnExcludedDirectoryTheClientOwnsIsLeftAlone(t *testing.T) {
	// BepInEx/plugins/sptushonka holds SPT's own plugins on every install, and the server excludes it. It
	// appears in no listing at either end — the client's copy is invisible to the comparison, rather
	// than absent from it, which is what would read as "delete the install's plugins".
	game := newInstall(t)
	game.write("BepInEx/plugins/sptushonka/SPTushonka.Core.dll", "part of this client's install")

	game.run()

	if !game.exists("BepInEx/plugins/sptushonka/SPTushonka.Core.dll") {
		t.Fatal("a server-excluded directory must never cause the client's own files to be deleted")
	}

	if got := game.read("BepInEx/plugins/sptushonka/SPTushonka.Core.dll"); got != "part of this client's install" {
		t.Errorf("the local file was overwritten: got %q", got)
	}
}

func TestEmptyDirectoriesAreCreated(t *testing.T) {
	game := newInstall(t)
	game.run()

	info, err := os.Stat(game.path("BepInEx/plugins/Empty"))
	if err != nil || !info.IsDir() {
		t.Errorf("the server lists an empty directory, so the client should create it: %v", err)
	}
}

func TestChangedFilesAreReplaced(t *testing.T) {
	game := newInstall(t)
	game.run()

	game.write("BepInEx/plugins/BetaMod.dll", "tampered")
	game.run()

	if got := game.read("BepInEx/plugins/BetaMod.dll"); got != "beta v1" {
		t.Errorf("a differing hash should be re-downloaded, got %q", got)
	}
}

func TestFilesTheServerDoesNotHaveAreDeleted(t *testing.T) {
	game := newInstall(t)
	game.run()

	game.write("BepInEx/plugins/Stray.dll", "left over from an uninstall")
	game.run()

	if game.exists("BepInEx/plugins/Stray.dll") {
		t.Error("a local file the server does not have should be deleted")
	}
}

func TestDeletionsCanBeSwitchedOff(t *testing.T) {
	game := newInstall(t)
	game.clientConfig("[General]\nDelete Removed Files = false\n")
	game.run()

	game.write("BepInEx/plugins/Stray.dll", "kept by the player's choice")
	game.run()

	if !game.exists("BepInEx/plugins/Stray.dll") {
		t.Error("the in-game plugin's 'Delete Removed Files = false' must be honoured")
	}
}

func TestLocalExclusionsAreHonouredOnUnenforcedPaths(t *testing.T) {
	game := newInstall(t)
	game.localExclusions("BepInEx/plugins/OptOut/")
	game.run()

	if game.exists("BepInEx/plugins/OptOut/Opt.dll") {
		t.Error("a locally excluded path should not be downloaded")
	}

	// And a file already there is invisible to the comparison, so it is not a removal either.
	game.write("BepInEx/plugins/OptOut/Mine.dll", "the player's own build")
	game.run()

	if !game.exists("BepInEx/plugins/OptOut/Mine.dll") {
		t.Error("a locally excluded file must not be deleted")
	}
}

func TestLocalExclusionsDoNotApplyToAnEnforcedPath(t *testing.T) {
	game := newInstall(t)
	game.localExclusions("BepInEx/patchers/")
	game.run()

	if !game.exists("BepInEx/patchers/Patcher.dll") {
		t.Error("BepInEx/patchers is enforced, so a local exclusion must not opt out of it")
	}
}

func TestASwitchedOffSyncPathIsSkipped(t *testing.T) {
	game := newInstall(t)
	// Keyed by the sync path's Name, which is what BepInEx binds the toggle under.
	game.clientConfig("[Synced Paths]\nPlugins = false\n")
	game.run()

	if game.exists("BepInEx/plugins/BetaMod.dll") {
		t.Error("a sync path switched off in the plugin's config should be skipped")
	}

	if !game.exists("BepInEx/patchers/Patcher.dll") {
		t.Error("an enforced path cannot be switched off")
	}
}

func TestHeadlessProfileGetsItsOwnExclusions(t *testing.T) {
	game := newInstall(t)
	output := game.run("--profile", "headless")

	if !strings.Contains(output, "profile: headless") {
		t.Errorf("the server should have applied the profile, got:\n%s", output)
	}

	if game.exists("BepInEx/plugins/PlayerOnly/Client.dll") {
		t.Error("the headless profile excludes BepInEx/plugins/PlayerOnly/")
	}

	if !game.exists("BepInEx/plugins/BetaMod.dll") {
		t.Error("a profile adds exclusions; it does not stop the rest syncing")
	}
}

func TestAHeadlessInfersItsProfileWithoutBeingTold(t *testing.T) {
	// A Fika headless container does not necessarily set NARCONET_PROFILE. The in-game plugin has
	// always inferred it from the loaded Fika plugin; this client reads the same fact off disk, so
	// a raid host is protected whether or not anyone remembered to configure it.
	game := newInstall(t)
	game.makeHeadless()

	output := game.run()

	if !strings.Contains(output, "profile: headless (inferred") {
		t.Errorf("the install is a raid host, so the profile should have been inferred, got:\n%s", output)
	}

	if game.exists("BepInEx/plugins/PlayerOnly/Client.dll") {
		t.Error("the headless profile excludes BepInEx/plugins/PlayerOnly/")
	}

	if !game.exists("BepInEx/plugins/Fika/Fika.Headless.dll") {
		t.Fatal("the headless must not delete the plugin that makes it a raid host")
	}
}

func TestAHeadlessRefusesToSyncWithoutItsProfile(t *testing.T) {
	// The case an admin reaches by emptying 'profiles:' and then running a headless. Syncing would
	// hand it every client-side mod a player gets, some of which stop it hosting raids, so it stops
	// instead of guessing — loudly, and without touching anything.
	game := newInstall(t)
	game.makeHeadless()
	game.write("BepInEx/plugins/Leftover.dll", "must survive an aborted sync")

	output, err := game.runWithEnv([]string{"NARCONET_PROFILE=nosuchprofile"})
	if err == nil {
		t.Fatalf("a raid host whose profile the server does not define must not sync, got:\n%s", output)
	}

	for _, expected := range []string{"raid host", "Nothing has been synced", "nosuchprofile"} {
		if !strings.Contains(output, expected) {
			t.Errorf("the refusal should mention %q, got:\n%s", expected, output)
		}
	}

	// Refusing means refusing: nothing downloaded, nothing deleted.
	if !game.exists("BepInEx/plugins/Leftover.dll") {
		t.Error("a refused sync must not delete anything")
	}

	if game.exists("BepInEx/plugins/BetaMod.dll") {
		t.Error("a refused sync must not download anything")
	}
}

func TestThereIsNoWayToSyncAHeadlessWithoutAProfile(t *testing.T) {
	// Deliberately not offered. A raid host syncing without its profile is bricked either way, so a
	// switch to allow it would only move the blame. Defining the profile is the way forward, and
	// what goes in it is the admin's business.
	game := newInstall(t)
	game.makeHeadless()

	for _, environment := range [][]string{
		{"NARCONET_PROFILE=nosuchprofile", "NARCONET_ALLOW_HEADLESS_WITHOUT_PROFILE=1"},
		{"NARCONET_PROFILE=nosuchprofile", "NARCONET_FORCE=1"},
	} {
		if output, err := game.runWithEnv(environment); err == nil {
			t.Errorf("%v must not talk a raid host past its missing profile, got:\n%s", environment, output)
		}
	}
}

func TestAProfileTheServerDoesNotDefineIsReported(t *testing.T) {
	game := newInstall(t)
	output := game.run("--profile", "nonesuch")

	if !strings.Contains(output, "did not apply it") {
		t.Errorf("an unapplied profile must be reported, not silently ignored, got:\n%s", output)
	}

	// Serving the base configuration rather than failing is what keeps an unattended client running.
	game.assertFiles(everything...)
}

func TestAFullWipeIsRefused(t *testing.T) {
	game := newInstall(t)

	// A sync path the server has nothing under, which is what a misconfigured path looks like
	// rather than a cleanup someone asked for.
	game.write("BepInEx/NothingOnServer/SomeMod.cfg", "the player's settings")

	output := game.run()

	if !game.exists("BepInEx/NothingOnServer/SomeMod.cfg") {
		t.Fatal("the full-wipe guard should have refused to empty the path")
	}

	if !strings.Contains(output, "refusing to delete") {
		t.Errorf("the refusal should be reported, got:\n%s", output)
	}
}

func TestAFullWipeIsObeyedWhenAskedFor(t *testing.T) {
	game := newInstall(t)
	game.write("BepInEx/config/SomeMod.cfg", "the player's settings")

	game.run("--allow-full-path-wipes")

	if game.exists("BepInEx/NothingOnServer/SomeMod.cfg") {
		t.Error("--allow-full-path-wipes should obey the server's empty listing")
	}
}

func TestDryRunChangesNothing(t *testing.T) {
	game := newInstall(t)
	output := game.run("--dry-run")

	if !strings.Contains(output, "Dry run") {
		t.Errorf("expected a dry-run summary, got:\n%s", output)
	}

	game.assertFiles()
}

func TestTheClientDoesNotReplaceItself(t *testing.T) {
	game := newInstall(t)

	// Where the release puts it: inside BepInEx/plugins, which is a sync path, so it is a sync
	// candidate like any other file.
	own := "BepInEx/plugins/MadManBeavis-NarcoNet/NarcoNetSync"
	game.mkdir(filepath.Dir(own))

	contents, err := os.ReadFile(binary)
	if err != nil {
		t.Fatalf("reading the built client: %v", err)
	}

	if err := os.WriteFile(game.path(own), contents, 0o755); err != nil {
		t.Fatalf("installing the client into the game: %v", err)
	}

	// Run the copy from inside the install, with no --game-dir, so it locates the root the way a
	// double-click would and recognises itself.
	command := exec.CommandContext(t.Context(), game.path(own), "--no-pause")
	command.Dir = game.Root
	command.Env = append(os.Environ(), "NARCONET_PROFILE=")

	output, err := command.CombinedOutput()
	if err != nil {
		t.Fatalf("running the installed client failed: %v\n%s", err, output)
	}

	if !game.exists(own) {
		t.Fatal("the client deleted its own executable")
	}

	if !strings.Contains(string(output), "left for the in-game client") {
		t.Errorf("the skipped executable should be reported, got:\n%s", output)
	}
}

func TestSeveralServersWithoutATerminalFailClearly(t *testing.T) {
	// A container has no terminal to prompt at, so the client must name the flag rather than hang.
	game := newInstall(t)
	game.write("SPT_Runtime/user/Launcher/LauncherSettings.json", `{
	  "Servers": [
	    {"Name": "E2E", "IpAddress": "`+serverAddress+`", "ServerId": "e2e"},
	    {"Name": "Other", "IpAddress": "127.0.0.1:9999", "ServerId": "other"}
	  ]
	}`)

	output, err := game.tryRun()
	if err == nil {
		t.Fatalf("expected a clear failure, got:\n%s", output)
	}

	for _, expected := range []string{"--server-name", "E2E", "Other", "Local Server"} {
		if !strings.Contains(output, expected) {
			t.Errorf("the message should mention %q, got:\n%s", expected, output)
		}
	}
}

func TestNamingAServerResolvesTheAmbiguity(t *testing.T) {
	game := newInstall(t)
	game.write("SPT_Runtime/user/Launcher/LauncherSettings.json", `{
	  "Servers": [
	    {"Name": "E2E", "IpAddress": "`+serverAddress+`", "ServerId": "e2e"},
	    {"Name": "Other", "IpAddress": "127.0.0.1:9999", "ServerId": "other"}
	  ]
	}`)

	game.run("--server-name", "E2E")
	game.assertFiles(everything...)
}

func TestAHeadlessNeedsOnlyTheVariablesItsContainerAlreadySets(t *testing.T) {
	// No launcher has ever run here, and SERVER_URL/SERVER_PORT are what a Fika headless container
	// is already given.
	game := newInstall(t)
	if err := os.Remove(game.path("SPT_Runtime/user/Launcher/LauncherSettings.json")); err != nil {
		t.Fatalf("removing the launcher settings: %v", err)
	}

	host, port, _ := strings.Cut(serverAddress, ":")

	output, err := game.runWithEnv([]string{
		"SERVER_URL=" + host,
		"SERVER_PORT=" + port,
		"NARCONET_PROFILE=headless",
	})
	if err != nil {
		t.Fatalf("running from the container's variables failed: %v\n%s", err, output)
	}

	if !strings.Contains(output, "SERVER_URL and SERVER_PORT") {
		t.Errorf("the address should have come from the container's variables, got:\n%s", output)
	}

	if !strings.Contains(output, "profile: headless") {
		t.Errorf("NARCONET_PROFILE should have reached the server, got:\n%s", output)
	}

	if game.exists("BepInEx/plugins/PlayerOnly/Client.dll") {
		t.Error("the headless profile excludes BepInEx/plugins/PlayerOnly/")
	}

	if !game.exists("BepInEx/plugins/BetaMod.dll") {
		t.Error("the rest should still sync")
	}
}
