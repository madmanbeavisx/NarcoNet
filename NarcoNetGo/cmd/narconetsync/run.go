package main

import (
	"context"
	"errors"
	"fmt"
	"os"
	"path/filepath"
	"strings"

	"gitlab.com/flir063-spt/narconet/narconetgo/internal/api"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/apply"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/client"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/fileset"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/gameroot"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/glob"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/hashing"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/syncplan"
)

func run(ctx context.Context, options Options) error {
	install := gameroot.Install{Root: options.GameDir}
	out := newReporter(options.Quiet)

	out.headingf("NarcoNetSync %s", version)
	out.detailf("install: %s", install.Root)

	if install.GameExecutableIsLocked() && !options.Force {
		return fmt.Errorf(
			"%s cannot be opened for writing, which usually means the game is still running.\n"+
				"Close it and run this again, or pass --force if you are sure",
			gameroot.GameExecutable)
	}

	settings, err := install.ReadClientSettings()
	if err != nil {
		return err
	}

	if settings.Source != "" {
		out.detailf("settings: %s", settings.Source)
	} else {
		out.detail("settings: none yet, using the server's defaults")
	}

	deleteRemoved := settings.DeleteRemovedFiles
	if options.DeleteRemoved != nil {
		deleteRemoved = *options.DeleteRemoved
	}

	allowWipes := settings.AllowFullPathWipes
	if options.AllowFullPathWipes != nil {
		allowWipes = *options.AllowFullPathWipes
	}

	serverURL, err := resolveServer(ctx, install, options, out)
	if err != nil {
		return err
	}

	// NARCONET_PROFILE reaches this through the option's env tag, the same variable the in-game
	// plugin reads. Explicit beats inferred, as it does there: an admin who names a profile means
	// it, even on a raid host.
	profile := strings.TrimSpace(options.Profile)
	if profile == "" && install.IsHeadless() {
		profile = gameroot.HeadlessProfile
		out.detailf("profile: %s (inferred, this install has the Fika headless plugin)", profile)
	}

	owner, err := resolveOwner(options, out)
	if err != nil {
		return err
	}

	protected := apply.ProtectedSet(apply.SelfPath(install))
	applier := &apply.Applier{
		Install:     install,
		Concurrency: options.Concurrency,
		Protected:   protected,
		Owner:       owner,
	}

	if err := resumeStagedUpdate(applier, out, options.DryRun); err != nil {
		return err
	}

	narconet, err := client.New(client.Options{
		ServerURL: serverURL,
		Profile:   profile,
		Version:   version,
		VerifyTLS: options.VerifyTLS,
	})
	if err != nil {
		return err
	}

	applier.Client = narconet

	serverVersion, err := narconet.Version(ctx)
	if err != nil {
		return err
	}

	// Below the server's minimum it serves the NarcoNet plugin folder and nothing else, so this run
	// updates the in-game plugin and syncs no mods. Worth saying outright, because otherwise it
	// looks like the server lost its whole mod list.
	//
	// This binary cannot replace itself — it protects its own executable, and the in-game client is
	// what swaps it out — so unlike the plugin it does not become current by running. Say what to do
	// about it rather than letting it gate every run from here on.
	if tooOldForServer(version) {
		out.warnf(
			"this client is %s, older than the %s the server expects: it is being served the NarcoNet "+
				"plugin only, so no mods will sync. Start the game once to let the in-game client replace "+
				"%s, or update it by hand.",
			version, minimumCompatibleClient, filepath.Base(selfExecutable()))
	} else if serverVersion != version {
		out.warnf("the server runs NarcoNet %s and this client is %s", serverVersion, version)
	}

	syncPaths, err := narconet.SyncPaths(ctx)
	if err != nil {
		return err
	}

	if err := validateSyncPaths(install, syncPaths); err != nil {
		return err
	}

	out.describeProfile(profile, narconet.AppliedProfile())

	if err := refuseUnprofiledHeadless(install, profile, narconet.AppliedProfile()); err != nil {
		return err
	}

	enabled := enabledPaths(syncPaths, settings)
	if len(enabled) == 0 {
		out.heading("Nothing to sync: every sync path is switched off.")
		return nil
	}

	remoteExclusions, err := narconet.Exclusions(ctx)
	if err != nil {
		return err
	}

	localExclusions, err := install.ReadLocalExclusions()
	if err != nil {
		return err
	}

	exclusions, err := compileExclusions(remoteExclusions, localExclusions)
	if err != nil {
		return err
	}

	// The server's list only: a local exclusion does not apply to an enforced path, and by here a
	// removal has lost which path it came from.
	applier.Excluded = exclusions.Remote

	if swept, err := applier.SweepTransient(pathStrings(enabled)); err != nil {
		out.warnf("could not clear leftover %s files: %v", gameroot.OldExtension, err)
	} else if swept > 0 {
		out.detailf("cleared %d leftover %s file(s)", swept, gameroot.OldExtension)
	}

	hasher := &hashing.Hasher{GameRoot: install.Root, Concurrency: options.Concurrency}

	local, err := hasher.HashLocal(ctx, enabled, exclusions)
	if err != nil {
		return fmt.Errorf("hashing the install: %w", err)
	}

	out.detailf("hashed %d local file(s) across %d sync path(s)", local.Total(), len(enabled))

	remoteHashes, err := narconet.Hashes(ctx, pathStrings(enabled))
	if err != nil {
		return err
	}

	remote := filterRemote(fileset.FromRemote(remoteHashes), enabled, exclusions)
	out.detailf("the server lists %d file(s)", remote.Total())

	plan := syncplan.Build(enabled, local, remote, syncplan.Options{
		GameRoot:           install.Root,
		AllowFullPathWipes: allowWipes,
		Protected:          protected,
	})

	out.describePlan(plan, deleteRemoved)

	if plan.Empty(deleteRemoved) {
		out.heading("Already in step with the server.")
		return nil
	}

	if options.DryRun {
		out.heading("Dry run: nothing was changed.")
		return nil
	}

	applier.OnProgress = out.progress

	result, err := applier.Apply(ctx, plan, deleteRemoved)
	if err != nil {
		return err
	}

	out.describeResult(result)

	return nil
}

// resolveOwner works out who created files should belong to.
//
// The game runs as root in a headless container, so everything it writes into a bind mount lands as
// root on the host. What this process creates does not have to: --chown says so outright, and
// PUID/PGID are what a compose file has already said about who owns the install.
func resolveOwner(options Options, out *reporter) (*apply.Owner, error) {
	var (
		owner *apply.Owner
		err   error
	)

	if spec := strings.TrimSpace(options.Chown); spec != "" {
		if owner, err = apply.ParseOwner(spec); err != nil {
			return nil, fmt.Errorf("--chown: %w", err)
		}
	} else if owner, err = apply.OwnerFromEnv(os.Getenv); err != nil {
		return nil, err
	}

	if owner == nil {
		return nil, nil
	}

	if !apply.OwnershipSupported {
		out.detailf("owner: ignoring %s, files have no owner on this platform", owner)
		return nil, nil
	}

	out.detailf("owner: created files are given to %s", owner)

	return owner, nil
}

// resumeStagedUpdate applies an update the in-game client staged but never got to apply.
func resumeStagedUpdate(applier *apply.Applier, out *reporter, dryRun bool) error {
	if dryRun {
		return nil
	}

	pending, err := applier.ResumePending()
	if err != nil {
		return err
	}

	if pending.Applied() {
		out.detailf("applied a staged update from a previous session: %d file(s) copied, %d created, %d removed",
			pending.FilesCopied, pending.DirsCreated, pending.FilesRemoved)
	}

	for _, kept := range pending.Kept {
		out.detailf("left %s alone: it is excluded, or something has written to it since", kept)
	}

	for _, problem := range pending.Problems {
		out.warn(problem)
	}

	return nil
}

// enabledPaths drops the sync paths the player switched off. An enforced path always stays.
func enabledPaths(syncPaths []api.SyncPath, settings gameroot.ClientSettings) []api.SyncPath {
	enabled := make([]api.SyncPath, 0, len(syncPaths))
	for _, syncPath := range syncPaths {
		if settings.PathEnabled(strings.ToLower(syncPath.Name), syncPath.Enabled, syncPath.Enforced) {
			enabled = append(enabled, syncPath)
		}
	}

	return enabled
}

// validateSyncPaths refuses a list holding a path that is not inside the install. The in-game client
// has always done this (ClientInitializationService.ValidateSyncPaths); this client did not, so a
// sync path of "../.." would have had the walk hashing, and the sweep deleting, outside the game
// folder.
//
// Fatal rather than a skip, unlike a single bad file name: every later step is built on this list,
// so one bad entry means the comparison itself is wrong.
func validateSyncPaths(install gameroot.Install, syncPaths []api.SyncPath) error {
	for _, syncPath := range syncPaths {
		if _, err := install.SafePath(syncPath.Path); err != nil {
			return fmt.Errorf("the server sent an unusable sync path: %w", err)
		}
	}

	return nil
}

func pathStrings(syncPaths []api.SyncPath) []string {
	paths := make([]string, 0, len(syncPaths))
	for _, syncPath := range syncPaths {
		paths = append(paths, syncPath.Path)
	}

	return paths
}

func compileExclusions(remote, local []string) (hashing.Exclusions, error) {
	remoteMatcher, err := glob.NewMatcher(remote)
	if err != nil {
		return hashing.Exclusions{}, fmt.Errorf("compiling the server's exclusions: %w", err)
	}

	localMatcher, err := glob.NewMatcher(local)
	if err != nil {
		return hashing.Exclusions{}, fmt.Errorf("compiling %s: %w", gameroot.LocalExclusions, err)
	}

	return hashing.Exclusions{Remote: remoteMatcher, Local: localMatcher}, nil
}

// filterRemote drops excluded files from the server's listing, mirroring
// NarcoPlugin.FilterRemoteModFiles. Local exclusions only exist client-side.
func filterRemote(remote *fileset.ByPath, syncPaths []api.SyncPath, exclusions hashing.Exclusions) *fileset.ByPath {
	filtered := fileset.NewByPath()

	for _, syncPath := range syncPaths {
		files, listed := remote.Get(syncPath.Path)
		if !listed {
			continue
		}

		kept := fileset.New()
		for _, entry := range files.Entries() {
			if exclusions.Remote.Matches(entry.Path) {
				continue
			}

			if !syncPath.Enforced && exclusions.Local.Matches(entry.Path) {
				continue
			}

			kept.Add(entry.Path, entry.File)
		}

		filtered.Set(syncPath.Path, kept)
	}

	return filtered
}

// resolveServer works out which server to sync against.
//
// The launcher is the normal source. A headless has never run it, so the address comes from the
// variables its container already sets — and the built-in 127.0.0.1 default would be wrong there.
func resolveServer(ctx context.Context, install gameroot.Install, options Options, out *reporter) (string, error) {
	if options.Server != "" {
		out.detailf("server: %s", options.Server)
		return options.Server, nil
	}

	if !install.Exists(gameroot.LauncherConfig) {
		if headless := gameroot.HeadlessServer(); headless != "" {
			out.detailf("server: %s (from SERVER_URL and SERVER_PORT)", headless)
			return headless, nil
		}
	}

	server, err := install.SelectServer(options.ServerName)

	var ambiguous *gameroot.AmbiguousServerError
	if errors.As(err, &ambiguous) {
		server, err = chooseServer(ctx, ambiguous)
	}

	if err != nil {
		return "", err
	}

	out.detailf("server: %s", server)

	return server.URL(), nil
}

// refuseUnprofiledHeadless stops a raid host syncing when the server did not apply its profile.
//
// Without it the server serves the base configuration, which is every client-side mod a player gets
// — including ones that stop a headless hosting raids. NarcoNet cannot know which, so it stops
// rather than guessing. Syncing nothing leaves the machine as it was: out of date and obviously so,
// rather than quietly broken mid-raid.
//
// Only a raid host is at risk; a player client falling back to the base configuration gets the mods
// it wanted anyway. Defining the profile is the only way forward — what goes in it is the admin's
// business, but there has to be one.
func refuseUnprofiledHeadless(install gameroot.Install, requested, applied string) error {
	if requested == "" || strings.EqualFold(requested, applied) {
		return nil
	}

	if !install.IsHeadless() && !strings.EqualFold(requested, gameroot.HeadlessProfile) {
		return nil
	}

	return fmt.Errorf(
		"the server did not apply the %q profile, which is what keeps client-only mods off a raid host.\n"+
			"Nothing has been synced — syncing without it would deliver every mod a player gets, including ones\n"+
			"that stop a headless hosting raids.\n"+
			"Add a %q profile to the server's config.yaml — a config generated by this version ships one you can copy",
		requested, gameroot.HeadlessProfile)
}
