//go:build e2e

// Package e2e drives the real NarcoNetSync binary against a real SPT server running the NarcoNet
// server mod. Unit tests can only assert on the rules as this client understands them; these prove
// the client and the server agree.
//
//	mise run e2e
package e2e

import (
	"context"
	"crypto/tls"
	"errors"
	"fmt"
	"net/http"
	"os"
	"os/exec"
	"path/filepath"
	"strings"
	"testing"
	"time"
)

const (
	// The launcher stores a bare host:port; the game is always launched against https.
	serverAddress = "127.0.0.1:6971"
	serverURL     = "https://" + serverAddress
	readyDeadline = 5 * time.Minute
	readyInterval = 2 * time.Second
)

// binary is the client under test, built once for the whole run.
var binary string

// serverFiles is the tree the server serves, relative to its game root. Built by the harness rather
// than committed, since git cannot hold an empty directory and one of the cases needs one.
var serverFiles = map[string]string{
	"BepInEx/plugins/AlphaMod/Alpha.dll":      "alpha v1",
	"BepInEx/plugins/AlphaMod/data/nested.js": "nested",
	"BepInEx/plugins/BetaMod.dll":             "beta v1",
	"BepInEx/plugins/OptOut/Opt.dll":          "opt-out mod",
	"BepInEx/plugins/OptIn/OptIn.dll":         "opt-in mod, nobody gets this by default",

	// Behind an 'enabled: auto' sync path, which resolves on because this is here. Its twin,
	// AutoAbsent, has no files at all and resolves off.
	"BepInEx/plugins/AutoPresent/Auto.dll": "auto, and the files are here",

	// Rewritten mid-run by TestAChangeOnTheServerReachesTheNextSync, so nothing else asserts what it
	// holds. Its content is the only thing that ever changes while the server is up.
	"BepInEx/plugins/Volatile/Volatile.dll": volatileFirst,

	// An admin who syncs the client's own data folder. Not something to encourage, but nothing stops
	// them, and NarcoNet keeps its bookkeeping there — see TestTheClientsOwnDataFolderIsNeverTouched.
	// One file, so the folder is not an empty listing and the full-wipe guard stays out of it.
	"NarcoNet_Data/ServerNote.txt":          "the server holds this one",
	"BepInEx/plugins/PlayerOnly/Client.dll": "player-only mod",
	"BepInEx/plugins/sptushonka/SPTushonka.Custom.dll":    "part of the install, not the mod list",
	"BepInEx/plugins/noisy.log":             "should never sync",
	"BepInEx/patchers/Patcher.dll":          "patcher v1",
	"BepInEx/config/SharedMod.cfg":          "difficulty=hard",

	// The server distributes NarcoNet itself, which is supported and is what stops the config guard
	// excluding the folder. It also sets up TestTheClientDoesNotReplaceItself: the server holds a
	// different build of the very tool doing the sync.
	"BepInEx/plugins/MadManBeavis-NarcoNet/NarcoNetSync": "a newer build the server wants to push",

	// Server-side mods. Written here under SPT_Runtime/, mounted into the container at /opt/spt/,
	// and served back to clients as SPT_Runtime/ again — the whole point of the alias. Without it
	// the server reads nothing from these paths at all.
	"SPT_Runtime/user/mods/ServerOnlyMod/Server.dll":         "server-only v1",
	"SPT_Runtime/user/mods/ServerOnlyMod/db/items.json":      "{}",
	"SPT_Runtime/user/mods/ServerOnlyMod/run.log":            "caught by **/*.log",
	"SPT_Runtime/user/mods/ServerOnlyMod/state/session.json": "server-side state, not advertised",

	// Where Fika keeps its API key. The config does not exclude it: the server holds it back itself.
	"SPT_Runtime/user/mods/fika-server/assets/configs/fika.jsonc": "not a real key",
}

// serverEmptyDirs are directories the server holds with nothing in them.
var serverEmptyDirs = []string{"BepInEx/plugins/Empty"}

// serverAssemblies are real compiled plugins in the served tree, at the paths that decide whether a
// client would receive them. Everything else here is text with a .dll name, which reads its
// [BepInPlugin] as nothing at all — enough for the sync rules and no use for what the server says
// it serves.
var serverAssemblies = map[string]string{
	"BepInEx/plugins/EnemyMarkers/EnemyMarkers.dll": pluginFixture,

	// Under BepInEx/plugins/sptushonka/, which the config excludes. A real plugin rather than a text file,
	// so the exclusion is shown holding back something that would otherwise be listed.
	"BepInEx/plugins/sptushonka/SPTushonka.Core.dll": pluginFixture,
}

// pluginFixture is the same assembly both readers are tested against.
const pluginFixture = "../../testdata/sample-plugin.dll"

// volatilePath is the one served file whose content changes while the server is running.
const (
	volatilePath  = "BepInEx/plugins/Volatile/Volatile.dll"
	volatileFirst = "the copy the server started with"
)

func TestMain(m *testing.M) {
	if os.Getenv("NARCONET_E2E") == "" {
		fmt.Println("e2e: set NARCONET_E2E=1 to run these; they need docker and a couple of minutes")
		os.Exit(0)
	}

	code, err := runSuite(m)
	if err != nil {
		fmt.Fprintln(os.Stderr, "e2e:", err)
		os.Exit(1)
	}

	os.Exit(code)
}

func runSuite(m *testing.M) (int, error) {
	if _, err := exec.LookPath("docker"); err != nil {
		return 0, fmt.Errorf("docker is not on PATH: %w", err)
	}

	built, err := buildClient()
	if err != nil {
		return 0, err
	}

	binary = built

	if err := buildServerTree(); err != nil {
		return 0, err
	}

	if err := compose("up", "-d", "--force-recreate"); err != nil {
		return 0, err
	}

	defer func() {
		if os.Getenv("NARCONET_E2E_KEEP") != "" {
			fmt.Println("e2e: leaving the server up (NARCONET_E2E_KEEP)")
			return
		}

		_ = compose("down", "--remove-orphans")
	}()

	if err := waitForNarcoNet(); err != nil {
		_ = compose("logs", "--tail", "80")
		return 0, err
	}

	return m.Run(), nil
}

// buildClient compiles the binary under test, so the tests exercise what ships rather than the
// package internals.
//
// Stamped with the version the way the shipped builds are. An unstamped binary reports 0.0.0-dev,
// which is below the floor the server hands its full configuration to: it would be served
// NarcoNet's own folder alone, withhold every removal, and write no installed record — so the tests
// that turn on any of those would be measuring a client nobody runs.
func buildClient() (string, error) {
	version, err := declaredVersion()
	if err != nil {
		return "", err
	}

	return buildClientAs(version)
}

// buildClientAs is the same, stamped with a version of the caller's choosing. What a client reports
// decides whether the server hands it the whole configuration, so a test about that needs to pick.
func buildClientAs(version string) (string, error) {
	output, err := filepath.Abs(filepath.Join(os.TempDir(), "narconetsync-e2e-"+version))
	if err != nil {
		return "", err
	}

	command := exec.CommandContext(context.Background(), "go", "build",
		"-ldflags", "-X gitlab.com/flir063-spt/narconet/narconetgo/internal/runner.Version="+version,
		"-o", output, "./cmd/narconetsync")
	command.Dir = ".."
	command.Stderr = os.Stderr

	if err := command.Run(); err != nil {
		return "", fmt.Errorf("building the client: %w", err)
	}

	return output, nil
}

// declaredVersion is what this tree builds as, read from where the mise ldflags task reads it.
func declaredVersion() (string, error) {
	contents, err := os.ReadFile(filepath.Join("..", "..", "Directory.Build.props"))
	if err != nil {
		return "", fmt.Errorf("reading the version: %w", err)
	}

	const opening, closing = "<VersionPrefix>", "</VersionPrefix>"

	start := strings.Index(string(contents), opening)
	if start < 0 {
		return "", fmt.Errorf("no %s in Directory.Build.props", opening)
	}

	rest := string(contents)[start+len(opening):]

	end := strings.Index(rest, closing)
	if end < 0 {
		return "", fmt.Errorf("unterminated %s in Directory.Build.props", opening)
	}

	version := strings.TrimSpace(rest[:end])
	if version == "" {
		return "", fmt.Errorf("empty %s in Directory.Build.props", opening)
	}

	return version, nil
}

// buildServerTree lays out what the server will serve, plus the mod that serves it.
func buildServerTree() error {
	root := "server"
	if err := os.RemoveAll(root); err != nil {
		return err
	}

	for path, contents := range serverFiles {
		if err := writeFile(filepath.Join(root, filepath.FromSlash(path)), contents); err != nil {
			return err
		}
	}

	for path, fixture := range serverAssemblies {
		contents, err := os.ReadFile(fixture)
		if err != nil {
			return err
		}

		if err := writeFile(filepath.Join(root, filepath.FromSlash(path)), string(contents)); err != nil {
			return err
		}
	}

	for _, directory := range serverEmptyDirs {
		if err := os.MkdirAll(filepath.Join(root, filepath.FromSlash(directory)), 0o755); err != nil {
			return err
		}
	}

	modDirectory := filepath.Join(root, "SPT_Runtime", "user", "mods", "NarcoNet-Server")
	if err := os.MkdirAll(modDirectory, 0o755); err != nil {
		return err
	}

	source, err := findServerBuild()
	if err != nil {
		return err
	}

	entries, err := os.ReadDir(source)
	if err != nil {
		return err
	}

	for _, entry := range entries {
		if entry.IsDir() || !strings.HasSuffix(entry.Name(), ".dll") {
			continue
		}

		contents, err := os.ReadFile(filepath.Join(source, entry.Name()))
		if err != nil {
			return err
		}

		if err := os.WriteFile(filepath.Join(modDirectory, entry.Name()), contents, 0o644); err != nil {
			return err
		}
	}

	config, err := os.ReadFile(filepath.Join("fixtures", "config.yaml"))
	if err != nil {
		return err
	}

	return os.WriteFile(filepath.Join(modDirectory, "config.yaml"), config, 0o644)
}

// findServerBuild locates the built server mod. Its output path differs depending on whether the
// solution or the project was built.
func findServerBuild() (string, error) {
	candidates := []string{
		filepath.Join("..", "..", "NarcoNet.Server", "Build", "SPT_Runtime", "user", "mods", "NarcoNet-Server"),
		filepath.Join("..", "..", "Build", "SPT_Runtime", "user", "mods", "NarcoNet-Server"),
	}

	for _, candidate := range candidates {
		if entries, err := os.ReadDir(candidate); err == nil && len(entries) > 0 {
			return candidate, nil
		}
	}

	return "", errors.New("no server mod build found — run 'mise run build:server' first")
}

// waitForNarcoNet polls the mod's own endpoint. /health goes live before the mod has loaded, so it
// would let a test start against a server that cannot answer yet.
func waitForNarcoNet() error {
	client := &http.Client{
		Timeout:   5 * time.Second,
		Transport: &http.Transport{TLSClientConfig: &tls.Config{InsecureSkipVerify: true}},
	}

	deadline := time.Now().Add(readyDeadline)
	var lastErr error

	for time.Now().Before(deadline) {
		request, err := http.NewRequestWithContext(
			context.Background(), http.MethodGet, serverURL+"/narconet/version", nil)
		if err != nil {
			return err
		}

		response, err := client.Do(request)
		if err == nil {
			_ = response.Body.Close()
			if response.StatusCode == http.StatusOK {
				return nil
			}

			lastErr = fmt.Errorf("answered %d", response.StatusCode)
		} else {
			lastErr = err
		}

		time.Sleep(readyInterval)
	}

	return fmt.Errorf("the server never answered /narconet/version within %s: %w", readyDeadline, lastErr)
}

func compose(arguments ...string) error {
	command := exec.CommandContext(
		context.Background(), "docker", append([]string{"compose", "-f", "docker-compose.yml"}, arguments...)...)
	command.Stdout = os.Stdout
	command.Stderr = os.Stderr

	return command.Run()
}

func writeFile(path, contents string) error {
	if err := os.MkdirAll(filepath.Dir(path), 0o755); err != nil {
		return err
	}

	return os.WriteFile(path, []byte(contents), 0o644)
}
