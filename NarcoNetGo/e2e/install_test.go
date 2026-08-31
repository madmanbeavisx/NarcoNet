//go:build e2e

package e2e

import (
	"os"
	"os/exec"
	"path/filepath"
	"sort"
	"strings"
	"testing"
)

// install is a throwaway game root the client runs against.
type install struct {
	t    *testing.T
	Root string

	// client is the binary this install runs. The suite's own build unless a test picks another,
	// which is how a version the server treats differently gets exercised.
	client string
}

// newInstall builds the minimum that makes a directory look like a game install: BepInEx, and
// launcher settings offering the test server.
//
// Shaped as SPTushonka.Core writes them — a Servers list of bare host:port entries plus the server
// last launched with. The built-in local server is not listed because the launcher owns it in code,
// so the test server is an added one and PreferredProfile is what picks it.
func newInstall(t *testing.T) *install {
	t.Helper()

	root := t.TempDir()
	game := &install{t: t, Root: root, client: binary}

	game.mkdir("BepInEx/plugins")
	game.write("SPT_Runtime/user/Launcher/LauncherSettings.json", `{
	  "Servers": [{"Name": "E2E", "IpAddress": "`+serverAddress+`", "ServerId": "e2e"}],
	  "PreferredProfile": {"ServerId": "e2e", "ProfileId": "e2eprofile"},
	  "GamePath": "`+root+`"
	}`)

	return game
}

func (i *install) path(relative string) string {
	return filepath.Join(i.Root, filepath.FromSlash(relative))
}

// makeHeadless installs the Fika plugin that makes this a raid host, which is what the client reads
// to know it must sync as one.
func (i *install) makeHeadless() {
	i.t.Helper()

	i.write("BepInEx/plugins/Fika/Fika.Headless.dll", "raid host")
}

func (i *install) mkdir(relative string) {
	i.t.Helper()

	if err := os.MkdirAll(i.path(relative), 0o755); err != nil {
		i.t.Fatalf("creating %s: %v", relative, err)
	}
}

func (i *install) write(relative, contents string) {
	i.t.Helper()

	if err := writeFile(i.path(relative), contents); err != nil {
		i.t.Fatalf("writing %s: %v", relative, err)
	}
}

func (i *install) read(relative string) string {
	i.t.Helper()

	contents, err := os.ReadFile(i.path(relative))
	if err != nil {
		i.t.Fatalf("reading %s: %v", relative, err)
	}

	return string(contents)
}

func (i *install) exists(relative string) bool {
	_, err := os.Stat(i.path(relative))

	return err == nil
}

// clientConfig writes the in-game plugin's settings file, which the client reads for the player's
// choices.
func (i *install) clientConfig(body string) {
	i.t.Helper()

	i.write("BepInEx/config/com.madmanbeavis.narconet.cfg", body)
}

// localExclusions writes NarcoNet_Data/Exclusions.json.
func (i *install) localExclusions(patterns ...string) {
	i.t.Helper()

	quoted := make([]string, 0, len(patterns))
	for _, pattern := range patterns {
		quoted = append(quoted, `"`+pattern+`"`)
	}

	i.write("NarcoNet_Data/Exclusions.json", "["+strings.Join(quoted, ",")+"]")
}

// files lists every file under the install, excluding the scaffolding every test creates.
func (i *install) files() []string {
	i.t.Helper()

	var found []string

	err := filepath.WalkDir(i.Root, func(path string, entry os.DirEntry, err error) error {
		if err != nil {
			return err
		}

		if entry.IsDir() {
			return nil
		}

		relative, err := filepath.Rel(i.Root, path)
		if err != nil {
			return err
		}

		// Only the launcher settings are scaffolding. The rest of SPT_Runtime/ is in scope: server
		// mods sync there, and the client writing them under the canonical name is what proves the
		// server's aliased 'spt/' directory never reached it.
		slashed := filepath.ToSlash(relative)
		if strings.HasPrefix(slashed, "SPT_Runtime/user/Launcher/") || strings.HasPrefix(slashed, "NarcoNet_Data/") ||
			strings.HasPrefix(slashed, "BepInEx/config/") {
			return nil
		}

		found = append(found, slashed)

		return nil
	})
	if err != nil {
		i.t.Fatalf("walking the install: %v", err)
	}

	sort.Strings(found)

	return found
}

// run executes the real client against this install and returns its combined output.
func (i *install) run(arguments ...string) string {
	i.t.Helper()

	output, err := i.tryRun(arguments...)
	if err != nil {
		i.t.Fatalf("narconetsync %v failed: %v\n%s", arguments, err, output)
	}

	return output
}

// tryRun is run for the cases that expect a failure.
func (i *install) tryRun(arguments ...string) (string, error) {
	i.t.Helper()

	return i.runWithEnv(nil, arguments...)
}

// runWithEnv is the route a headless takes: no flags, everything through the environment.
func (i *install) runWithEnv(environment []string, arguments ...string) (string, error) {
	i.t.Helper()

	arguments = append([]string{"--game-dir", i.Root, "--no-pause"}, arguments...)

	command := exec.CommandContext(i.t.Context(), i.client, arguments...)
	// Cleared rather than inherited: a developer's shell should not change what a test asserts.
	command.Env = append(os.Environ(), "NARCONET_PROFILE=")
	command.Env = append(command.Env, environment...)

	output, err := command.CombinedOutput()

	return string(output), err
}

// assertFiles compares the install against the exact set of files expected.
func (i *install) assertFiles(expected ...string) {
	i.t.Helper()

	sort.Strings(expected)
	actual := i.files()

	if strings.Join(actual, "\n") != strings.Join(expected, "\n") {
		i.t.Errorf("install contents differ\n  got:\n    %s\n  want:\n    %s",
			strings.Join(actual, "\n    "), strings.Join(expected, "\n    "))
	}
}
