// Package syncplan works out what has to change for the install to match the server.
//
// Port of GetAddedFiles, GetUpdatedFiles, GetRemovedFiles, GetCreatedDirectories and FindFullWipes
// in NarcoNet/Sync.cs.
package syncplan

import (
	"os"
	"path/filepath"

	"gitlab.com/flir063-spt/narconet/narconetgo/internal/api"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/fileset"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/installed"
)

// PathPlan is the work outstanding for one sync path.
type PathPlan struct {
	SyncPath api.SyncPath

	// Added are files the server has and the client does not.
	Added []string

	// Updated are files both hold, with different contents.
	Updated []string

	// Hashes is what the server advertised, keyed by the paths in Added and Updated, so a finished
	// download can be checked against what it was offered as.
	Hashes map[string]string

	// Removed are files the client holds and the server does not.
	Removed []string

	// CreatedDirectories are empty directories the server lists and the client lacks.
	CreatedDirectories []string

	// Skipped are files that would have changed but are protected, such as the running executable.
	Skipped []string

	// FullWipe is how many files a full wipe of this path would have removed, or zero when the
	// server's listing was not empty.
	FullWipe int

	// WipeRefused records that the guard dropped those removals.
	WipeRefused bool

	// Uninstalling marks a path being taken out rather than kept in step: the player unticked it,
	// or the server retired it. Nothing is added or updated, and only files the installed-files
	// record vouches for are removed.
	Uninstalling bool

	// Kept are files under an uninstalling path that the record does not vouch for, so they are the
	// player's own and stay. Reported, because "I unticked it and some files are still there" needs
	// an answer.
	Kept []string
}

// Changes is how many actions this path contributes, after the caller's deletion policy.
func (p PathPlan) Changes(deleteRemoved bool) int {
	total := len(p.Added) + len(p.Updated) + len(p.CreatedDirectories)
	if deleteRemoved || p.SyncPath.Enforced {
		total += len(p.Removed)
	}

	return total
}

// Plan is the outstanding work across every sync path.
type Plan struct {
	Paths []PathPlan
}

// Empty reports whether there is nothing to do.
func (p Plan) Empty(deleteRemoved bool) bool {
	return p.Changes(deleteRemoved) == 0
}

// Changes is the total number of actions across every path.
func (p Plan) Changes(deleteRemoved bool) int {
	total := 0
	for _, path := range p.Paths {
		total += path.Changes(deleteRemoved)
	}

	return total
}

// Download is one file to fetch, with the hash the server offered it under.
type Download struct {
	Path string

	// SyncPath is the path this file was listed under, so a stale hash can be asked about again
	// without re-listing the whole server.
	SyncPath string

	// Hash is what the finished download must come to. Empty when the server advertised none,
	// which the contract defines as "the server could not read this file" — there is nothing to
	// check against, and treating it as a mismatch would make the file undownloadable for good.
	Hash string
}

// Downloads are every file to fetch, across every path.
func (p Plan) Downloads() []Download {
	var files []Download
	for _, path := range p.Paths {
		for _, file := range path.Added {
			files = append(files, Download{Path: file, SyncPath: path.SyncPath.Path, Hash: path.Hashes[file]})
		}

		for _, file := range path.Updated {
			files = append(files, Download{Path: file, SyncPath: path.SyncPath.Path, Hash: path.Hashes[file]})
		}
	}

	return files
}

// DownloadPaths are the paths alone, for reporting.
func (p Plan) DownloadPaths() []string {
	downloads := p.Downloads()

	paths := make([]string, 0, len(downloads))
	for _, download := range downloads {
		paths = append(paths, download.Path)
	}

	return paths
}

// Deletions are every file to remove. An enforced path deletes whatever the policy says.
func (p Plan) Deletions(deleteRemoved bool) []string {
	var files []string
	for _, path := range p.Paths {
		if deleteRemoved || path.SyncPath.Enforced {
			files = append(files, path.Removed...)
		}
	}

	return files
}

// Directories are every empty directory to create.
func (p Plan) Directories() []string {
	var directories []string
	for _, path := range p.Paths {
		directories = append(directories, path.CreatedDirectories...)
	}

	return directories
}

// FullWipes lists the paths the server advertised as completely empty, refused or not.
func (p Plan) FullWipes() []PathPlan {
	var wipes []PathPlan
	for _, path := range p.Paths {
		if path.FullWipe > 0 {
			wipes = append(wipes, path)
		}
	}

	return wipes
}

// Skipped is every protected file that would otherwise have changed.
func (p Plan) Skipped() []string {
	var skipped []string
	for _, path := range p.Paths {
		skipped = append(skipped, path.Skipped...)
	}

	return skipped
}

// Options control the comparison.
type Options struct {
	// GameRoot is where relative paths resolve, used to skip creating directories already present.
	GameRoot string

	// AllowFullPathWipes obeys a server that lists nothing under a sync path. Off by default: an
	// empty listing usually means the path is misconfigured server-side.
	AllowFullPathWipes bool

	// Protected are game-root-relative paths never to touch, such as the running executable.
	Protected map[string]struct{}

	// Uninstalling are sync paths to take out rather than keep in step, keyed by path.
	Uninstalling map[string]struct{}

	// Installed vouches for which files NarcoNet put where. Consulted only for an uninstalling
	// path, where "the server does not list it" stops meaning "it should go" — the server is not
	// being asked about that path at all, so everything under it looks removable and most of it may
	// be the player's.
	Installed *installed.Record
}

func (o Options) isUninstalling(syncPath string) bool {
	if o.Uninstalling == nil {
		return false
	}

	_, uninstalling := o.Uninstalling[syncPath]

	return uninstalling
}

func (o Options) isProtected(relativePath string) bool {
	if o.Protected == nil {
		return false
	}

	_, protected := o.Protected[fileset.Key(relativePath)]

	return protected
}

// Build compares the local and remote file sets and returns the outstanding work.
func Build(syncPaths []api.SyncPath, local, remote *fileset.ByPath, options Options) Plan {
	plan := Plan{Paths: make([]PathPlan, 0, len(syncPaths))}

	for _, syncPath := range syncPaths {
		plan.Paths = append(plan.Paths, buildPath(syncPath, local, remote, options))
	}

	return plan
}

func buildPath(syncPath api.SyncPath, local, remote *fileset.ByPath, options Options) PathPlan {
	localFiles := local.GetOrEmpty(syncPath.Path)
	remoteFiles, remoteListed := remote.Get(syncPath.Path)
	if !remoteListed {
		remoteFiles = fileset.New()
	}

	plan := PathPlan{SyncPath: syncPath, Hashes: map[string]string{}}

	if options.isUninstalling(syncPath.Path) {
		return buildUninstall(plan, localFiles, options)
	}

	for _, entry := range remoteFiles.Entries() {
		if entry.File.Directory {
			// Only directories genuinely absent from disk.
			if !localFiles.Has(entry.Path) && !directoryExists(options.GameRoot, entry.Path) {
				plan.CreatedDirectories = append(plan.CreatedDirectories, entry.Path)
			}

			continue
		}

		// An empty hash is the server saying it could not read the file. Nothing to compare
		// against and nothing to download, so the local copy stays as it is. The entry is still
		// listed, which keeps it out of the removals below.
		if entry.File.Hash == "" {
			continue
		}

		existing, held := localFiles.Get(entry.Path)
		switch {
		case held && existing.File.Hash == entry.File.Hash:
			// Already in step.
		case options.isProtected(entry.Path):
			plan.Skipped = append(plan.Skipped, entry.Path)
		case !held:
			plan.Added = append(plan.Added, entry.Path)
			plan.Hashes[entry.Path] = entry.File.Hash
		default:
			plan.Updated = append(plan.Updated, entry.Path)
			plan.Hashes[entry.Path] = entry.File.Hash
		}
	}

	for _, entry := range localFiles.Entries() {
		if remoteFiles.Has(entry.Path) {
			continue
		}

		if options.isProtected(entry.Path) {
			plan.Skipped = append(plan.Skipped, entry.Path)
			continue
		}

		plan.Removed = append(plan.Removed, entry.Path)
	}

	applyFullWipeGuard(&plan, localFiles, remoteFiles, options.AllowFullPathWipes)

	return plan
}

// buildUninstall works out what to take out of a path that is being removed rather than kept in
// step — unticked by the player, or retired by the server.
//
// The full-wipe guard does not apply here, and must not: an empty listing is exactly what this case
// looks like, and the guard exists to refuse that when it means the server has lost its files. The
// record is what tells the two apart, and it is also what keeps the player's own mods: a file
// NarcoNet never installed is not NarcoNet's to delete, however it got there.
func buildUninstall(plan PathPlan, localFiles *fileset.Set, options Options) PathPlan {
	plan.Uninstalling = true

	for _, entry := range localFiles.Entries() {
		switch {
		case options.isProtected(entry.Path):
			plan.Skipped = append(plan.Skipped, entry.Path)
		case options.Installed.Owns(plan.SyncPath.Path, entry.Path):
			plan.Removed = append(plan.Removed, entry.Path)
		default:
			plan.Kept = append(plan.Kept, entry.Path)
		}
	}

	return plan
}

// applyFullWipeGuard drops the removals for a sync path the server listed as completely empty,
// which usually means it is misconfigured there rather than emptied on request. A path still
// listing some files is a normal cleanup. Mirrors Sync.FindFullWipes.
func applyFullWipeGuard(plan *PathPlan, localFiles, remoteFiles *fileset.Set, allow bool) {
	if len(plan.Removed) == 0 || remoteFiles.Len() > 0 || localFiles.Len() == 0 {
		return
	}

	plan.FullWipe = len(plan.Removed)
	if allow {
		return
	}

	plan.WipeRefused = true
	plan.Removed = nil
}

func directoryExists(gameRoot, relativePath string) bool {
	info, err := os.Stat(filepath.Join(gameRoot, filepath.FromSlash(relativePath)))

	return err == nil && info.IsDir()
}
