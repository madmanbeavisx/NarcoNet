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
// own exclusions (BepInEx/plugins/spt/, **/*.log, the mod's own folder and ServerOnlyMod/secrets/).
//
// The SPT_Runtime/ entries are the alias under test. The server reads them from /opt/spt/user/mods
// inside the container and the client writes them here — if the on-disk name ever leaked onto the
// wire these would land under spt/ instead and this list would not match.
var everything = []string{
	"BepInEx/patchers/Patcher.dll",
	"BepInEx/plugins/AlphaMod/Alpha.dll",
	"BepInEx/plugins/AlphaMod/data/nested.js",
	"BepInEx/plugins/BetaMod.dll",
	"BepInEx/plugins/OptOut/Opt.dll",
	"BepInEx/plugins/PlayerOnly/Client.dll",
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

	if game.exists("BepInEx/plugins/spt/SPT.Custom.dll") {
		t.Error("BepInEx/plugins/spt/ is excluded server-side and must never sync")
	}

	if game.exists("BepInEx/plugins/noisy.log") {
		t.Error("**/*.log is excluded server-side")
	}
}

func TestAnExcludedDirectoryTheClientOwnsIsLeftAlone(t *testing.T) {
	// BepInEx/plugins/spt holds SPT's own plugins on every install, and the server excludes it. The
	// server advertises it as an empty directory, so if the client compared its own copy against
	// that listing it would delete the install's plugins on the first sync.
	game := newInstall(t)
	game.write("BepInEx/plugins/spt/SPT.Core.dll", "part of this client's install")

	game.run()

	if !game.exists("BepInEx/plugins/spt/SPT.Core.dll") {
		t.Fatal("a server-excluded directory must never cause the client's own files to be deleted")
	}

	if got := game.read("BepInEx/plugins/spt/SPT.Core.dll"); got != "part of this client's install" {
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

	// BepInEx/config is a sync path the server has nothing under, which is what a misconfigured
	// path looks like rather than a cleanup someone asked for.
	game.write("BepInEx/config/SomeMod.cfg", "the player's settings")

	output := game.run()

	if !game.exists("BepInEx/config/SomeMod.cfg") {
		t.Fatal("the full-wipe guard should have refused to empty BepInEx/config")
	}

	if !strings.Contains(output, "refusing to delete") {
		t.Errorf("the refusal should be reported, got:\n%s", output)
	}
}

func TestAFullWipeIsObeyedWhenAskedFor(t *testing.T) {
	game := newInstall(t)
	game.write("BepInEx/config/SomeMod.cfg", "the player's settings")

	game.run("--allow-full-path-wipes")

	if game.exists("BepInEx/config/SomeMod.cfg") {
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
	command := exec.Command(game.path(own), "--no-pause")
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
