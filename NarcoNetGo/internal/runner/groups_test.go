package runner

import (
	"context"
	"crypto/sha256"
	"encoding/hex"
	"encoding/json"
	"net/http"
	"net/http/httptest"
	"net/url"
	"os"
	"path/filepath"
	"strings"
	"testing"

	"gitlab.com/flir063-spt/narconet/narconetgo/internal/apply"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/gameroot"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/syncplan"
)

const (
	adminID    = "66f0123456789abcdef01234"
	formerID   = "66f0123456789abcdef05678"
	adminTool  = "BepInEx/plugins/AdminTool/Tool.dll"
	everyones  = "BepInEx/plugins/Common.dll"
	firstTime  = "BepInEx/plugins/Sain/preset.json"
	serverName = "11111111-1111-1111-1111-111111111111"
)

// groupServer serves one group mod to one player, and a first-time file to all of them.
func groupServer(t *testing.T) *httptest.Server {
	t.Helper()

	server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		player := ""
		if cookie, err := r.Cookie("PHPSESSID"); err == nil {
			player = cookie.Value
		}

		w.Header().Set("narconet-server-id", serverName)
		w.Header().Set("narconet-player", "unknown")
		if player != "" {
			w.Header().Set("narconet-player", "known")
		}

		if player == adminID {
			w.Header().Set("narconet-profile-applied", "admin")
		}

		hash := func(content string) string {
			sum := sha256.Sum256([]byte(content))
			return hex.EncodeToString(sum[:])
		}

		var answer any
		switch path := r.URL.Path; {
		case path == "/narconet/version":
			answer = Version
		case path == "/narconet/syncpaths":
			answer = []map[string]any{{"Path": "BepInEx/plugins", "Name": "Plugins", "Enabled": true}}
		case path == "/narconet/exclusions":
			answer = []string{}
		case path == "/narconet/hashes":
			files := map[string]any{
				everyones: map[string]any{"Hash": hash(everyones), "Directory": false},
				firstTime: map[string]any{"Hash": hash(firstTime), "Directory": false, "Once": 1},
			}
			if player == adminID {
				files[adminTool] = map[string]any{"Hash": hash(adminTool), "Directory": false, "Group": true}
			}

			answer = map[string]any{"BepInEx/plugins": files}
		default:
			file, _ := url.PathUnescape(strings.TrimPrefix(r.URL.EscapedPath(), "/narconet/fetch/"))
			if file == adminTool && player != adminID {
				http.Error(w, "not yours", http.StatusForbidden)
				return
			}

			_, _ = w.Write([]byte(file))
			return
		}

		_ = json.NewEncoder(w).Encode(answer)
	}))
	t.Cleanup(server.Close)

	return server
}

type quietReporter struct{ t *testing.T }

func (quietReporter) Heading(string)             {}
func (quietReporter) Headingf(string, ...any)    {}
func (quietReporter) Detail(string)              {}
func (quietReporter) Detailf(string, ...any)     {}
func (quietReporter) Fact(string, string)        {}
func (r quietReporter) Warn(message string)      { r.t.Log("warning:", message) }
func (r quietReporter) Warnf(f string, a ...any) { r.t.Logf("warning: "+f, a...) }
func (quietReporter) Profile(string, string)     {}
func (quietReporter) Plan(syncplan.Plan, bool)   {}
func (quietReporter) List([]string)              {}
func (quietReporter) Progress(apply.Progress)    {}
func (quietReporter) Result(result apply.Result) {}

type cannotAsk struct{}

func (cannotAsk) ChooseServer(_ context.Context, err *gameroot.AmbiguousServerError) (gameroot.Server, error) {
	return gameroot.Server{}, err
}

func syncAs(t *testing.T, server, root, player string) {
	t.Helper()

	previous := Version
	Version = "2.1.0"
	defer func() { Version = previous }()

	keep := false
	options := Options{Server: server, GameDir: root, Player: player, Concurrency: 2, DeleteRemoved: &keep, Force: true}
	if err := Run(t.Context(), options, quietReporter{t}, cannotAsk{}, Always{}); err != nil {
		t.Fatal(err)
	}
}

func holds(root, file string) bool {
	_, err := os.Stat(filepath.Join(root, filepath.FromSlash(file)))
	return err == nil
}

func TestAnAdminsModsComeAndGoWithTheGroup(t *testing.T) {
	server, root := groupServer(t), t.TempDir()

	syncAs(t, server.URL, root, adminID)
	if !holds(root, adminTool) || !holds(root, everyones) {
		t.Fatal("an admin should have been given both files")
	}

	// Removals are switched off here, which is about files the server dropped, not about access.
	syncAs(t, server.URL, root, formerID)
	if holds(root, adminTool) {
		t.Error("someone who is no longer an admin should not keep the mod")
	}

	if !holds(root, everyones) {
		t.Error("the mod everyone has should have stayed")
	}
}

func TestWithoutAPlayerNothingOfAGroupIsRemoved(t *testing.T) {
	server, root := groupServer(t), t.TempDir()
	syncAs(t, server.URL, root, adminID)

	syncAs(t, server.URL, root, "")

	if !holds(root, adminTool) {
		t.Error("the server could not know who this was, so nothing says the player left the group")
	}
}

func TestADeletedFirstTimeFileDoesNotComeBack(t *testing.T) {
	server, root := groupServer(t), t.TempDir()
	preset := filepath.Join(root, filepath.FromSlash(firstTime))

	// There from before NarcoNet, so nothing needs fetching for it and it still has to be noted.
	for _, file := range []string{firstTime, everyones} {
		path := filepath.Join(root, filepath.FromSlash(file))
		if err := os.MkdirAll(filepath.Dir(path), 0o755); err != nil {
			t.Fatal(err)
		}

		if err := os.WriteFile(path, []byte(file), 0o644); err != nil {
			t.Fatal(err)
		}
	}

	syncAs(t, server.URL, root, formerID)

	if err := os.Remove(preset); err != nil {
		t.Fatal(err)
	}

	syncAs(t, server.URL, root, formerID)

	if holds(root, firstTime) {
		t.Error("the player deleted it, so it should have stayed deleted")
	}
}
