// Package gameroot finds the install and reads the settings the in-game client already uses.
package gameroot

import (
	"errors"
	"fmt"
	"os"
	"path/filepath"
	"strings"
)

// Well-known locations inside a game install.
const (
	BepInExDir       = "BepInEx"
	ConfigDir        = "BepInEx/config"
	PluginDir        = "BepInEx/plugins/MadManBeavis-NarcoNet"
	PatcherDir       = "BepInEx/patchers/MadManBeavis-NarcoNet"
	DataDir          = "NarcoNet_Data"
	PendingUpdateDir = "NarcoNet_Data/PendingUpdates"
	PendingManifest  = "NarcoNet_Data/PendingUpdates.json"
	LocalExclusions  = "NarcoNet_Data/Exclusions.json"

	// InstalledRecord is what the server held, per sync path, after the last successful sync. It is
	// what licenses a removal for a path the server is no longer asked about — an unticked one, or
	// one it has retired. Shared with the in-game client, which reads and writes the same file.
	InstalledRecord = "NarcoNet_Data/InstalledFiles.json"

	// DeliveredRecord is what each server gave this player, shared with the in-game client as well.
	DeliveredRecord = "NarcoNet_Data/Delivered.json"

	// StoredSettings is what each server decides about mod settings, read by the patcher.
	StoredSettings = "NarcoNet_Data/Settings.json"

	LauncherConfig = "SPT_Runtime/user/Launcher/LauncherSettings.json"
	GameExecutable = "EscapeFromTarkov.exe"

	// FikaHeadlessPlugin is what makes an install a raid host. A glob: the file is versioned.
	FikaHeadlessPlugin = "BepInEx/plugins/Fika/Fika.Headless*"

	// PluginGUID is what BepInEx names the in-game plugin's settings file after.
	PluginGUID = "com.madmanbeavis.narconet"

	// HeadlessProfile is the profile name a raid host syncs as. Matches the in-game client's.
	HeadlessProfile = "headless"

	// OldExtension marks a file the in-game client renamed because it could not replace it.
	OldExtension = ".narconet_old"

	// PartExtension marks a download in progress. A finished one is renamed over its destination,
	// so anything still carrying this belongs to a run that was killed. Shared with the in-game
	// client (NarcoNetConstants.PartExtension) so either one's sweep clears the other's leavings.
	PartExtension = ".narconet_part"
)

// PluginSettingsFiles are the in-game plugin's own settings, which are per-install state and never
// sync.
//
// BepInEx names a settings file after the plugin GUID, so ours sits among the mod configs an admin
// may well want to distribute. It holds the player's F12 sync-path choices — and since those decide
// what is installed, letting the server overwrite or delete it would silently install mods a player
// declined and remove ones they asked for.
//
// Both names: releases up to 1.2.1 declared a suffixed GUID and those files are still on disk.
// Mirrors NarcoNetConstants.PluginSettingsFiles.
var PluginSettingsFiles = []string{
	ConfigDir + "/" + PluginGUID + ".cfg",
	ConfigDir + "/" + PluginGUID + ".client.cfg",
}

// SptClientFiles are what SPT itself installs under BepInEx. Never synced in either direction: a
// client that deleted these because its server does not have them could not start SPT again.
// Mirrors NarcoNetConstants.SptClientFiles.
var SptClientFiles = []string{
	"BepInEx/plugins/sptushonka",
	"BepInEx/patchers/sptushonka-prepatch.dll",
}

// maxSearchDepth caps the walk up from the executable.
const maxSearchDepth = 8

// ErrNotFound is returned when no game install can be identified.
var ErrNotFound = errors.New("could not find the game install")

// Locate resolves the game root.
//
// It walks up from the executable, not the working directory, which a Windows shortcut can set to
// anything.
func Locate(override string) (string, error) {
	if override != "" {
		resolved, err := filepath.Abs(override)
		if err != nil {
			return "", fmt.Errorf("resolving --game-dir %q: %w", override, err)
		}

		if !looksLikeGameRoot(resolved) {
			return "", fmt.Errorf("%w: %s has no %s directory", ErrNotFound, resolved, BepInExDir)
		}

		return resolved, nil
	}

	executable, err := Executable()
	if err != nil {
		return "", fmt.Errorf("finding this executable: %w", err)
	}

	directory := filepath.Dir(executable)
	for range maxSearchDepth {
		if looksLikeGameRoot(directory) {
			return directory, nil
		}

		parent := filepath.Dir(directory)
		if parent == directory {
			break
		}

		directory = parent
	}

	return "", fmt.Errorf(
		"%w above %s — run it from the NarcoNet folder in your game install, or pass --game-dir",
		ErrNotFound, filepath.Dir(executable))
}

// looksLikeGameRoot reports whether a directory holds a BepInEx install.
func looksLikeGameRoot(directory string) bool {
	info, err := os.Stat(filepath.Join(directory, BepInExDir))

	return err == nil && info.IsDir()
}

// Install is a located game root.
type Install struct {
	Root string
}

// Path resolves a game-root-relative path.
//
// For paths this client builds itself. For one the server named, use SafePath.
func (i Install) Path(relative string) string {
	return filepath.Join(i.Root, filepath.FromSlash(relative))
}

// SafePath resolves a game-root-relative path the server named, and refuses one that lands outside
// the install.
//
// Sync path lists are validated when they arrive, but the file names inside a hash listing were not
// — they went straight to filepath.Join, which cleans away any "../" it is handed and leaves the
// result pointing wherever those segments led. A client trusts its own server, but "trusted" has to
// stop at the edge of the game folder: nothing NarcoNet syncs lives outside it.
func (i Install) SafePath(relative string) (string, error) {
	resolved := i.Path(relative)

	within, err := filepath.Rel(i.Root, resolved)
	if err != nil {
		return "", fmt.Errorf("resolving %q against the install: %w", relative, err)
	}

	// "." is the game root itself, which nothing should be asked to write or delete.
	// filepath.IsAbs(within) catches Windows volume-qualified paths (e.g. "C:\...") that
	// filepath.Join embeds under i.Root and filepath.Rel returns verbatim.
	if within == "." || within == ".." || strings.HasPrefix(within, ".."+string(os.PathSeparator)) || filepath.IsAbs(within) {
		return "", &EscapesInstallError{Relative: relative, Root: i.Root}
	}

	return resolved, nil
}

// EscapesInstallError names a path the server asked for that is not inside the install.
type EscapesInstallError struct {
	Relative string
	Root     string
}

func (e *EscapesInstallError) Error() string {
	return fmt.Sprintf(
		"refusing to touch %q: it resolves outside the install at %q. The server should only ever "+
			"name paths inside the game folder", e.Relative, e.Root)
}

// Exists reports whether a game-root-relative path is present.
func (i Install) Exists(relative string) bool {
	_, err := os.Stat(i.Path(relative))

	return err == nil
}

// IsHeadless reports whether this install is a Fika raid host, by the plugin that makes it one. The
// in-game client asks BepInEx the same question; this runs before the game, so it reads the disk.
func (i Install) IsHeadless() bool {
	matches, err := filepath.Glob(i.Path(FikaHeadlessPlugin))

	return err == nil && len(matches) > 0
}

// GameExecutableIsLocked reports whether the game executable cannot be opened for writing, which is
// what a running game looks like. A hint, not proof — a read-only install looks the same.
func (i Install) GameExecutableIsLocked() bool {
	handle, err := os.OpenFile(i.Path(GameExecutable), os.O_WRONLY, 0)
	if err != nil {
		return !errors.Is(err, os.ErrNotExist)
	}

	_ = handle.Close()

	return false
}
