package runner

import (
	"net/http"
	"net/http/httptest"
	"net/http/httputil"
	"net/url"
	"os"
	"path/filepath"
	"strings"
	"testing"
)

const sentRules = `{"format":1,"settings":[{"file":"a.cfg","section":"S","key":"K","value":"1","rule":"locked","round":1,"menu":"greyed"}],"files":[],"takesOver":null}`

// settingsServer is the group server that also answers about settings.
func settingsServer(t *testing.T, answer http.HandlerFunc) *httptest.Server {
	t.Helper()

	target, err := url.Parse(groupServer(t).URL)
	if err != nil {
		t.Fatal(err)
	}

	proxy := httputil.NewSingleHostReverseProxy(target)
	server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if r.URL.Path == "/narconet/settings" {
			answer(w, r)
			return
		}

		proxy.ServeHTTP(w, r)
	}))
	t.Cleanup(server.Close)

	return server
}

func sends(state, body string) http.HandlerFunc {
	return func(w http.ResponseWriter, _ *http.Request) {
		w.Header().Set("narconet-settings", state)
		w.Header().Set("Content-Type", "application/json")
		_, _ = w.Write([]byte(body))
	}
}

func storedSettings(t *testing.T, root string) string {
	t.Helper()

	contents, err := os.ReadFile(filepath.Join(root, "NarcoNet_Data", "Settings.json"))
	if err != nil && !os.IsNotExist(err) {
		t.Fatal(err)
	}

	return string(contents)
}

func TestStoresTheRulesForThePatcher(t *testing.T) {
	server, root := settingsServer(t, sends("known", sentRules)), t.TempDir()

	syncAs(t, server.URL, root, adminID)

	stored := storedSettings(t, root)
	for _, part := range []string{serverName, adminID, strings.ToLower(server.URL), `"a.cfg"`} {
		if !strings.Contains(stored, part) {
			t.Errorf("%s is missing in %s", part, stored)
		}
	}

	if holds(root, "BepInEx/config/a.cfg") {
		t.Error("the patcher applies the rules, not this client")
	}
}

func TestUnknownKeepsTheOldRules(t *testing.T) {
	answer := sends("known", sentRules)
	server, root := settingsServer(t, func(w http.ResponseWriter, r *http.Request) { answer(w, r) }), t.TempDir()
	syncAs(t, server.URL, root, adminID)
	before := storedSettings(t, root)

	for name, other := range map[string]http.HandlerFunc{
		"unknown":        sends("unknown", `{"format":1,"settings":[],"files":[]}`),
		"another format": sends("known", `{"format":2,"settings":[],"files":[]}`),
		"no JSON":        sends("known", `<html>`),
		"an error":       func(w http.ResponseWriter, _ *http.Request) { http.Error(w, "broken", http.StatusInternalServerError) },
	} {
		answer = other
		syncAs(t, server.URL, root, adminID)

		if storedSettings(t, root) != before {
			t.Errorf("%s should have left the rules alone", name)
		}
	}
}

func TestAnOlderServerIsNoError(t *testing.T) {
	server, root := settingsServer(t, http.NotFound), t.TempDir()

	syncAs(t, server.URL, root, adminID)

	if storedSettings(t, root) != "" {
		t.Error("nothing was sent, so nothing should be stored")
	}

	if !holds(root, adminTool) {
		t.Error("the rest of the sync should have gone on")
	}
}

func TestWithoutAPlayerNothingIsAsked(t *testing.T) {
	asked := false
	server, root := settingsServer(t, func(w http.ResponseWriter, r *http.Request) {
		asked = true
		http.NotFound(w, r)
	}), t.TempDir()

	syncAs(t, server.URL, root, "")

	if asked {
		t.Error("the rules are per player, so there is nothing to ask for")
	}
}

func TestADryRunStoresNothing(t *testing.T) {
	server, root := settingsServer(t, sends("known", sentRules)), t.TempDir()
	previous := Version
	Version = "2.2.0"
	defer func() { Version = previous }()

	options := Options{Server: server.URL, GameDir: root, Player: adminID, Concurrency: 2, Force: true, DryRun: true}
	if err := Run(t.Context(), options, quietReporter{t}, cannotAsk{}, Always{}); err != nil {
		t.Fatal(err)
	}

	if storedSettings(t, root) != "" {
		t.Error("a dry run changes nothing")
	}
}

// The owner's first rule for a file takes it out of the listing. Saved while a player is syncing, that
// must not look like a file the server dropped.
func TestARuleAddedDuringTheSyncDeletesNothing(t *testing.T) {
	const ruled = "BepInEx/plugins/Mod/mod.cfg"

	target, err := url.Parse(groupServer(t).URL)
	if err != nil {
		t.Fatal(err)
	}

	proxy, asked := httputil.NewSingleHostReverseProxy(target), 0
	server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if r.URL.Path != "/narconet/exclusions" {
			proxy.ServeHTTP(w, r)
			return
		}

		asked++
		w.Header().Set("narconet-server-id", serverName)
		w.Header().Set("narconet-player", "known")
		if asked == 1 {
			_, _ = w.Write([]byte(`[]`))
			return
		}

		_, _ = w.Write([]byte(`["` + ruled + `"]`))
	}))
	t.Cleanup(server.Close)

	root := t.TempDir()
	path := filepath.Join(root, filepath.FromSlash(ruled))
	if err := os.MkdirAll(filepath.Dir(path), 0o755); err != nil {
		t.Fatal(err)
	}

	if err := os.WriteFile(path, []byte("Mine = true"), 0o644); err != nil {
		t.Fatal(err)
	}

	previous := Version
	Version = "2.2.0"
	defer func() { Version = previous }()

	remove := true
	options := Options{Server: server.URL, GameDir: root, Player: formerID, Concurrency: 2, DeleteRemoved: &remove, Force: true}
	if err := Run(t.Context(), options, quietReporter{t}, cannotAsk{}, Always{}); err != nil {
		t.Fatal(err)
	}

	if !holds(root, everyones) {
		t.Error("the rest should have synced")
	}

	if !holds(root, ruled) {
		t.Error("the player's settings file was deleted")
	}
}
