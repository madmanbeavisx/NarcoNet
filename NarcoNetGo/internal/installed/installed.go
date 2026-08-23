// Package installed records which files NarcoNet put into an install.
//
// The record answers one question that nothing else can: when a file under a sync path is not on the
// server, did NarcoNet put it there, or did the player? Ordinary syncing never has to ask — a file
// missing from the server's listing for an active path is a removal either way. Two cases do:
//
//   - the player unticks a path, so the server is no longer asked about it at all;
//   - the server retires a path, and advertises it empty on purpose.
//
// In both, "delete everything under this path" is the naive reading, and it would take the player's
// own mods with it. Only files this record vouches for are removed.
package installed

import (
	"encoding/json"
	"errors"
	"fmt"
	"io/fs"
	"os"
	"path/filepath"
	"sort"

	"gitlab.com/flir063-spt/narconet/narconetgo/internal/fileset"
)

// Record is what the server held, per sync path, at the end of the last successful sync.
//
// Keyed by sync path, then holding the game-root-relative file paths under it. Deliberately not the
// hashes: this is a question of provenance, not of contents, and a record that changes whenever a
// file does would be rewritten constantly for no gain.
type Record struct {
	// Paths maps a sync path to the files the server offered under it.
	Paths map[string][]string `json:"paths"`
}

// New is an empty record, which vouches for nothing.
func New() *Record {
	return &Record{Paths: map[string][]string{}}
}

// Owns reports whether the record says NarcoNet installed this file under this sync path.
func (r *Record) Owns(syncPath, relativePath string) bool {
	if r == nil {
		return false
	}

	for _, known := range r.Paths[syncPath] {
		if fileset.Key(known) == fileset.Key(relativePath) {
			return true
		}
	}

	return false
}

// Knows reports whether the record has anything at all for this sync path. A path it has never seen
// is one NarcoNet has never synced, so nothing under it is ours to remove.
func (r *Record) Knows(syncPath string) bool {
	if r == nil {
		return false
	}

	_, ok := r.Paths[syncPath]

	return ok
}

// Set replaces what the record holds for one sync path.
func (r *Record) Set(syncPath string, files []string) {
	if r.Paths == nil {
		r.Paths = map[string][]string{}
	}

	sorted := append([]string(nil), files...)
	sort.Strings(sorted)
	r.Paths[syncPath] = sorted
}

// Forget drops a sync path, once its files are gone and there is nothing left to vouch for.
func (r *Record) Forget(syncPath string) {
	delete(r.Paths, syncPath)
}

// Load reads the record, treating a missing or unreadable one as empty.
//
// Empty is the safe direction: it vouches for nothing, so nothing is removed on its say-so. A
// corrupt record must cost a cleanup, never cause a deletion.
func Load(path string) (*Record, error) {
	contents, err := os.ReadFile(path)
	if errors.Is(err, fs.ErrNotExist) {
		return New(), nil
	}

	if err != nil {
		return New(), fmt.Errorf("reading %s: %w", path, err)
	}

	record := New()
	if err := json.Unmarshal(contents, record); err != nil {
		return New(), fmt.Errorf("parsing %s: %w", path, err)
	}

	if record.Paths == nil {
		record.Paths = map[string][]string{}
	}

	return record, nil
}

// Save writes the record, creating its directory.
func Save(path string, record *Record) error {
	if err := os.MkdirAll(filepath.Dir(path), 0o755); err != nil {
		return err
	}

	contents, err := json.MarshalIndent(record, "", "  ")
	if err != nil {
		return err
	}

	return os.WriteFile(path, contents, 0o644)
}
