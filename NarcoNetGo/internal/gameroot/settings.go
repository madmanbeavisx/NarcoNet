package gameroot

import (
	"bufio"
	"encoding/json"
	"errors"
	"fmt"
	"io/fs"
	"os"
	"strings"
)

// ClientSettings are the choices the player made in the in-game plugin's config.
type ClientSettings struct {
	DeleteRemovedFiles bool
	AllowFullPathWipes bool

	// EnabledPaths is the [Synced Paths] section, lowercased. Keyed by sync path; a config the
	// in-game plugin has not rewritten yet is still keyed by name. Absent when no config file
	// exists yet.
	EnabledPaths map[string]bool

	// Source is the file the settings came from, or empty when defaults were used.
	Source string
}

// PathEnabled reports whether a sync path should sync. An enforced path always does, and one the
// player has never had an opinion about falls back to the server's default, as BepInEx would bind it.
func (s ClientSettings) PathEnabled(path, name string, serverDefault, enforced bool) bool {
	if enforced {
		return true
	}

	if s.EnabledPaths == nil {
		return serverDefault
	}

	if enabled, ok := s.EnabledPaths[strings.ToLower(path)]; ok {
		return enabled
	}

	// Toggles used to be stored under the sync path's name. The in-game plugin rewrites them on its
	// next start, but this client runs *before* the game — so on the first launch after an upgrade
	// the old key is the only one there is, and reading only the new one would quietly ignore every
	// choice the player has made.
	if enabled, ok := s.EnabledPaths[strings.ToLower(name)]; ok {
		return enabled
	}

	return serverDefault
}

// Config file names the in-game plugin has used. BepInEx names the file after the plugin GUID, and
// releases up to 1.2.1 declared the suffixed one.
var clientConfigNames = []string{
	ConfigDir + "/com.madmanbeavis.narconet.cfg",
	ConfigDir + "/com.madmanbeavis.narconet.client.cfg",
}

// ReadClientSettings loads the in-game plugin's settings, falling back to defaults before its first
// run.
func (i Install) ReadClientSettings() (ClientSettings, error) {
	settings := ClientSettings{DeleteRemovedFiles: true, AllowFullPathWipes: false}

	for _, name := range clientConfigNames {
		sections, err := readBepInExConfig(i.Path(name))
		if errors.Is(err, fs.ErrNotExist) {
			continue
		}

		if err != nil {
			return settings, err
		}

		settings.Source = name
		settings.DeleteRemovedFiles = boolOr(sections["general"]["delete removed files"], true)
		settings.AllowFullPathWipes = boolOr(sections["general"]["allow full path wipes"], false)
		settings.EnabledPaths = make(map[string]bool, len(sections["synced paths"]))

		for path, value := range sections["synced paths"] {
			settings.EnabledPaths[path] = boolOr(value, true)
		}

		return settings, nil
	}

	return settings, nil
}

// ReadLocalExclusions loads NarcoNet_Data/Exclusions.json, which is empty on most installs.
func (i Install) ReadLocalExclusions() ([]string, error) {
	contents, err := os.ReadFile(i.Path(LocalExclusions))
	if errors.Is(err, fs.ErrNotExist) {
		return nil, nil
	}

	if err != nil {
		return nil, fmt.Errorf("reading %s: %w", LocalExclusions, err)
	}

	var exclusions []string
	if err := json.Unmarshal(contents, &exclusions); err != nil {
		return nil, fmt.Errorf("parsing %s: %w", LocalExclusions, err)
	}

	return exclusions, nil
}

// readBepInExConfig parses BepInEx's ini-like format. Names are lowercased, as BepInEx matches them
// without regard to case.
func readBepInExConfig(path string) (map[string]map[string]string, error) {
	handle, err := os.Open(path)
	if err != nil {
		return nil, err
	}
	defer func() { _ = handle.Close() }()

	sections := map[string]map[string]string{}
	section := ""

	scanner := bufio.NewScanner(handle)
	scanner.Buffer(make([]byte, 0, 64*1024), 1024*1024)

	for scanner.Scan() {
		line := strings.TrimSpace(scanner.Text())
		if line == "" || strings.HasPrefix(line, "#") {
			continue
		}

		if strings.HasPrefix(line, "[") && strings.HasSuffix(line, "]") {
			section = strings.ToLower(strings.TrimSpace(line[1 : len(line)-1]))
			if _, ok := sections[section]; !ok {
				sections[section] = map[string]string{}
			}

			continue
		}

		key, value, found := strings.Cut(line, "=")
		if !found {
			continue
		}

		if _, ok := sections[section]; !ok {
			sections[section] = map[string]string{}
		}

		sections[section][strings.ToLower(strings.TrimSpace(key))] = strings.TrimSpace(value)
	}

	if err := scanner.Err(); err != nil {
		return nil, fmt.Errorf("reading %s: %w", path, err)
	}

	return sections, nil
}

func boolOr(value string, fallback bool) bool {
	switch strings.ToLower(strings.TrimSpace(value)) {
	case "true":
		return true
	case "false":
		return false
	default:
		return fallback
	}
}
