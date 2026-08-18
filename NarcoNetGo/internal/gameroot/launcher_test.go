package gameroot_test

import (
	"errors"
	"os"
	"path/filepath"
	"strings"
	"testing"

	"gitlab.com/flir063-spt/narconet/narconetgo/internal/gameroot"
)

// The shapes here come from SPTushonka.Core/Configuration: LauncherSettings, Server and
// PreferredProfile. The built-in local server is not persisted — ConfigHelper.GetServers prepends
// it from code — so a settings file listing nothing still offers one server.

func installWith(t *testing.T, settings string) gameroot.Install {
	t.Helper()

	root := t.TempDir()
	if settings != "" {
		path := filepath.Join(root, filepath.FromSlash(gameroot.LauncherConfig))
		if err := os.MkdirAll(filepath.Dir(path), 0o755); err != nil {
			t.Fatalf("creating the launcher directory: %v", err)
		}

		if err := os.WriteFile(path, []byte(settings), 0o644); err != nil {
			t.Fatalf("writing the launcher settings: %v", err)
		}
	}

	return gameroot.Install{Root: root}
}

func TestTheBuiltInServerIsOfferedEvenThoughItIsNeverWritten(t *testing.T) {
	install := installWith(t, `{"Servers": []}`)

	server, err := install.SelectServer("")
	if err != nil {
		t.Fatalf("selecting a server: %v", err)
	}

	if server.ServerID != gameroot.LocalServerID {
		t.Errorf("got %+v, want the built-in local server", server)
	}

	if server.URL() != "https://127.0.0.1:6969" {
		t.Errorf("got URL %q; the launcher stores a bare host:port and always launches against https",
			server.URL())
	}
}

func TestNoLauncherSettingsStillOffersTheBuiltInServer(t *testing.T) {
	// The launcher writes the file on first run, so its absence means it has never been started.
	server, err := installWith(t, "").SelectServer("")
	if err != nil {
		t.Fatalf("selecting a server: %v", err)
	}

	if server.ServerID != gameroot.LocalServerID {
		t.Errorf("got %+v, want the built-in local server", server)
	}
}

func TestASingleAddedServerIsUnambiguousOnlyWithTheBuiltInOne(t *testing.T) {
	install := installWith(t, `{
	  "Servers": [{"Name": "Friends", "IpAddress": "10.0.0.5:6969", "ServerId": "abc"}]
	}`)

	// Two servers now exist — the built-in one and the added one — and nothing says which.
	_, err := install.SelectServer("")
	if !errors.Is(err, gameroot.ErrAmbiguousServer) {
		t.Fatalf("expected an ambiguity error, got %v", err)
	}

	if !strings.Contains(err.Error(), "Friends (10.0.0.5:6969)") {
		t.Errorf("the error should list what is configured, got: %v", err)
	}
}

func TestTheLastServerPlayedOnIsThedefault(t *testing.T) {
	install := installWith(t, `{
	  "Servers": [
	    {"Name": "Friends", "IpAddress": "10.0.0.5:6969", "ServerId": "abc"},
	    {"Name": "Public", "IpAddress": "example.test:6970", "ServerId": "def"}
	  ],
	  "PreferredProfile": {"ServerId": "def", "ProfileId": "someprofile"}
	}`)

	server, err := install.SelectServer("")
	if err != nil {
		t.Fatalf("selecting a server: %v", err)
	}

	if server.URL() != "https://example.test:6970" {
		t.Errorf("got %q, want the server the launcher last used", server.URL())
	}
}

func TestAPreferredServerThatWasDeletedFallsBackToAsking(t *testing.T) {
	install := installWith(t, `{
	  "Servers": [{"Name": "Friends", "IpAddress": "10.0.0.5:6969", "ServerId": "abc"}],
	  "PreferredProfile": {"ServerId": "gone", "ProfileId": "someprofile"}
	}`)

	if _, err := install.SelectServer(""); !errors.Is(err, gameroot.ErrAmbiguousServer) {
		t.Fatalf("expected an ambiguity error rather than a guess, got %v", err)
	}
}

func TestAServerCanBeChosenByNameOrId(t *testing.T) {
	install := installWith(t, `{
	  "Servers": [
	    {"Name": "Friends", "IpAddress": "10.0.0.5:6969", "ServerId": "abc"},
	    {"Name": "Public", "IpAddress": "example.test:6970", "ServerId": "def"}
	  ]
	}`)

	byName, err := install.SelectServer("friends")
	if err != nil {
		t.Fatalf("selecting by name: %v", err)
	}

	if byName.ServerID != "abc" {
		t.Errorf("got %+v, want the server named Friends", byName)
	}

	byID, err := install.SelectServer("def")
	if err != nil {
		t.Fatalf("selecting by id: %v", err)
	}

	if byID.ServerID != "def" {
		t.Errorf("got %+v, want the server with id def", byID)
	}
}

func TestAnUnknownNameListsWhatIsAvailable(t *testing.T) {
	install := installWith(t, `{
	  "Servers": [{"Name": "Friends", "IpAddress": "10.0.0.5:6969", "ServerId": "abc"}]
	}`)

	_, err := install.SelectServer("nonesuch")
	if err == nil {
		t.Fatal("expected an error naming what is configured")
	}

	if !strings.Contains(err.Error(), "Friends") || !strings.Contains(err.Error(), "Local Server") {
		t.Errorf("the error should list every server, got: %v", err)
	}
}

func TestAPersistedBuiltInServerIsNotOfferedTwice(t *testing.T) {
	// Settings written by earlier builds persisted it; ConfigHelper drops it on load.
	install := installWith(t, `{
	  "Servers": [{"Name": "Local Server", "IpAddress": "127.0.0.1:6969", "ServerId": "1721162719"}]
	}`)

	servers, err := install.Servers()
	if err != nil {
		t.Fatalf("listing servers: %v", err)
	}

	if len(servers) != 1 {
		t.Errorf("got %d servers, want the built-in one only: %+v", len(servers), servers)
	}
}

func TestUnreadableSettingsAreReportedRatherThanIgnored(t *testing.T) {
	if _, err := installWith(t, "{ not json").SelectServer(""); err == nil {
		t.Fatal("a settings file that will not parse must be an error, not a silent default")
	}
}
