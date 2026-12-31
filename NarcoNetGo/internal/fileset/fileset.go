// Package fileset holds the case-insensitive path collections the comparison works on.
//
// The C# uses StringComparer.OrdinalIgnoreCase throughout, mirroring the game's filesystem. Go maps
// are case-sensitive, so the folding is explicit here.
package fileset

import (
	"sort"
	"strings"

	"gitlab.com/flir063-spt/narconet/narconetgo/internal/api"
)

// Entry is one file or empty directory. It keeps the spelling it arrived with: downloads use the
// server's, deletions the local one.
type Entry struct {
	Path string
	File api.ModFile
}

// Set is a collection of entries keyed case-insensitively by path.
type Set struct {
	entries map[string]Entry
}

// New returns an empty set.
func New() *Set {
	return &Set{entries: make(map[string]Entry)}
}

// NewWithCapacity returns an empty set sized for an expected number of entries.
func NewWithCapacity(size int) *Set {
	return &Set{entries: make(map[string]Entry, size)}
}

// Key folds a path for comparison: forward slashes, case ignored.
func Key(path string) string {
	return strings.ToLower(strings.ReplaceAll(path, `\`, "/"))
}

// Add stores an entry, replacing any existing one with the same folded path.
func (s *Set) Add(path string, file api.ModFile) {
	if s.entries == nil {
		s.entries = make(map[string]Entry)
	}

	s.entries[Key(path)] = Entry{Path: path, File: file}
}

// Remove drops the entry for a path, whatever case it was stored under.
func (s *Set) Remove(path string) {
	delete(s.entries, Key(path))
}

// Get returns the entry for a path, whatever case it was stored under.
func (s *Set) Get(path string) (Entry, bool) {
	if s == nil {
		return Entry{}, false
	}

	entry, ok := s.entries[Key(path)]

	return entry, ok
}

// Has reports whether the set holds this path.
func (s *Set) Has(path string) bool {
	_, ok := s.Get(path)

	return ok
}

// Len is the number of entries.
func (s *Set) Len() int {
	if s == nil {
		return 0
	}

	return len(s.entries)
}

// Paths returns every stored path in its original spelling, sorted for reproducible output.
func (s *Set) Paths() []string {
	if s == nil {
		return nil
	}

	paths := make([]string, 0, len(s.entries))
	for _, entry := range s.entries {
		paths = append(paths, entry.Path)
	}

	sort.Slice(paths, func(i, j int) bool {
		return Key(paths[i]) < Key(paths[j])
	})

	return paths
}

// Entries returns every entry, in the same order as Paths.
func (s *Set) Entries() []Entry {
	paths := s.Paths()
	entries := make([]Entry, 0, len(paths))

	for _, path := range paths {
		if entry, ok := s.Get(path); ok {
			entries = append(entries, entry)
		}
	}

	return entries
}

// ByPath maps a sync path to the files under it, also folding sync paths case-insensitively.
type ByPath struct {
	sets map[string]*Set
}

// NewByPath returns an empty mapping.
func NewByPath() *ByPath {
	return &ByPath{sets: make(map[string]*Set)}
}

// Set stores the files for a sync path.
func (b *ByPath) Set(syncPath string, files *Set) {
	if b.sets == nil {
		b.sets = make(map[string]*Set)
	}

	b.sets[Key(syncPath)] = files
}

// Get returns the files for a sync path. The second result separates "listed nothing" from "never
// mentioned", which the full-wipe guard depends on.
func (b *ByPath) Get(syncPath string) (*Set, bool) {
	if b == nil || b.sets == nil {
		return nil, false
	}

	files, ok := b.sets[Key(syncPath)]

	return files, ok
}

// GetOrEmpty returns the files for a sync path, or an empty set when it is absent.
func (b *ByPath) GetOrEmpty(syncPath string) *Set {
	if files, ok := b.Get(syncPath); ok {
		return files
	}

	return New()
}

// All returns every entry of every sync path, in no particular order between paths.
func (b *ByPath) All() []Entry {
	var entries []Entry
	for _, files := range b.sets {
		entries = append(entries, files.Entries()...)
	}

	return entries
}

// Total is the number of files across every sync path.
func (b *ByPath) Total() int {
	if b == nil {
		return 0
	}

	total := 0
	for _, files := range b.sets {
		total += files.Len()
	}

	return total
}

// FromRemote converts the server's hash listing into the same shape as a local walk.
func FromRemote(remote map[string]map[string]api.ModFile) *ByPath {
	result := NewByPath()

	for syncPath, files := range remote {
		set := NewWithCapacity(len(files))

		// Two paths differing only in case fold to one entry, so which survives must not depend on
		// map order: Go randomises it, and Add replaces, so the winner would be re-rolled every run
		// and the loser re-download on the next one. First by ordinal order, matching what a current
		// server serves. A current server sends one spelling; an older one may still send both.
		paths := make([]string, 0, len(files))
		for path := range files {
			paths = append(paths, path)
		}

		sort.Strings(paths)

		for _, path := range paths {
			if set.Has(path) {
				continue
			}

			set.Add(path, files[path])
		}

		result.Set(syncPath, set)
	}

	return result
}
