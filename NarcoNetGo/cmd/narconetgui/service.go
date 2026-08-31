package main

import (
	"context"
	"encoding/json"
	"errors"
	"sync"

	"github.com/wailsapp/wails/v3/pkg/application"

	"gitlab.com/flir063-spt/narconet/narconetgo/internal/client"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/clr"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/compat"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/gameroot"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/runner"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/secret"
)

// FilesDroppedEvent is what the frontend listens on for archives dropped onto the window.
const FilesDroppedEvent = "narconet:files-dropped"

// NarcoNetService is what the Elm frontend calls.
//
// A thin shell over what the console client already does: every decision belongs to the frontend, so
// this only ever fetches something or performs one operation.
type NarcoNetService struct {
	keys *secret.Store

	// options is the command line, environment and NarcoNet_Data/NarcoNetSync.ini, resolved once at
	// start-up exactly as the console client resolves them. This is what makes a per-server shortcut
	// pointing at the window work at all.
	options runner.Options

	// chosen is the server picked in the window this session, by ServerID. Never written to disk:
	// a shortcut is how a choice is made to last.
	chosen string

	// app is how a long-running call reports progress: a sync says what it is doing as it goes,
	// rather than only when it is over.
	app *application.App

	// One sync at a time. Two over one install would race each other over every file they both
	// wanted.
	running sync.Mutex
	syncing bool
	cancel  context.CancelFunc

	// answers carries the window's reply to a run that stopped to ask. Buffered by one so an answer
	// that arrives a moment before the run waits for it is not lost.
	answers chan runner.Decision
}

// Server names the server this window is looking at, for the chrome to show.
//
// Servers() is what settles which one that is; this only puts a name to it.
func (s *NarcoNetService) Server() (string, error) {
	choice := s.Servers()

	for _, server := range choice.Servers {
		if server.ID == choice.Chosen {
			return server.Label, nil
		}
	}

	if choice.Reason != "" {
		return "", errors.New(choice.Reason)
	}

	return "", errors.New("no server settled yet")
}

// Mods is what the server has installed, as JSON the frontend decodes itself.
//
// Passed through rather than re-modelled in Go: the shape is the contract's, and a struct here would
// be a third copy of it to keep in step with the spec and the Elm.
func (s *NarcoNetService) Mods() (json.RawMessage, error) {
	server, err := s.selected()
	if err != nil {
		return nil, err
	}

	api, err := client.New(client.Options{ServerURL: server, Version: runner.Version})
	if err != nil {
		return nil, err
	}

	return api.Mods(context.Background())
}

// Authenticate checks a key against the server and remembers it if the server accepts it.
//
// Checked before storing, so a mistyped key is refused at the moment it is typed rather than at the
// next upload. Returns whether it will survive a restart: a Linux desktop with no Secret Service
// running keeps it for the session only, and being told beats finding out.
func (s *NarcoNetService) Authenticate(key string) (map[string]any, error) {
	api, server, err := s.connect()
	if err != nil {
		return nil, err
	}

	capabilities, err := api.Capabilities(context.Background(), key)
	if err != nil {
		return nil, err
	}

	s.store().Set(server, key)

	return map[string]any{
		"capabilities": capabilities,
		"durable":      s.store().Durable(),
	}, nil
}

// SignedIn reports whether a key is already held for this server, and checks it still works.
//
// A key can be rotated on the server between one run and the next, so a stored one is worth no more
// than the server's word that it is still the right one.
func (s *NarcoNetService) SignedIn() (map[string]any, error) {
	api, server, err := s.connect()
	if err != nil {
		return nil, err
	}

	key, held := s.store().Get(server)
	if !held {
		return map[string]any{"signedIn": false}, nil
	}

	capabilities, err := api.Capabilities(context.Background(), key)
	if err != nil {
		// Whatever it was, this key is no use. Dropped rather than left to fail every later call.
		s.store().Forget(server)

		return map[string]any{"signedIn": false, "reason": err.Error()}, nil
	}

	return map[string]any{
		"signedIn":     true,
		"capabilities": capabilities,
		"durable":      s.store().Durable(),
	}, nil
}

// SignOut forgets the key for this server.
func (s *NarcoNetService) SignOut() error {
	_, server, err := s.connect()
	if err != nil {
		return err
	}

	s.store().Forget(server)

	return nil
}

// Choose opens the native picker, which is how an admin who would rather not drag files finds them.
func (s *NarcoNetService) Choose() ([]string, error) {
	return application.Get().Dialog.OpenFile().
		CanChooseFiles(true).
		CanChooseDirectories(false).
		SetTitle("Mod archives to install").
		AddFilter("Mod archives", "*.zip;*.7z").
		PromptForMultipleSelection()
}

// Upload stages an archive and returns the plan the admin agrees to. Nothing is installed here.
func (s *NarcoNetService) Upload(path string) (json.RawMessage, error) {
	api, _, key, err := s.authorised()
	if err != nil {
		return nil, err
	}

	sending := &throttle{}

	return api.UploadWithProgress(context.Background(), path, key, func(sent, total int64) {
		s.progress(sending, path, "sending", sent, total)
	})
}

// PreflightResult is what a local check of an archive found, before any of it is sent.
type PreflightResult struct {
	// Checked is false when the archive could not be read here, or the server would not say what it
	// needs to be judged against. Neither is a verdict, and a window must not present it as one.
	Checked bool `json:"checked"`

	// Incompatible are assemblies this SPT would refuse to load.
	Incompatible []compat.Incompatible `json:"incompatible"`

	// Refused are entries the server would refuse the whole archive over, which is a different and
	// blunter failure: nothing in it lands, whatever else it holds.
	Refused []compat.PathProblem `json:"refused"`

	// Read is false when the archive would not open here, or the walk stopped at its bounds.
	// Provides and Requires are then part of what it holds rather than all of it, and a caller must
	// not conclude anything is absent from them.
	Read bool `json:"read"`

	// Provides is what this archive would install, by the GUID a dependent names it with.
	Provides []compat.Provided `json:"provides"`

	// Requires is what those plugins need loaded before them. SPT's own modules are not in it:
	// whether this server is new enough for them is what Incompatible answers.
	Requires []compat.Required `json:"requires"`
}

// Preflight checks an archive against the server's SPT before uploading it.
//
// The server checks the same thing when the archive arrives, and that check is the one that counts —
// this one exists so a two hundred megabyte upload is not spent to be told a plugin cannot run
// there. Every assembly in the archive is read, both halves of a mod and every addon beside it.
func (s *NarcoNetService) Preflight(path string) (PreflightResult, error) {
	api, _, err := s.connect()
	if err != nil {
		return PreflightResult{}, err
	}

	// Where the files would go, first: it needs no SPT version and reads nothing, and an archive laid
	// out for somewhere else is refused whole rather than file by file.
	roots, err := api.UploadRoots(context.Background())
	if err == nil {
		// Whether casing matters is the server's to say: it depends on the filesystem it writes to,
		// not on the one this archive is sitting on. Silence means do not judge it.
		casing, _ := api.PathCasing(context.Background())

		refused, complete, err := compat.CheckPaths(path, roots, casing == "sensitive")
		if err == nil && complete && len(refused) > 0 {
			return PreflightResult{Checked: true, Refused: refused}, nil
		}
	}

	// A server too old to answer, or one that will not, leaves nothing to judge compatibility
	// against. What the archive declares is worth reading either way, so the read happens regardless
	// and Judged says whether the SPT half of it was asked.
	spt, err := api.SptVersion(context.Background())
	if err != nil {
		spt = ""
	}

	checking := &throttle{}

	found, err := compat.Inspect(path, spt, func(done, total int) {
		s.progress(checking, path, "checking", int64(done), int64(total))
	})

	if err != nil {
		// Unreadable here does not mean unreadable there. Not a verdict: it goes up, and the server
		// answers.
		return PreflightResult{}, nil
	}

	return PreflightResult{
		// A walk that stopped at its bounds saw only part of the archive, so it has not cleared it.
		Checked:      found.Complete && found.Judged,
		Incompatible: found.Incompatible,
		Read:         found.Complete,
		Provides:     found.Provides,
		Requires:     found.Requires,
	}, nil
}

// Apply installs a staged archive, after the admin has read what it would do.
func (s *NarcoNetService) Apply(id string) (json.RawMessage, error) {
	api, _, key, err := s.authorised()
	if err != nil {
		return nil, err
	}

	return api.Apply(context.Background(), id, key)
}

// Discard throws a staged archive away.
func (s *NarcoNetService) Discard(id string) error {
	api, _, key, err := s.authorised()
	if err != nil {
		return err
	}

	return api.Discard(context.Background(), id, key)
}

func (s *NarcoNetService) store() *secret.Store {
	if s.keys == nil {
		s.keys = secret.New()
	}

	return s.keys
}

// connect resolves the server and builds a client for it.
func (s *NarcoNetService) connect() (*client.Client, string, error) {
	server, err := s.selected()
	if err != nil {
		return nil, "", err
	}

	api, err := client.New(client.Options{ServerURL: server, Version: runner.Version})
	if err != nil {
		return nil, "", err
	}

	return api, server, nil
}

// authorised is connect plus the key, for the calls that cannot be made without one.
func (s *NarcoNetService) authorised() (*client.Client, string, string, error) {
	api, server, err := s.connect()
	if err != nil {
		return nil, "", "", err
	}

	key, held := s.store().Get(server)
	if !held {
		return nil, "", "", errors.New("no key is held for this server; sign in first")
	}

	return api, server, key, nil
}

// LocalVersions is what this machine has, for the paths the frontend asked about.
//
// Found tells absence from ignorance apart. Run from outside a game install there is nothing to
// compare against, and a window that said "you do not have this" would be inventing an answer.
type LocalVersions struct {
	Found bool   `json:"found"`
	Root  string `json:"root"`

	// Versions maps a game-root-relative path to what the file there declares. A path with nothing
	// on disk is absent from the map rather than empty, so the two cases stay apart.
	Versions map[string]string `json:"versions"`
}

// Versions reads what this install has at each of these game-root-relative paths.
//
// The paths come from the frontend, which got them from the server alongside each version — so this
// never has to work out which file holds a mod's version, only what the file it is handed says.
// That keeps the whole mod-grouping question on the server, where it is already solved and tested.
func (s *NarcoNetService) Versions(paths []string) (LocalVersions, error) {
	root, err := gameroot.Locate(s.options.GameDir)
	if err != nil {
		// Not an error to report: the window is useful without an install, and running it from
		// anywhere else is a supported way to look at a server.
		return LocalVersions{Versions: map[string]string{}}, nil
	}

	install := gameroot.Install{Root: root}
	found := LocalVersions{Found: true, Root: root, Versions: map[string]string{}}

	for _, path := range paths {
		// SafePath, not Path: these came off the wire, and one climbing out of the install would
		// have this reading files elsewhere on the disk.
		full, err := install.SafePath(path)
		if err != nil {
			continue
		}

		if version := declaredVersion(full); version != "" {
			found.Versions[path] = version
		}
	}

	return found, nil
}

// declaredVersion is what one file says its version is, or "" for one that is missing, unreadable,
// or says nothing.
//
// Each side asked the way the thing that loads it asks. A client plugin's version is the one in its
// [BepInPlugin], which is what BepInEx reads; a server mod's is the one in its IModMetadata, which is
// what SPT reads. Neither falls back to the assembly's own version, because that is a third number
// that agrees with neither and that most project files never set.
func declaredVersion(path string) string {
	if plugin, err := clr.Plugin(path); err == nil && plugin != nil {
		return plugin.Version
	}

	if declared, err := clr.ModMetadata(path); err == nil && declared != nil {
		return declared.Version
	}

	return ""
}

// SystemInfo is what the window can say about the two ends without being asked.
//
// The server's half is what it reports about itself, so the window shows the same values the checks
// are made against rather than a second opinion formed here.
type SystemInfo struct {
	// This end.
	ClientVersion string `json:"clientVersion"`
	InstallFound  bool   `json:"installFound"`
	InstallRoot   string `json:"installRoot"`

	// The other end. Empty where the server would not say, which is shown as such rather than
	// guessed at.
	Server      string   `json:"server"`
	ModVersion  string   `json:"modVersion"`
	SptVersion  string   `json:"sptVersion"`
	PathCasing  string   `json:"pathCasing"`
	UploadRoots []string `json:"uploadRoots"`

	// Reason explains an otherwise empty server half.
	Reason string `json:"reason,omitempty"`
}

// System gathers what both ends report, for the side panel.
func (s *NarcoNetService) System() SystemInfo {
	root, found := s.root()

	info := SystemInfo{
		ClientVersion: runner.Version,
		InstallFound:  found,
		InstallRoot:   root,
		UploadRoots:   []string{},
	}

	api, server, err := s.connect()
	if err != nil {
		info.Reason = err.Error()

		return info
	}

	info.Server = server

	ctx := context.Background()

	if version, err := api.Version(ctx); err == nil {
		info.ModVersion = version
	}

	if spt, err := api.SptVersion(ctx); err == nil {
		info.SptVersion = spt
	}

	if casing, err := api.PathCasing(ctx); err == nil {
		info.PathCasing = casing
	}

	if roots, err := api.UploadRoots(ctx); err == nil && roots != nil {
		info.UploadRoots = roots
	}

	return info
}
