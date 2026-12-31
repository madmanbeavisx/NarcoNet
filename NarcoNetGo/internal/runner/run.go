// Package runner brings an SPT install in step with its server.
//
// Frontend-agnostic on purpose: the run says what it is doing through a [Reporter] and asks what it
// cannot work out through a [Chooser], so a terminal and a window drive the same code.
package runner

import (
	"context"
	"errors"
	"fmt"
	"os"
	"path/filepath"
	"slices"
	"strings"

	"gitlab.com/flir063-spt/narconet/narconetgo/internal/api"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/apply"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/client"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/fileset"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/gameroot"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/glob"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/hashing"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/installed"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/syncplan"
)

// Version is stamped at build time. Here rather than in a command, because both the console runner
// and the window report it and neither owns it.
var Version = "0.0.0-dev"

// Run brings an install in step with its server.
//
// The reporter is told what is happening and the chooser is asked what cannot be worked out, so the
// same run drives a terminal or a window without knowing which it has.
func Run(ctx context.Context, options Options, out Reporter, ask Chooser, confirm Confirmer) error {
	install := gameroot.Install{Root: options.GameDir}

	out.Headingf("NarcoNetSync %s", Version)
	out.Fact("install", install.Root)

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
		out.Fact("settings", settings.Source)
	} else {
		out.Fact("settings", "none yet, using the server's defaults")
	}

	deleteRemoved := settings.DeleteRemovedFiles
	if options.DeleteRemoved != nil {
		deleteRemoved = *options.DeleteRemoved
	}

	allowWipes := settings.AllowFullPathWipes
	if options.AllowFullPathWipes != nil {
		allowWipes = *options.AllowFullPathWipes
	}

	serverURL, err := resolveServer(ctx, install, options, out, ask)
	if err != nil {
		return err
	}

	// NARCONET_PROFILE reaches this through the option's env tag, the same variable the in-game
	// plugin reads. Explicit beats inferred, as it does there: an admin who names a profile means
	// it, even on a raid host.
	profile := strings.TrimSpace(options.Profile)
	if profile == "" && install.IsHeadless() {
		profile = gameroot.HeadlessProfile
		out.Fact("profile", profile+" (inferred, this install has the Fika headless plugin)")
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
		PlayerID:  strings.TrimSpace(options.Player),
		Version:   Version,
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
	gated := tooOldForServer(Version)
	if gated {
		out.Warnf(
			"this client is %s, older than the %s the server expects: it is being served the NarcoNet "+
				"plugin only, so no mods will sync and nothing will be removed. Start the game once to let "+
				"the in-game client replace %s, or update it by hand.",
			Version, minimumCompatibleClient, filepath.Base(selfExecutable()))
	} else if serverVersion != Version {
		out.Warnf("the server runs NarcoNet %s and this client is %s", serverVersion, Version)
	}

	syncPaths, err := narconet.SyncPaths(ctx)
	if err != nil {
		return err
	}

	if err := validateSyncPaths(install, syncPaths); err != nil {
		return err
	}

	// The server puts a player in a group by who they are, so it is never the name asked for.
	if group := narconet.AppliedProfile(); narconet.PlayerKnown() && group != "" && !strings.EqualFold(group, profile) {
		out.Fact("group", group)
	} else {
		out.Profile(profile, group)
	}

	if err := refuseUnprofiledHeadless(install, profile, narconet.AppliedProfile()); err != nil {
		return err
	}

	if !options.DryRun {
		storeSettings(ctx, narconet, serverURL, options.Player, applier, out)
	}

	enabled := enabledPaths(syncPaths, settings)

	if skipped := optInNotTaken(syncPaths, enabled); len(skipped) > 0 {
		out.Warnf(
			"%d opt-in sync path(s) are not switched on here, so they will not sync: %s. "+
				"On a raid host, add them to its profile on the server — there is no F12 menu to tick.",
			len(skipped), strings.Join(skipped, ", "))
	}

	if len(enabled) == 0 {
		out.Heading("Nothing to sync: every sync path is switched off.")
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

	// A server without an ID is older than these rules, and one that gates this client is not saying
	// what it has.
	var rules *groupRules
	if !gated {
		rules = newGroupRules(install, narconet, applier, out)
	}

	remoteExclusions = rules.exclusions(remoteExclusions)

	exclusions, err := compileExclusions(remoteExclusions, localExclusions)
	if err != nil {
		return err
	}

	// The server's list only: a local exclusion does not apply to an enforced path, and by here a
	// removal has lost which path it came from.
	applier.Excluded = exclusions.Remote

	if swept, err := applier.SweepTransient(pathStrings(enabled)); err != nil {
		out.Warnf("could not clear leftover %s files: %v", gameroot.OldExtension, err)
	} else if swept > 0 {
		out.Detailf("cleared %d leftover %s file(s)", swept, gameroot.OldExtension)
	}

	// What NarcoNet put here last time. It is the only thing that can tell one of the player's own
	// mods from one NarcoNet installed, which is the question every uninstall turns on.
	recordPath := install.Path(gameroot.InstalledRecord)

	record, err := installed.Load(recordPath)
	if err != nil {
		// Empty vouches for nothing, so nothing gets removed on its say-so. Losing it costs a
		// cleanup; misreading it would cost the player their files.
		out.Warnf("%v — nothing will be uninstalled this run", err)
	}

	uninstalling := pathsToUninstall(syncPaths, enabled, record)
	if len(uninstalling) > 0 {
		out.Detailf("%d sync path(s) to uninstall: %s", len(uninstalling), strings.Join(pathStrings(uninstalling), ", "))
	}

	// The comparison spans both: paths kept in step, and paths on the way out.
	covered := pathSet(append(append([]api.SyncPath{}, enabled...), uninstalling...))

	hasher := &hashing.Hasher{GameRoot: install.Root, Concurrency: options.Concurrency}

	// Every advertised path is walked, in the order the server sent them, so that ownership is
	// decided the same way at both ends. Only the covered ones come back.
	local, err := hasher.HashLocal(ctx, syncPaths, exclusions, func(syncPath api.SyncPath) bool {
		_, active := covered[syncPath.Path]

		return active
	})
	if err != nil {
		return fmt.Errorf("hashing the install: %w", err)
	}

	out.Detailf("hashed %d local file(s) across %d sync path(s)", local.Total(), len(covered))

	// Preserves the server's longest-first order, which is what decides ownership.
	compared := make([]api.SyncPath, 0, len(covered))
	for _, syncPath := range syncPaths {
		if _, active := covered[syncPath.Path]; active {
			compared = append(compared, syncPath)
		}
	}

	remoteHashes, err := narconet.Hashes(ctx, pathStrings(enabled))
	if err != nil {
		return err
	}

	// Asked again, because the server's rules can change at any moment: a file that got its first one
	// after the first answer is missing from the listing, and would look like one the server dropped.
	// Both answers count, whichever way the rules changed.
	laterExclusions, err := narconet.Exclusions(ctx)
	if err != nil {
		return err
	}

	exclusions, err = compileExclusions(slices.Concat(remoteExclusions, rules.exclusions(laterExclusions)), localExclusions)
	if err != nil {
		return err
	}

	applier.Excluded = exclusions.Remote
	local = filterRemote(local, compared, exclusions)

	offered := fileset.FromRemote(remoteHashes)

	// Before the exclusions: a file the player excluded is still one the server offers them.
	lost := rules.apply(local, offered, syncPaths, enabled)

	remote := filterRemote(offered, enabled, exclusions)
	out.Detailf("the server lists %d file(s)", remote.Total())

	plan := syncplan.Build(compared, local, remote, syncplan.Options{
		GameRoot:           install.Root,
		AllowFullPathWipes: allowWipes,
		Protected:          protected,
		Uninstalling:       pathSet(uninstalling),
		Installed:          record,
	})

	if len(lost) > 0 {
		plan.Paths = append(plan.Paths, withoutGroup(lost, protected))
	}

	if gated {
		// The server narrowed what it serves to NarcoNet's own files, so everything it did not
		// mention is withheld rather than gone. Comparing against a deliberately partial list and
		// calling the difference a removal deletes every other mod on the install — which is what
		// this did until an unversioned build made it visible.
		//
		// Enforced paths are dropped too: the list is incomplete, not authoritative, so nothing in
		// it can license a deletion.
		plan = withoutRemovals(plan)
	}

	out.Plan(plan, deleteRemoved)

	if plan.Empty(deleteRemoved) {
		// Still noted, or a first-time file that was here already would come back once deleted.
		if !options.DryRun {
			rules.note(remote, nil)
		}

		out.Heading("Already in step with the server.")
		return nil
	}

	if options.DryRun {
		out.Heading("Dry run: nothing was changed.")
		return nil
	}

	decision, err := confirm.Confirm(ctx, plan, deleteRemoved)
	if err != nil {
		return err
	}

	if !decision.Proceed {
		out.Heading("Nothing was changed.")
		return nil
	}

	if decision.KeepDeleted {
		deleteRemoved = false
	}

	if decision.EnforcedOnly {
		// Filtered rather than compared again: the walk and the hashing are the expensive part and
		// they have already happened. Everything the decision can change is a subset of this plan.
		plan = enforcedOnly(plan)
		out.Detail("only the paths the server enforces will be changed")
	}

	if plan.Empty(deleteRemoved) {
		out.Heading("Nothing left to do once your choices were applied.")
		return nil
	}

	applier.OnProgress = out.Progress

	result, err := applier.Apply(ctx, plan, deleteRemoved)
	if err != nil {
		return err
	}

	out.Result(result)

	// Written only once the work is done, so a run that failed partway leaves the previous record
	// standing rather than claiming files it never installed.
	// Not rewritten from a narrowed listing. The record is what licenses a later removal, and one
	// rebuilt from NarcoNet's own files alone would forget every other mod it had installed — so the
	// updated client that comes next would refuse to clean up after them.
	if !gated {
		updateInstalledRecord(record, plan, remote, deleteRemoved)
		if err := installed.Save(recordPath, record, applier); err != nil {
			out.Warnf("could not record what was installed (%v). The next run will not be able to uninstall these.", err)
		}

		rules.note(remote, fetchedFiles(plan, result))
	}

	return nil
}

// pathsToUninstall lists the sync paths whose files should come out rather than be kept in step.
//
// Two ways in. The player unticked a path NarcoNet has synced before, so it is no longer asked
// about; or the server retired one, advertising it deliberately empty. A path NarcoNet has never
// synced is in neither list — there is nothing of ours under it, and a mod the player installed by
// hand is not ours to remove just because the admin never offered it.
// withoutRemovals keeps the downloads and drops every deletion.
//
// For a plan built against a file list the server deliberately narrowed, where a file's absence says
// nothing about whether it should still be on disk.
func withoutRemovals(plan syncplan.Plan) syncplan.Plan {
	kept := make([]syncplan.PathPlan, 0, len(plan.Paths))

	for _, path := range plan.Paths {
		path.Removed = nil
		kept = append(kept, path)
	}

	return syncplan.Plan{Paths: kept}
}

// enforcedOnly drops every path the server does not pin, which is what declining the optional half
// of an update leaves behind.
func enforcedOnly(plan syncplan.Plan) syncplan.Plan {
	kept := make([]syncplan.PathPlan, 0, len(plan.Paths))

	for _, path := range plan.Paths {
		if path.SyncPath.Enforced {
			kept = append(kept, path)
		}
	}

	return syncplan.Plan{Paths: kept}
}

func pathsToUninstall(syncPaths, enabled []api.SyncPath, record *installed.Record) []api.SyncPath {
	active := pathSet(enabled)

	var uninstalling []api.SyncPath

	for _, syncPath := range syncPaths {
		_, isActive := active[syncPath.Path]

		switch {
		case syncPath.Retired:
			uninstalling = append(uninstalling, syncPath)
		case !isActive && record.Knows(syncPath.Path):
			uninstalling = append(uninstalling, syncPath)
		}
	}

	return uninstalling
}

// updateInstalledRecord brings the record in line with what the install now holds.
func updateInstalledRecord(
	record *installed.Record, plan syncplan.Plan, remote *fileset.ByPath, deleteRemoved bool,
) {
	for _, path := range plan.Paths {
		if path.Uninstalling {
			// Only forget a path once nothing of ours is left under it. A removal the deletion
			// policy held back is still ours, and forgetting it would strand those files forever.
			if deleteRemoved || path.SyncPath.Enforced {
				record.Forget(path.SyncPath.Path)
			}

			continue
		}

		// A refused wipe means the listing was not believable, so it must not become the record.
		if path.WipeRefused {
			continue
		}

		files, listed := remote.Get(path.SyncPath.Path)
		if !listed {
			continue
		}

		names := make([]string, 0, files.Len())
		for _, entry := range files.Entries() {
			names = append(names, entry.Path)
		}

		record.Set(path.SyncPath.Path, names)
	}
}

// pathSet keys sync paths for membership tests.
func pathSet(syncPaths []api.SyncPath) map[string]struct{} {
	set := make(map[string]struct{}, len(syncPaths))
	for _, syncPath := range syncPaths {
		set[syncPath.Path] = struct{}{}
	}

	return set
}

// resolveOwner works out who created files should belong to.
//
// The game runs as root in a headless container, so everything it writes into a bind mount lands as
// root on the host. What this process creates does not have to: --chown says so outright, and
// PUID/PGID are what a compose file has already said about who owns the install.
func resolveOwner(options Options, out Reporter) (*apply.Owner, error) {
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
		out.Detailf("owner: ignoring %s, files have no owner on this platform", owner)
		return nil, nil
	}

	switch apply.Wanted(*owner) {
	case apply.HandoverAlready:
		// The container already runs as the user it named. Nothing to hand over, and saying so beats
		// attempting a chown per file that would change nothing.
		out.Detailf("owner: already running as %s, nothing to hand over", owner)
		return nil, nil

	case apply.HandoverImpossible:
		// Only root can give a file to another user. Said once, up front, rather than as a failure
		// on the first file and a silence on the rest.
		out.Warnf(
			"cannot give created files to %s: this process runs as %s, and only root can change a "+
				"file's owner. Files will belong to %s. Run the container as %s, or drop the setting.",
			owner, apply.Whoami(), apply.Whoami(), owner)

		return nil, nil

	case apply.HandoverNeeded:
	}

	out.Detailf("owner: created files are given to %s", owner)

	return owner, nil
}

// resumeStagedUpdate applies an update the in-game client staged but never got to apply.
func resumeStagedUpdate(applier *apply.Applier, out Reporter, dryRun bool) error {
	if dryRun {
		return nil
	}

	pending, err := applier.ResumePending()
	if err != nil {
		return err
	}

	if pending.Applied() {
		out.Detailf("applied a staged update from a previous session: %d file(s) copied, %d created, %d removed",
			pending.FilesCopied, pending.DirsCreated, pending.FilesRemoved)
	}

	for _, kept := range pending.Kept {
		out.Detailf("left %s alone: it is excluded, or something has written to it since", kept)
	}

	for _, problem := range pending.Problems {
		out.Warn(problem)
	}

	return nil
}

// enabledPaths drops the sync paths the player switched off. An enforced path always stays.
func enabledPaths(syncPaths []api.SyncPath, settings gameroot.ClientSettings) []api.SyncPath {
	enabled := make([]api.SyncPath, 0, len(syncPaths))
	for _, syncPath := range syncPaths {
		if settings.PathEnabled(syncPath.Path, syncPath.Name, syncPath.Enabled, syncPath.Enforced) {
			enabled = append(enabled, syncPath)
		}
	}

	return enabled
}

// optInNotTaken lists paths the server offers but does not switch on, which nobody here has switched
// on either. A headless has no F12 menu, so on one of those this is every opt-in path the admin
// configured — worth naming, because otherwise the mod simply never appears and nothing says why.
func optInNotTaken(syncPaths, enabled []api.SyncPath) []string {
	taken := make(map[string]struct{}, len(enabled))
	for _, syncPath := range enabled {
		taken[syncPath.Path] = struct{}{}
	}

	var skipped []string

	for _, syncPath := range syncPaths {
		if _, ok := taken[syncPath.Path]; ok || syncPath.Enabled {
			continue
		}

		skipped = append(skipped, syncPath.Path)
	}

	return skipped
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
	// NarcoNet's own folder is off-limits to syncing, whatever the server says.
	//
	// It holds this install's state, not content: the record of what NarcoNet installed, updates
	// staged for the next restart, this client's settings. None of it exists on the server, so a
	// sync path covering the folder — and nothing stops an admin adding one — makes every file in
	// it a local file the server does not have, which is the definition of a removal. Losing the
	// installed-files record alone would quietly end this client's ability to uninstall anything.
	//
	// On the server's list rather than the local one, because a local exclusion does not apply to
	// an enforced path and this has to hold everywhere.
	// The in-game plugin's settings file goes with it. BepInEx keeps it among the mod configs an
	// admin may legitimately want to sync, and it holds the player's F12 choices — which decide what
	// is installed, so letting the server replace it would install mods they declined.
	// SPT's own plugins as well, in case the server is too old to exclude them under the names they
	// have had since 5.0.
	always := append([]string{gameroot.DataDir + "/"}, gameroot.PluginSettingsFiles...)
	always = append(always, gameroot.SptClientFiles...)

	remoteMatcher, err := glob.NewMatcher(append(always, remote...))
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
func resolveServer(
	ctx context.Context, install gameroot.Install, options Options, out Reporter, ask Chooser,
) (string, error) {
	if options.Server != "" {
		out.Fact("server", options.Server)
		return options.Server, nil
	}

	if !install.Exists(gameroot.LauncherConfig) {
		if headless := gameroot.HeadlessServer(); headless != "" {
			out.Fact("server", headless+" (from SERVER_URL and SERVER_PORT)")
			return headless, nil
		}
	}

	server, err := install.SelectServer(options.ServerName)

	var ambiguous *gameroot.AmbiguousServerError
	if errors.As(err, &ambiguous) {
		server, err = ask.ChooseServer(ctx, ambiguous)
	}

	if err != nil {
		return "", err
	}

	out.Fact("server", server.String())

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
			"Add a %q profile to the server's config.yaml — a config generated by this Version ships one you can copy",
		requested, gameroot.HeadlessProfile)
}
