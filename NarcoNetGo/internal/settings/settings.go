// Package settings keeps what each server decides about mod settings where the patcher looks for it.
//
// Nothing is applied here: the patcher does that before the mods load, and the in-game client once
// they have. Both read the same file (NarcoNet.Utilities/Settings/StoredRules.cs).
package settings

import (
	"encoding/json"
	"errors"
	"fmt"
	"io/fs"
	"net/url"
	"os"
	"path/filepath"
	"strings"

	"gitlab.com/flir063-spt/narconet/narconetgo/internal/installed"
)

const format = 1

type file struct {
	Format    int                                   `json:"format"`
	Addresses map[string]string                     `json:"addresses"`
	Servers   map[string]map[string]json.RawMessage `json:"servers"`
}

// Store keeps the rules one server has for one player, and that the address leads to that server.
//
// The rules stay as they were sent, so this client need not know every part of them. A damaged file
// is replaced; one that cannot be read is left alone.
func Store(path, address, server, player string, rules json.RawMessage, owner installed.FileOwner) error {
	if err := check(rules); err != nil {
		return err
	}

	contents, err := os.ReadFile(path)
	if err != nil && !errors.Is(err, fs.ErrNotExist) {
		return err
	}

	stored := parse(contents)
	stored.Addresses[normalize(address)] = server

	players := take(stored.Servers, server)
	if players == nil {
		players = map[string]json.RawMessage{}
	}

	take(players, player)
	players[player] = rules
	stored.Servers[server] = players

	return write(path, stored, owner)
}

// check refuses what the patcher would not take, so that it cannot replace rules that work.
func check(rules json.RawMessage) error {
	var parts struct {
		Format   int               `json:"format"`
		Settings []json.RawMessage `json:"settings"`
		Files    []json.RawMessage `json:"files"`
	}
	if err := json.Unmarshal(rules, &parts); err != nil {
		return fmt.Errorf("the rules are damaged: %w", err)
	}

	if parts.Format != format || parts.Settings == nil || parts.Files == nil {
		return errors.New("the rules are made for another version")
	}

	return nil
}

// parse takes over what is whole. One damaged entry must not cost the others.
func parse(contents []byte) file {
	parsed := file{Format: format, Addresses: map[string]string{}, Servers: map[string]map[string]json.RawMessage{}}

	var raw struct {
		Format    int                        `json:"format"`
		Addresses map[string]json.RawMessage `json:"addresses"`
		Servers   map[string]json.RawMessage `json:"servers"`
	}
	if err := json.Unmarshal(contents, &raw); err != nil || raw.Format != format {
		return parsed
	}

	for address, value := range raw.Addresses {
		var server string
		if json.Unmarshal(value, &server) == nil && server != "" {
			parsed.Addresses[address] = server
		}
	}

	for server, value := range raw.Servers {
		var players map[string]json.RawMessage
		if json.Unmarshal(value, &players) == nil && players != nil {
			parsed.Servers[server] = players
		}
	}

	return parsed
}

// take removes an ID in any spelling, and returns what it held.
func take[T any](from map[string]T, id string) T {
	var held T

	for known, value := range from {
		if strings.EqualFold(known, id) {
			held = value
			delete(from, known)
		}
	}

	return held
}

// normalize gives each address one spelling, the same as LaunchArguments.Normalize in the patcher.
func normalize(address string) string {
	address = strings.TrimSpace(address)

	whole := address
	if !strings.Contains(whole, "://") {
		whole = "https://" + whole
	}

	parsed, err := url.Parse(whole)
	if err != nil || parsed.Hostname() == "" {
		return strings.ToLower(address)
	}

	host, port := parsed.Hostname(), parsed.Port()
	if strings.Contains(host, ":") {
		host = "[" + host + "]"
	}

	if port == "" {
		port = map[string]string{"https": "443", "http": "80"}[parsed.Scheme]
	}

	return strings.ToLower(parsed.Scheme + "://" + host + ":" + port)
}

// write replaces the file as a whole, so that a run that stops halfway leaves the old one.
func write(path string, stored file, owner installed.FileOwner) error {
	contents, err := json.MarshalIndent(stored, "", "  ")
	if err != nil {
		return err
	}

	directory := filepath.Dir(path)
	if owner == nil {
		err = os.MkdirAll(directory, 0o755)
	} else {
		err = owner.MkdirAll(directory)
	}

	if err != nil {
		return err
	}

	temporary := path + ".new"
	if err := os.WriteFile(temporary, append(contents, '\n'), 0o644); err != nil {
		return err
	}

	if owner != nil {
		owner.Own(temporary)
	}

	if err := os.Rename(temporary, path); err != nil {
		_ = os.Remove(temporary)
		return err
	}

	return nil
}
