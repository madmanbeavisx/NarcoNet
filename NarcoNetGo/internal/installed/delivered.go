package installed

import (
	"bytes"
	"encoding/json"
	"errors"
	"fmt"
	"io/fs"
	"os"
	"path/filepath"
	"sort"
	"strings"

	"gitlab.com/flir063-spt/narconet/narconetgo/internal/api"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/fileset"
)

// Delivered is what each server has given this player: which first-time files, in which round, and
// which files came through a group.
//
// The in-game client reads and writes the same file (NarcoNet/Delivered.cs). Apart per server,
// because one install can be used with two, and what the one gave says nothing about the other.
type Delivered struct {
	Servers map[string]*ServerRecord `json:"servers"`
}

// ServerRecord is the part of Delivered that belongs to one server.
type ServerRecord struct {
	// Once maps a first-time file to the round the player was given.
	Once map[string]int `json:"once"`

	Group []string `json:"group"`

	// Exclusions is what the server sent when it last knew who was playing. Nil if it never did.
	Exclusions []string `json:"exclusions"`
}

// NewDelivered is an empty record.
func NewDelivered() *Delivered {
	return &Delivered{Servers: map[string]*ServerRecord{}}
}

func (d *Delivered) server(id string) *ServerRecord {
	for known, record := range d.Servers {
		if strings.EqualFold(known, id) {
			return record
		}
	}

	record := &ServerRecord{Once: map[string]int{}, Group: []string{}}
	d.Servers[id] = record

	return record
}

// RoundOf is the round of a first-time file the player was given, or zero for none.
func (d *Delivered) RoundOf(server, path string) int {
	round := 0
	for known, given := range d.server(server).Once {
		if fileset.Key(known) == fileset.Key(path) {
			round = max(round, given)
		}
	}

	return round
}

// SetRound notes that the player was given a first-time file.
func (d *Delivered) SetRound(server, path string, round int) {
	once := d.server(server).Once
	for known := range once {
		if fileset.Key(known) == fileset.Key(path) {
			delete(once, known)
		}
	}

	once[path] = round
}

// OnceFiles is every file that any server gave the player once.
func (d *Delivered) OnceFiles() []string {
	var files []string

	for _, record := range d.Servers {
		for path := range record.Once {
			files = append(files, path)
		}
	}

	sort.Strings(files)

	return files
}

// Exclusions is what the server sent when it last knew who was playing, or nil if it never did.
func (d *Delivered) Exclusions(server string) []string {
	return d.server(server).Exclusions
}

// SetExclusions replaces them.
func (d *Delivered) SetExclusions(server string, exclusions []string) {
	d.server(server).Exclusions = append([]string{}, exclusions...)
}

// GroupFiles is every file that came through a group.
func (d *Delivered) GroupFiles(server string) []string {
	return append([]string{}, d.server(server).Group...)
}

// SetGroupFiles replaces them.
func (d *Delivered) SetGroupFiles(server string, paths []string) {
	unique := fileset.New()
	for _, path := range paths {
		if !unique.Has(path) {
			unique.Add(path, api.ModFile{})
		}
	}

	d.server(server).Group = append([]string{}, unique.Paths()...)
}

// LoadDelivered reads the record. An error means there is one and it is damaged, which is not the
// same as none: an empty record would hand out every first-time file again.
func LoadDelivered(path string) (*Delivered, error) {
	contents, err := os.ReadFile(path)
	if errors.Is(err, fs.ErrNotExist) {
		return NewDelivered(), nil
	}

	if err != nil {
		return NewDelivered(), fmt.Errorf("reading %s: %w", path, err)
	}

	record := NewDelivered()
	if err := json.Unmarshal(contents, record); err != nil {
		return NewDelivered(), fmt.Errorf("parsing %s: %w", path, err)
	}

	if record.Servers == nil || bytes.Equal(bytes.TrimSpace(contents), []byte("null")) {
		return NewDelivered(), fmt.Errorf("parsing %s: it holds no servers", path)
	}

	for id, server := range record.Servers {
		if server == nil {
			return NewDelivered(), fmt.Errorf("parsing %s: nothing is noted for server %s", path, id)
		}

		if server.Once == nil {
			server.Once = map[string]int{}
		}
	}

	return record, nil
}

// SaveDelivered writes the record beside the old one and swaps them, so a run that is stopped at the
// wrong moment leaves one of the two and never half a file.
func SaveDelivered(path string, record *Delivered, owner FileOwner) error {
	contents, err := json.MarshalIndent(record, "", "  ")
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

	temporary := path + ".tmp"
	if err := os.WriteFile(temporary, contents, 0o644); err != nil {
		return err
	}

	if owner != nil {
		owner.Own(temporary)
	}

	return os.Rename(temporary, path)
}
