//go:build e2e

package e2e

import (
	"os"
	"path/filepath"
	"strings"
	"testing"
)

// serverConfigPath is the live config the container reads, inside the bind-mounted tree.
const serverConfigPath = "server/SPT_Runtime/user/mods/NarcoNet-Server/config.yaml"

// optOutBlock is the config entry retireOptOut removes. Matched literally so that editing the
// fixture without editing this fails the test rather than silently retiring nothing.
const optOutBlock = `  - name: "Opt-out mod"
    path: BepInEx/plugins/OptOut
    enabled: true
    optional: true
    enforced: false
    silent: false
    restartRequired: false

`

// retireOptOut takes the opt-out mod out of the server: gone from the config, and gone from disk.
//
// Both are needed. A path dropped from the config but still on disk is not retired — a catch-all
// above it takes over serving those files, and telling clients to delete them would fight that.
// Only when the files are gone too does the server say "this mod is over".
//
// The server is restarted so it reloads: retirement is decided at startup, by comparing the config
// against the record of what the previous boot served.
func retireOptOut(t *testing.T) {
	t.Helper()

	originalConfig, err := os.ReadFile(serverConfigPath)
	if err != nil {
		t.Fatalf("reading the server config: %v", err)
	}

	if !strings.Contains(string(originalConfig), optOutBlock) {
		t.Fatalf("the opt-out block is not in %s as written here — the fixture and this test have drifted",
			serverConfigPath)
	}

	servedDir := filepath.Join("server", filepath.FromSlash(optOutPath))
	servedFile := filepath.Join("server", filepath.FromSlash(optOutFile))

	originalFile, err := os.ReadFile(servedFile)
	if err != nil {
		t.Fatalf("reading the served mod: %v", err)
	}

	t.Cleanup(func() {
		if err := os.WriteFile(serverConfigPath, originalConfig, 0o644); err != nil {
			t.Errorf("restoring the server config: %v", err)
		}

		if err := writeFile(servedFile, string(originalFile)); err != nil {
			t.Errorf("restoring the served mod: %v", err)
		}

		restartServer(t)
	})

	updated := strings.Replace(string(originalConfig), optOutBlock, "", 1)
	if err := os.WriteFile(serverConfigPath, []byte(updated), 0o644); err != nil {
		t.Fatalf("rewriting the server config: %v", err)
	}

	if err := os.RemoveAll(servedDir); err != nil {
		t.Fatalf("removing the served mod: %v", err)
	}

	restartServer(t)
}

func restartServer(t *testing.T) {
	t.Helper()

	if err := compose("restart"); err != nil {
		t.Fatalf("restarting the server: %v", err)
	}

	if err := waitForNarcoNet(); err != nil {
		t.Fatalf("the server did not come back: %v", err)
	}
}

// TestARetiredModIsUninstalled is the case nothing else can cover: an admin deletes a mod, and
// every client that already has it must lose it too. The server has no other moment to say so —
// a client only ever hears about paths the server currently lists, and a deleted one is not listed.
func TestARetiredModIsUninstalled(t *testing.T) {
	game := newInstall(t)

	game.run()
	if !game.exists(optOutFile) {
		t.Fatal("precondition: the mod should be installed before it is retired")
	}

	// A file the player added under the mod's folder. It has to survive the retirement, exactly as
	// it survives an untick.
	game.write(optOutPath+"/my-own-settings.cfg", "the player put this here")

	retireOptOut(t)

	output := game.run()

	if game.exists(optOutFile) {
		t.Error("a retired mod should be uninstalled from the client")
	}

	if !game.exists(optOutPath + "/my-own-settings.cfg") {
		t.Error("a file NarcoNet never installed must survive a retirement")
	}

	if !strings.Contains(output, "removed from the server") {
		t.Errorf("the run should say the path was retired, got:\n%s", output)
	}
}

// TestARetiredModIsNotMistakenForAMisconfiguredServer is the distinction the Retired flag exists to
// make. An empty listing looks identical to a server that has lost its files, and the client refuses
// that one — so retirement had to be said outright rather than inferred.
func TestARetiredModIsNotMistakenForAMisconfiguredServer(t *testing.T) {
	game := newInstall(t)
	game.run()

	retireOptOut(t)

	output := game.run()

	if strings.Contains(output, "refusing to delete") {
		t.Errorf("a retired path must not trip the full-wipe guard, got:\n%s", output)
	}
}

// dropOptOutFromConfig takes the opt-out mod out of the config and leaves its files where they are.
//
// The half of retirement that must not retire anything. BepInEx/plugins sits above this path, so
// with the entry gone the catch-all serves those same files — and a tombstone would tell clients to
// delete what the server is still handing them.
func dropOptOutFromConfig(t *testing.T) {
	t.Helper()

	original, err := os.ReadFile(serverConfigPath)
	if err != nil {
		t.Fatalf("reading the server config: %v", err)
	}

	if !strings.Contains(string(original), optOutBlock) {
		t.Fatalf("the opt-out block is not in %s as written here — the fixture and this test have drifted",
			serverConfigPath)
	}

	t.Cleanup(func() {
		if err := os.WriteFile(serverConfigPath, original, 0o644); err != nil {
			t.Errorf("restoring the server config: %v", err)
		}

		restartServer(t)
	})

	updated := strings.Replace(string(original), optOutBlock, "", 1)
	if err := os.WriteFile(serverConfigPath, []byte(updated), 0o644); err != nil {
		t.Fatalf("rewriting the server config: %v", err)
	}

	restartServer(t)
}

// TestAPathDroppedFromTheConfigButStillOnDiskIsNotRetired is the inverse of retirement, and the one
// where a wrong answer deletes files the server is actively serving.
//
// An admin folding a mod back into the catch-all above it removes only the entry. Nothing about the
// mod changed — the same files go to the same clients — so nothing may be uninstalled.
func TestAPathDroppedFromTheConfigButStillOnDiskIsNotRetired(t *testing.T) {
	game := newInstall(t)

	game.run()
	if !game.exists(optOutFile) {
		t.Fatal("precondition: the mod should be installed before its entry is dropped")
	}

	dropOptOutFromConfig(t)

	output := game.run()

	if !game.exists(optOutFile) {
		t.Error("a path still on disk was retired, and the client deleted what the catch-all serves")
	}

	if strings.Contains(output, "removed from the server") {
		t.Errorf("nothing was retired, so nothing should say so, got:\n%s", output)
	}

	if strings.Contains(output, "refusing to delete") {
		t.Errorf("the files are still served, so no path went empty, got:\n%s", output)
	}
}

// TestAClientThatNeverHadTheModIsUnaffected: a retirement is an instruction to undo an install, and
// an install that never happened has nothing to undo.
func TestAClientThatNeverHadTheModIsUnaffected(t *testing.T) {
	retireOptOut(t)

	game := newInstall(t)
	game.write(optOutPath+"/unrelated.dll", "nothing to do with the retired mod")

	game.run()

	if !game.exists(optOutPath + "/unrelated.dll") {
		t.Error("a client with no record of the mod has nothing of ours under that path")
	}
}
