//go:build e2e

package e2e

import (
	"crypto/tls"
	"encoding/json"
	"io"
	"net/http"
	"strings"
	"testing"
	"time"
)

// The server directory is 'SPT_Runtime' on Windows and 'spt' under the official Docker image, which
// is what these tests run against. Everything crossing HTTP must say 'SPT_Runtime' regardless, so a
// Windows client resolves it against its own install.
//
// The scenario tests cover what the client ends up holding; these look at the wire itself, because
// a leaked 'spt/' would still put files somewhere and only a path comparison catches it.

const serverModsPath = "SPT_Runtime/user/mods"

func httpClient() *http.Client {
	return &http.Client{
		Timeout:   30 * time.Second,
		Transport: &http.Transport{TLSClientConfig: &tls.Config{InsecureSkipVerify: true}},
	}
}

func get(t *testing.T, path string) (int, string) {
	t.Helper()

	request, err := http.NewRequestWithContext(t.Context(), http.MethodGet, serverURL+path, nil)
	if err != nil {
		t.Fatalf("GET %s: %v", path, err)
	}

	response, err := httpClient().Do(request)
	if err != nil {
		t.Fatalf("GET %s: %v", path, err)
	}
	defer func() { _ = response.Body.Close() }()

	body, err := io.ReadAll(response.Body)
	if err != nil {
		t.Fatalf("reading GET %s: %v", path, err)
	}

	return response.StatusCode, string(body)
}

func getJSON(t *testing.T, path string, into any) {
	t.Helper()

	status, body := get(t, path)
	if status != http.StatusOK {
		t.Fatalf("GET %s answered %d: %s", path, status, body)
	}

	if err := json.Unmarshal([]byte(body), into); err != nil {
		t.Fatalf("decoding GET %s: %v\n%s", path, err, body)
	}
}

func TestServerModsAreAdvertisedUnderTheCanonicalName(t *testing.T) {
	var syncPaths []struct {
		Name string `json:"name"`
		Path string `json:"path"`
	}

	getJSON(t, "/narconet/syncpaths", &syncPaths)

	var found bool

	for _, syncPath := range syncPaths {
		if strings.HasPrefix(strings.ToLower(syncPath.Path), "spt/") {
			t.Errorf("sync path %q leaks the server's on-disk directory name", syncPath.Path)
		}

		if syncPath.Path == serverModsPath {
			found = true
		}
	}

	if !found {
		t.Errorf("the server should advertise %q, got %+v", serverModsPath, syncPaths)
	}
}

func TestHashesForServerModsUseCanonicalPaths(t *testing.T) {
	// The round trip that did nothing at all before the alias: the config says SPT_Runtime, the
	// files live in /opt/spt, and the server used to resolve the former and find nothing.
	var hashes map[string]map[string]struct {
		Hash      string `json:"hash"`
		Directory bool   `json:"directory"`
	}

	getJSON(t, "/narconet/hashes", &hashes)

	files, ok := hashes[serverModsPath]
	if !ok {
		t.Fatalf("no hashes reported under %q, got keys %v", serverModsPath, keysOf(hashes))
	}

	if len(files) == 0 {
		t.Fatalf("%q reported no entries — the server read nothing from its own mods directory", serverModsPath)
	}

	for name := range files {
		if !strings.HasPrefix(name, serverModsPath+"/") {
			t.Errorf("entry %q is not under the canonical sync path", name)
		}

		if strings.HasPrefix(strings.ToLower(name), "spt/") {
			t.Errorf("entry %q leaks the server's on-disk directory name", name)
		}
	}

	if _, ok := files[serverModsPath+"/ServerOnlyMod/Server.dll"]; !ok {
		t.Errorf("expected ServerOnlyMod/Server.dll, got %v", keysOf(files))
	}
}

func TestServerSideExclusionsHoldUnderTheAlias(t *testing.T) {
	// Written canonically in the config and matched against files living under the container's
	// 'spt/'. If the conversion is skipped these patterns match nothing and the files are advertised
	// — which is how a headless ends up with a mod that crashes it.
	//
	// Asserted on file entries only. An excluded directory whose contents are all excluded still
	// appears as a directory marker, so clients do not read it as a removal; that is long-standing
	// behaviour and independent of the alias (BepInEx/plugins/sptushonka does the same). What must never
	// appear is a file.
	var hashes map[string]map[string]struct {
		Hash      string `json:"hash"`
		Directory bool   `json:"directory"`
	}

	getJSON(t, "/narconet/hashes", &hashes)

	files := hashes[serverModsPath]

	for _, excluded := range []string{
		serverModsPath + "/ServerOnlyMod/state/session.json",
		serverModsPath + "/ServerOnlyMod/run.log",
	} {
		if _, ok := files[excluded]; ok {
			t.Errorf("%q is excluded server-side and must not be advertised", excluded)
		}
	}

	for name, entry := range files {
		if entry.Directory {
			continue
		}

		switch {
		case strings.Contains(name, "/state/"):
			t.Errorf("file %q is under an excluded directory", name)
		case strings.HasSuffix(name, ".log"):
			t.Errorf("file %q is excluded by **/*.log", name)
		case strings.Contains(name, "NarcoNet-Server"):
			t.Errorf("file %q is in the mod's own folder, which the config excludes", name)
		}
	}
}

// fetch asks for a file the way the generated client does: real separators, not %2F.
func fetch(t *testing.T, path string) (int, string) {
	t.Helper()

	return get(t, "/narconet/fetch/"+path)
}

func TestACanonicalFetchServesTheAliasedFile(t *testing.T) {
	status, body := fetch(t, serverModsPath+"/ServerOnlyMod/Server.dll")
	if status != http.StatusOK {
		t.Fatalf("fetching the canonical path answered %d: %s", status, body)
	}

	if body != "server-only v1" {
		t.Errorf("fetched %q, want the contents of /opt/spt/user/mods/ServerOnlyMod/Server.dll", body)
	}
}

func TestTheOnDiskSpellingIsRefused(t *testing.T) {
	// One spelling only. 'spt/...' is not rewritten on the way in, so without an explicit refusal
	// it would resolve inside the sync path root and hand out the same file under a second name.
	status, _ := fetch(t, "spt/user/mods/ServerOnlyMod/Server.dll")
	if status == http.StatusOK {
		t.Error("the server's on-disk directory name must not address a file")
	}

	// Nothing under the aliased directory is addressable that way, excluded or not.
	if status, _ := fetch(t, "spt/user/mods/ServerOnlyMod/state/session.json"); status == http.StatusOK {
		t.Error("the on-disk spelling must not address anything")
	}
}

func TestAFileOutsideEverySyncPathIsRefused(t *testing.T) {
	// The containment check, through the alias: user/profiles is under the server directory but not
	// under any sync path.
	for _, path := range []string{
		"SPT_Runtime/user/profiles/anything.json",
		"SPT_Runtime/user/certs/server.key",
	} {
		if status, _ := fetch(t, path); status == http.StatusOK {
			t.Errorf("%q is outside every sync path and must be refused", path)
		}
	}
}

func TestAnExcludedFileIsRefusedByName(t *testing.T) {
	// Nobody signs in to fetch, so leaving a file off the listing is not enough to hold it back.
	// Matched through the alias, where a pattern that quietly stops matching hands the file out.
	for _, path := range []string{
		serverModsPath + "/ServerOnlyMod/state/session.json",
		serverModsPath + "/ServerOnlyMod/run.log",
		serverModsPath + "/NarcoNet-Server/config.yaml",
		serverModsPath + "/NarcoNet-Server/data/upload-key.txt",
		serverModsPath + "/fika-server/assets/configs/fika.jsonc",
	} {
		if status, _ := fetch(t, path); status != http.StatusBadRequest {
			t.Errorf("fetching the excluded %q answered %d, want 400", path, status)
		}
	}
}

func TestAnExcludedDirectoryDoesNotDeleteWhatTheClientAlreadyHas(t *testing.T) {
	// An excluded directory whose contents are all excluded is still advertised as a directory
	// marker with no files under it. Removals are "local files the server does not have", so if the
	// client scanned its own copy of that directory it would see every file there as removed.
	//
	// It does not, because the server's exclusions are applied to the local scan as well: an
	// excluded path is invisible on both sides, so it can never become a removal. This is the test
	// that says so out loud, because the failure would be silent destruction.
	game := newInstall(t)

	kept := map[string]string{
		// Under a directory the server config excludes outright.
		"SPT_Runtime/user/mods/NarcoNet-Server/config.yaml": "the admin's own server-side config",
		// Under an excluded subdirectory of a mod the server does sync.
		"SPT_Runtime/user/mods/ServerOnlyMod/state/local.json": "local state",
		// Excluded by **/*.log.
		"SPT_Runtime/user/mods/ServerOnlyMod/own.log": "local log",
	}

	for path, contents := range kept {
		game.write(path, contents)
	}

	game.run()

	for path, contents := range kept {
		if !game.exists(path) {
			t.Errorf("%q is excluded server-side and must not be deleted", path)

			continue
		}

		if got := game.read(path); got != contents {
			t.Errorf("%q was overwritten: got %q", path, got)
		}
	}

	// And the files the server does advertise still arrived, so nothing was skipped wholesale.
	if !game.exists("SPT_Runtime/user/mods/ServerOnlyMod/Server.dll") {
		t.Error("the rest of the sync path should still have synced")
	}
}

func TestTraversalOutOfTheServerModsPathIsRefused(t *testing.T) {
	// The sync path is under the aliased directory, so a traversal attempt is resolved after the
	// mapping. It must still be contained.
	for _, path := range []string{
		serverModsPath + "/../profiles/",
		serverModsPath + "/../../../etc/passwd",
	} {
		if status, _ := fetch(t, path); status == http.StatusOK {
			t.Errorf("%q escapes the sync path and must be refused", path)
		}
	}
}

func keysOf[V any](m map[string]V) []string {
	names := make([]string, 0, len(m))
	for name := range m {
		names = append(names, name)
	}

	return names
}
