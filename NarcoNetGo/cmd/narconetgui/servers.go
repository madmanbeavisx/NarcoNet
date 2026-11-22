package main

import (
	"context"
	"errors"
	"fmt"

	"gitlab.com/flir063-spt/narconet/narconetgo/internal/gameroot"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/shortcut"
)

// shortcutLabel is what the window's own launchers are called, so a player holding one of these and
// one of the console client's can tell them apart.
const shortcutLabel = "NarcoNet"

// Server is one candidate, for the window to list.
type Server struct {
	ID   string `json:"id"`
	Name string `json:"name"`

	// Label is how the console describes it — "Name (host:port)" — so both clients name a server
	// the same way.
	Label string `json:"label"`
	URL   string `json:"url"`
}

// ServerChoice is everything the window needs to settle which server it is looking at.
type ServerChoice struct {
	// InstallFound is false when this is not running inside a game install. Everything that needs
	// files on disk is off in that case, but a server can still be looked at.
	InstallFound bool   `json:"installFound"`
	Root         string `json:"root"`

	Servers []Server `json:"servers"`

	// Chosen is the one in use, empty when nothing has settled it and the window must ask.
	Chosen string `json:"chosen"`

	// Pinned means a flag, an environment variable or the config file decided — the case a
	// per-server shortcut creates. The window shows it and does not offer a choice, because
	// overriding what the shortcut said would make the shortcut a lie.
	Pinned bool `json:"pinned"`

	// Reason explains a Chosen that is empty.
	Reason string `json:"reason,omitempty"`
}

// Servers lists what this install could sync against, and says which is settled.
//
// The order is the console client's, which is `Install.SelectServer`: an explicit --server, then
// --server-name, then the config file, then whichever the launcher last recorded, then the only
// one there is. Where all of those come up empty the console asks at the terminal; here the window
// asks instead, which is the one step this has that the console does not.
func (s *NarcoNetService) Servers() ServerChoice {
	choice := ServerChoice{Servers: []Server{}}

	root, found := s.root()
	choice.InstallFound = found
	choice.Root = root

	// An explicit URL bypasses the launcher entirely, so there is nothing to list and nothing to
	// choose. This is how the window looks at a server it was never installed beside.
	if s.options.Server != "" {
		choice.Servers = []Server{{ID: s.options.Server, Name: s.options.Server, Label: s.options.Server, URL: s.options.Server}}
		choice.Chosen = s.options.Server
		choice.Pinned = true

		return choice
	}

	candidates, err := s.candidates()
	if err != nil {
		choice.Reason = err.Error()
	}

	for _, server := range candidates {
		choice.Servers = append(choice.Servers, describe(server))
	}

	if !found {
		// Nothing to select between and no launcher to ask, so the only candidate is the answer.
		choice.Chosen = gameroot.LocalServerID

		return choice
	}

	// Whatever the window was told to use, and whatever it has since been asked to use.
	wanted := s.options.ServerName
	if s.chosen != "" {
		wanted = s.chosen
	}

	server, err := (gameroot.Install{Root: root}).SelectServer(wanted)
	if err == nil {
		choice.Chosen = server.ServerID
		choice.Pinned = s.options.ServerName != "" && s.chosen == ""

		return choice
	}

	var ambiguous *gameroot.AmbiguousServerError
	if errors.As(err, &ambiguous) {
		choice.Reason = "your launcher knows more than one server and has not recorded which you last played on"

		return choice
	}

	choice.Reason = err.Error()

	return choice
}

// root is the located install, and whether there is one.
func (s *NarcoNetService) root() (string, bool) {
	root, err := gameroot.Locate(s.options.GameDir)

	return root, err == nil
}

// candidates is every server that could be picked here.
//
// With no install there is no launcher to read, and reading one relative to wherever the window was
// started would hand it somebody else's server list. The built-in local server is the whole list.
func (s *NarcoNetService) candidates() ([]gameroot.Server, error) {
	root, found := s.root()
	if !found {
		return []gameroot.Server{gameroot.LocalServer()}, nil
	}

	candidates, err := (gameroot.Install{Root: root}).Servers()
	if err != nil {
		return []gameroot.Server{gameroot.LocalServer()}, err
	}

	return candidates, nil
}

// ChooseServer settles which server the window is looking at, for the rest of this session.
//
// Held in memory rather than written anywhere. A saved default would pin the install to one server
// and quietly stop asking, which is hard to undo if you do not know it happened — the same reason
// the console client offers a shortcut instead. MakeShortcut is how a choice is made to last.
func (s *NarcoNetService) ChooseServer(id string) error {
	if _, err := s.serverByID(id); err != nil {
		return err
	}

	s.chosen = id

	return nil
}

// MakeShortcut writes a launcher for one server and returns where it landed.
//
// Points at this window rather than the console client: someone who picked a server in here wants
// to come back to here.
func (s *NarcoNetService) MakeShortcut(id string) (string, error) {
	server, err := s.serverByID(id)
	if err != nil {
		return "", err
	}

	// The .AppImage itself when run from one: its mount is gone the moment this window closes.
	executable, err := gameroot.Executable()
	if err != nil {
		return "", fmt.Errorf("working out where this executable is: %w", err)
	}

	name := server.Name
	if name == "" {
		name = server.ServerID
	}

	return shortcut.Create(context.Background(), shortcut.Target{
		Label:       shortcutLabel,
		Executable:  executable,
		ServerName:  name,
		Description: "Open NarcoNet for " + name,
	})
}

// ShortcutOffer is what the window should say about a launcher it could make here, since a .lnk on
// Windows and a script everywhere else are not the same thing and must not be described as one.
type ShortcutOffer struct {
	Question string `json:"question"`
	Noun     string `json:"noun"`
	Use      string `json:"use"`
}

// ShortcutFor describes what MakeShortcut would create, without creating it.
func (s *NarcoNetService) ShortcutFor(id string) (ShortcutOffer, error) {
	server, err := s.serverByID(id)
	if err != nil {
		return ShortcutOffer{}, err
	}

	name := server.Name
	if name == "" {
		name = server.ServerID
	}

	say := shortcut.Say(shortcut.Target{Label: shortcutLabel, ServerName: name})

	return ShortcutOffer{Question: say.Question, Noun: say.Noun, Use: say.Use}, nil
}

// serverByID finds a candidate by the id the window sent back.
func (s *NarcoNetService) serverByID(id string) (gameroot.Server, error) {
	candidates, err := s.candidates()
	if err != nil {
		return gameroot.Server{}, err
	}

	for _, server := range candidates {
		if server.ServerID == id {
			return server, nil
		}
	}

	return gameroot.Server{}, fmt.Errorf("no server here with id %q", id)
}

// selected is the server every call that talks to one should use.
func (s *NarcoNetService) selected() (string, error) {
	if s.options.Server != "" {
		return s.options.Server, nil
	}

	root, found := s.root()
	if !found {
		// A window opened beside a server on the same machine, or just pointed at one. Nothing on
		// disk to consult.
		return gameroot.LocalServer().URL(), nil
	}

	wanted := s.options.ServerName
	if s.chosen != "" {
		wanted = s.chosen
	}

	server, err := (gameroot.Install{Root: root}).SelectServer(wanted)
	if err != nil {
		return "", err
	}

	return server.URL(), nil
}

func describe(server gameroot.Server) Server {
	return Server{
		ID:    server.ServerID,
		Name:  server.Name,
		Label: server.String(),
		URL:   server.URL(),
	}
}
