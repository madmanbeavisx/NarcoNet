// Package compat answers whether an archive's assemblies would run on a given SPT, before any of it
// is uploaded.
//
// The server asks the same question when the archive reaches it. Asking here as well is not
// duplication for its own sake: an archive is often hundreds of megabytes, and pushing all of it
// across a network to be told "this plugin cannot run on that server" is a poor way to find out.
package compat

import (
	"archive/zip"
	"errors"
	"fmt"
	"io"
	"path"
	"strings"

	"github.com/bodgit/sevenzip"
)

// The bounds this reads an archive within.
//
// An archive is a stranger's file even when the admin chose it: a few kilobytes can claim to expand
// to gigabytes, and an entry's declared size is a claim rather than a fact. Every read is capped, and
// the running total is capped as well — a thousand entries each just under the per-entry cap is the
// same attack spread out.
const (
	// A plugin is a few hundred kilobytes. Anything claiming to be a .dll and vastly larger is either
	// not one or not worth reading to find out.
	maxAssemblyBytes = 64 << 20

	// What the whole check may hold at once.
	maxTotalBytes = 256 << 20

	// Nothing legitimate comes close; a mod is hundreds of files, not tens of thousands. Mirrors the
	// server's own cap in ArchiveInspection.
	maxEntries = 20_000
)

// ErrUnreadable means the file is not an archive this can open.
var ErrUnreadable = errors.New("not a readable archive")

// assembly is one .dll found in an archive, with the path it would be installed to.
type assembly struct {
	path  string
	bytes []byte
}

// assemblies reads every .dll in an archive, and reports whether it got through all of them.
//
// One pass over the entries: a 7z is solid-compressed, so opening entries one at a time would
// decompress the whole archive again for each.
//
// `complete` is false when a bound was reached. A partial read is not a verdict — the caller must
// not report "nothing wrong here" having stopped halfway — so it stands aside and lets the server
// answer instead.
func assemblies(
	archivePath string, onProgress func(done, total int),
) (found []assembly, complete bool, err error) {
	if strings.EqualFold(path.Ext(archivePath), ".7z") {
		return sevenZipAssemblies(archivePath, onProgress)
	}

	return zipAssemblies(archivePath, onProgress)
}

// report is onProgress when there is one, and nothing when there is not.
func report(onProgress func(done, total int), done, total int) {
	if onProgress != nil {
		onProgress(done, total)
	}
}

// budget tracks what a walk has spent, so one huge entry and a thousand middling ones are bounded
// the same way.
type budget struct {
	entries int
	bytes   int64
}

// spend reports whether there is room to read an entry of this declared size, and books it.
func (b *budget) spend(size uint64) bool {
	b.entries++

	if b.entries > maxEntries || size > maxAssemblyBytes {
		return false
	}

	if b.bytes+int64(size) > maxTotalBytes {
		return false
	}

	b.bytes += int64(size)

	return true
}

func zipAssemblies(archivePath string, onProgress func(done, total int)) ([]assembly, bool, error) {
	reader, err := zip.OpenReader(archivePath)
	if err != nil {
		return nil, false, fmt.Errorf("%w: %w", ErrUnreadable, err)
	}

	defer func() { _ = reader.Close() }()

	var (
		found []assembly
		spent budget
	)

	for index, entry := range reader.File {
		report(onProgress, index+1, len(reader.File))

		if !isAssembly(entry.Name) {
			continue
		}

		if !spent.spend(entry.UncompressedSize64) {
			return found, false, nil
		}

		body, ok := body(entry.Open)
		if !ok {
			continue
		}

		found = append(found, assembly{path: normalise(entry.Name), bytes: body})
	}

	return found, true, nil
}

func sevenZipAssemblies(archivePath string, onProgress func(done, total int)) ([]assembly, bool, error) {
	reader, err := sevenzip.OpenReader(archivePath)
	if err != nil {
		return nil, false, fmt.Errorf("%w: %w", ErrUnreadable, err)
	}

	defer func() { _ = reader.Close() }()

	var (
		found []assembly
		spent budget
	)

	for index, entry := range reader.File {
		report(onProgress, index+1, len(reader.File))

		if !isAssembly(entry.Name) {
			continue
		}

		if !spent.spend(entry.UncompressedSize) {
			return found, false, nil
		}

		body, ok := body(entry.Open)
		if !ok {
			continue
		}

		found = append(found, assembly{path: normalise(entry.Name), bytes: body})
	}

	return found, true, nil
}

// body reads one entry, capped again at the moment of reading.
//
// The declared size was already checked, but it is a claim: an entry can say a kilobyte and expand
// to gigabytes. This is the cap that holds when the header lied.
func body(open func() (io.ReadCloser, error)) ([]byte, bool) {
	stream, err := open()
	if err != nil {
		return nil, false
	}

	defer func() { _ = stream.Close() }()

	read, err := io.ReadAll(io.LimitReader(stream, maxAssemblyBytes))
	if err != nil {
		return nil, false
	}

	return read, true
}

func isAssembly(name string) bool {
	return strings.EqualFold(path.Ext(name), ".dll") && !strings.HasSuffix(name, "/")
}

// normalise is the path as the server would see it: forward slashes, no leading "./".
func normalise(name string) string {
	cleaned := strings.ReplaceAll(name, "\\", "/")

	return strings.TrimPrefix(cleaned, "./")
}

// entryNames lists what an archive holds, without reading any of it.
//
// Bounded by the entry count alone: nothing is decompressed, so a bomb costs a listing rather than
// memory. `complete` is false when the count runs past what is worth walking.
func entryNames(archivePath string) (names []string, complete bool, err error) {
	if strings.EqualFold(path.Ext(archivePath), ".7z") {
		reader, err := sevenzip.OpenReader(archivePath)
		if err != nil {
			return nil, false, fmt.Errorf("%w: %w", ErrUnreadable, err)
		}

		defer func() { _ = reader.Close() }()

		for _, entry := range reader.File {
			if len(names) >= maxEntries {
				return names, false, nil
			}

			names = append(names, entry.Name)
		}

		return names, true, nil
	}

	reader, err := zip.OpenReader(archivePath)
	if err != nil {
		return nil, false, fmt.Errorf("%w: %w", ErrUnreadable, err)
	}

	defer func() { _ = reader.Close() }()

	for _, entry := range reader.File {
		if len(names) >= maxEntries {
			return names, false, nil
		}

		names = append(names, entry.Name)
	}

	return names, true, nil
}
