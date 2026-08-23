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

// FileOwner hands newly created paths to whoever should own them.
//
// The record is a file NarcoNet creates inside the install, so it belongs to the same user as
// everything else NarcoNet writes there. That logic lives in the applier, which cannot be imported
// here without a cycle — so it arrives as an interface instead, and Save takes it as a required
// argument rather than an option. It was optional in spirit before, which is exactly how the record
// ended up root-owned on every container that syncs as root: the file is rewritten in place, so the
// original owner sticks forever and the host can never manage it.
//
// apply.Applier satisfies this. Nil leaves ownership to the process, which is every install that is
// not a container.
type FileOwner interface {
	// MkdirAll creates a directory, handing over only what it actually created.
	MkdirAll(dir string) error

	// Own hands one existing path over.
	Own(path string)
}

// Save writes the record, creating its directory.
func Save(path string, record *Record, owner FileOwner) error {
	directory := filepath.Dir(path)

	if owner == nil {
		if err := os.MkdirAll(directory, 0o755); err != nil {
			return err
		}
	} else if err := owner.MkdirAll(directory); err != nil {
		return err
	}

	contents, err := json.MarshalIndent(record, "", "  ")
	if err != nil {
		return err
	}

	if err := os.WriteFile(path, contents, 0o644); err != nil {
		return err
	}

	if owner != nil {
		owner.Own(path)
	}

	return nil
}
