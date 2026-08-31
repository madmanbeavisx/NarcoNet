//go:build e2e

package e2e

import (
	"archive/zip"
	"context"
	"encoding/json"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"

	"gitlab.com/flir063-spt/narconet/narconetgo/internal/client"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/compat"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/runner"
)

// Installing a mod over the API, which is the window's half of the contract.
//
// Driven through internal/client rather than the binary the other files here use, because there is
// no console command for it: the window calls this package directly, so this is the same code path
// an admin's upload takes.

// api is a client pointed at the test server.
func api(t *testing.T) *client.Client {
	t.Helper()

	built, err := client.New(client.Options{ServerURL: serverURL, Version: runner.Version})
	if err != nil {
		t.Fatalf("building a client: %v", err)
	}

	return built
}

// uploadKey is the key the server minted for itself at startup.
//
// Read from the host side of the mount rather than configured: a key an admin can choose is a key
// that ends up in a config file, which is the thing UploadKeyService exists to avoid.
func uploadKey(t *testing.T) string {
	t.Helper()

	path := filepath.Join("server", "SPT_Runtime", "user", "mods", "NarcoNet-Server", "data", "upload-key.txt")

	deadline := time.Now().Add(30 * time.Second)

	for {
		contents, err := os.ReadFile(path)
		if err == nil && strings.TrimSpace(string(contents)) != "" {
			return strings.TrimSpace(string(contents))
		}

		if time.Now().After(deadline) {
			t.Fatalf("the server never wrote %s: %v", path, err)
		}

		time.Sleep(time.Second)
	}
}

// modArchive writes a zip holding each named entry, taking the bytes from a fixture on disk.
func modArchive(t *testing.T, entries map[string]string) string {
	t.Helper()

	path := filepath.Join(t.TempDir(), "mod.zip")

	file, err := os.Create(path)
	if err != nil {
		t.Fatal(err)
	}

	writer := zip.NewWriter(file)

	for name, fixture := range entries {
		contents, err := os.ReadFile(fixture)
		if err != nil {
			t.Fatal(err)
		}

		entry, err := writer.Create(name)
		if err != nil {
			t.Fatal(err)
		}

		if _, err := entry.Write(contents); err != nil {
			t.Fatal(err)
		}
	}

	if err := writer.Close(); err != nil {
		t.Fatal(err)
	}

	if err := file.Close(); err != nil {
		t.Fatal(err)
	}

	return path
}

// servedPlugin is one entry of the Plugins array the mods endpoint reports.
type servedPlugin struct {
	Guid    string `json:"Guid"`
	Version string `json:"Version"`
	Path    string `json:"Path"`
}

func servedPlugins(t *testing.T) []servedPlugin {
	t.Helper()

	raw, err := api(t).Mods(context.Background())
	if err != nil {
		t.Fatalf("asking what is installed: %v", err)
	}

	var payload struct {
		Plugins []servedPlugin `json:"Plugins"`
	}

	if err := json.Unmarshal(raw, &payload); err != nil {
		t.Fatalf("reading the mod list: %v", err)
	}

	return payload.Plugins
}

func TestTheServerSaysWhichPluginsAClientWouldReceive(t *testing.T) {
	found := servedPlugins(t)

	if len(found) != 1 {
		t.Fatalf("got %+v, want the one served plugin", found)
	}

	if found[0].Guid != "flir.enemymarkers" || found[0].Version != "1.4.0" {
		t.Errorf("got %+v, want flir.enemymarkers 1.4.0", found[0])
	}

	if found[0].Path != "BepInEx/plugins/EnemyMarkers/EnemyMarkers.dll" {
		t.Errorf("got %q, want the file it was read from", found[0].Path)
	}
}

func TestAPluginTheServerExcludesIsNotOneAClientWouldReceive(t *testing.T) {
	// The same assembly sits under BepInEx/plugins/spt/, which the config never syncs. A client
	// carries SPT's own plugins from its install, so a list built from what the server serves is the
	// answer for a fresh machine only if it leaves them out.
	for _, plugin := range servedPlugins(t) {
		if strings.Contains(plugin.Path, "plugins/spt/") {
			t.Errorf("%q is excluded from sync and reached the list anyway", plugin.Path)
		}
	}
}

func TestAnArchiveIsStagedAndOnlyInstalledWhenAsked(t *testing.T) {
	key := uploadKey(t)
	held := api(t)

	archive := modArchive(t, map[string]string{
		"BepInEx/plugins/E2EUpload/E2EUpload.dll": pluginFixture,
	})

	raw, err := held.Upload(context.Background(), archive, key)
	if err != nil {
		t.Fatalf("uploading: %v", err)
	}

	var plan struct {
		Id    string `json:"Id"`
		Files []struct {
			Path string `json:"Path"`
		} `json:"Files"`
	}

	if err := json.Unmarshal(raw, &plan); err != nil {
		t.Fatalf("reading the plan: %v", err)
	}

	if plan.Id == "" {
		t.Fatal("a staged archive has an id to answer about")
	}

	if len(plan.Files) != 1 || plan.Files[0].Path != "BepInEx/plugins/E2EUpload/E2EUpload.dll" {
		t.Fatalf("got %+v, want the one file the archive holds", plan.Files)
	}

	// Staged is not installed: nothing is written until the admin has read what it would do.
	landed := filepath.Join("server", "BepInEx", "plugins", "E2EUpload", "E2EUpload.dll")
	if _, err := os.Stat(landed); err == nil {
		t.Fatal("staging wrote the file before anyone agreed to it")
	}

	if _, err := held.Apply(context.Background(), plan.Id, key); err != nil {
		t.Fatalf("installing: %v", err)
	}

	t.Cleanup(func() {
		_ = os.RemoveAll(filepath.Join("server", "BepInEx", "plugins", "E2EUpload"))
	})

	if _, err := os.Stat(landed); err != nil {
		t.Fatalf("installing did not write the file: %v", err)
	}
}

func TestADiscardedArchiveInstallsNothing(t *testing.T) {
	key := uploadKey(t)
	held := api(t)

	archive := modArchive(t, map[string]string{
		"BepInEx/plugins/E2EDiscard/E2EDiscard.dll": pluginFixture,
	})

	raw, err := held.Upload(context.Background(), archive, key)
	if err != nil {
		t.Fatalf("uploading: %v", err)
	}

	var plan struct {
		Id string `json:"Id"`
	}

	if err := json.Unmarshal(raw, &plan); err != nil {
		t.Fatal(err)
	}

	if err := held.Discard(context.Background(), plan.Id, key); err != nil {
		t.Fatalf("discarding: %v", err)
	}

	if _, err := os.Stat(filepath.Join("server", "BepInEx", "plugins", "E2EDiscard")); err == nil {
		t.Error("a discarded archive wrote something anyway")
	}
}

func TestAnUploadWithoutTheServersKeyIsRefused(t *testing.T) {
	archive := modArchive(t, map[string]string{
		"BepInEx/plugins/E2ENoKey/E2ENoKey.dll": pluginFixture,
	})

	if _, err := api(t).Upload(context.Background(), archive, "not-the-key"); err == nil {
		t.Fatal("an archive went up without the key")
	}

	if _, err := os.Stat(filepath.Join("server", "BepInEx", "plugins", "E2ENoKey")); err == nil {
		t.Error("a refused upload wrote something anyway")
	}
}

func TestAnArchiveForSomewhereElseIsRefusedWhole(t *testing.T) {
	// Nothing in it lands, whatever else it holds. Checked here before a byte is sent, and again by
	// the server — this pins that the two agree on where an archive is allowed to write.
	roots, err := api(t).UploadRoots(context.Background())
	if err != nil {
		t.Fatalf("asking where an archive may write: %v", err)
	}

	archive := modArchive(t, map[string]string{
		"EscapeFromTarkov.exe": pluginFixture,
	})

	refused, complete, err := compat.CheckPaths(archive, roots, false)
	if err != nil || !complete {
		t.Fatalf("checking the layout: %v (complete %v)", err, complete)
	}

	if len(refused) == 0 {
		t.Fatal("an archive reaching the game executable was not refused")
	}

	if _, err := api(t).Upload(context.Background(), archive, uploadKey(t)); err == nil {
		t.Error("the server took an archive this client would not have sent")
	}
}

func TestWhatTheClientReadsBeforeUploadingIsWhatTheServerRuns(t *testing.T) {
	// The local check exists so a large archive is not spent finding out. It is only worth anything
	// if it judges against the SPT the server actually runs.
	spt, err := api(t).SptVersion(context.Background())
	if err != nil || strings.TrimSpace(spt) == "" {
		t.Fatalf("the server would not say what SPT it runs: %v", err)
	}

	archive := modArchive(t, map[string]string{
		"BepInEx/plugins/E2ERead/E2ERead.dll": pluginFixture,
	})

	found, err := compat.Inspect(archive, spt, nil)
	if err != nil {
		t.Fatalf("reading the archive: %v", err)
	}

	if !found.Complete || !found.Judged {
		t.Fatalf("the archive was read through and judged: %+v", found)
	}

	if len(found.Provides) != 1 || found.Provides[0].GUID != "flir.enemymarkers" {
		t.Errorf("got %+v, want the plugin the archive installs", found.Provides)
	}

	// It asks only for com.SPT.core, which is filtered out: a client has SPT's own modules from its
	// own install, and whether this server is new enough is what Incompatible answers.
	if len(found.Requires) != 0 {
		t.Errorf("got %+v, want nothing left to ask for", found.Requires)
	}

	if len(found.Incompatible) != 0 {
		t.Errorf("got %+v, want nothing — the fixture runs on this SPT", found.Incompatible)
	}
}

func TestAnInstalledPluginBecomesOneTheServerSaysItServes(t *testing.T) {
	// The round trip the window depends on: install a mod, and the plugin it holds is what the next
	// archive's dependency on it would be satisfied by.
	key := uploadKey(t)
	held := api(t)

	before := servedPlugins(t)

	archive := modArchive(t, map[string]string{
		"BepInEx/plugins/E2ERoundTrip/E2ERoundTrip.dll": pluginFixture,
	})

	raw, err := held.Upload(context.Background(), archive, key)
	if err != nil {
		t.Fatalf("uploading: %v", err)
	}

	var plan struct {
		Id string `json:"Id"`
	}

	if err := json.Unmarshal(raw, &plan); err != nil {
		t.Fatal(err)
	}

	if _, err := held.Apply(context.Background(), plan.Id, key); err != nil {
		t.Fatalf("installing: %v", err)
	}

	t.Cleanup(func() {
		_ = os.RemoveAll(filepath.Join("server", "BepInEx", "plugins", "E2ERoundTrip"))
	})

	var landed *servedPlugin

	for _, plugin := range servedPlugins(t) {
		if plugin.Path == "BepInEx/plugins/E2ERoundTrip/E2ERoundTrip.dll" {
			landed = &plugin

			break
		}
	}

	if landed == nil {
		t.Fatalf("what was installed is not what the server says it serves: %+v", servedPlugins(t))
	}

	if landed.Guid != "flir.enemymarkers" || landed.Version != "1.4.0" {
		t.Errorf("got %+v, want the plugin as the game would read it", landed)
	}

	if len(servedPlugins(t)) != len(before)+1 {
		t.Errorf("installing one plugin changed the list by more than one")
	}
}
