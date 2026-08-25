package gameroot

import (
	"encoding/json"
	"errors"
	"fmt"
	"io/fs"
	"os"
	"strings"
)

// LocalServerID is the built-in server. The launcher owns it in code and never writes it to the
// settings file, so a player who only uses it has an empty Servers list.
const LocalServerID = "1721162719"

// localServer mirrors SPTushonka.Core Server.Local.
var localServer = Server{Name: "Local Server", IPAddress: "127.0.0.1:6969", ServerID: LocalServerID}

// Server is one entry from the launcher's server list.
type Server struct {
	Name      string `json:"Name"`
	IPAddress string `json:"IpAddress"`
	ServerID  string `json:"ServerId"`
}

// URL is the backend address. The launcher stores a bare host:port and strips any scheme the player
// types, then always launches the game against https.
func (s Server) URL() string {
	return "https://" + s.IPAddress
}

// String describes a server for a chooser.
func (s Server) String() string {
	if s.Name == "" {
		return s.IPAddress
	}

	return fmt.Sprintf("%s (%s)", s.Name, s.IPAddress)
}

type preferredProfile struct {
	ServerID  string `json:"ServerId"`
	ProfileID string `json:"ProfileId"`
}

type launcherSettings struct {
	Servers          []Server          `json:"Servers"`
	PreferredProfile *preferredProfile `json:"PreferredProfile"`
}

// LocalServer is the built-in one, which is a candidate whether or not a launcher has ever run.
//
// Exported for a caller with no install to read a launcher out of: it must not fall back to reading
// one from wherever it happens to have been started.
func LocalServer() Server {
	return localServer
}

// Servers lists what the launcher offers: the built-in local server, then the player's own. Matches
// ConfigHelper.GetServers.
func (i Install) Servers() ([]Server, error) {
	settings, err := i.launcherSettings()
	if err != nil && !errors.Is(err, ErrNoLauncher) {
		return nil, err
	}

	return append([]Server{localServer}, settings.Servers...), nil
}

// ErrAmbiguousServer is returned when the launcher offers several servers and nothing says which.
var ErrAmbiguousServer = errors.New("more than one server is configured")

// AmbiguousServerError carries the choices, so a caller with a terminal can ask.
type AmbiguousServerError struct {
	Servers []Server
}

func (e *AmbiguousServerError) Error() string {
	return fmt.Sprintf("%s and the launcher has not recorded which one you last played on. "+
		"Pass --server-name or --server. %s", ErrAmbiguousServer, describe(e.Servers))
}

func (e *AmbiguousServerError) Unwrap() error { return ErrAmbiguousServer }

// SelectServer picks the server to sync against.
//
// A name or id given by the caller wins. Otherwise the last server the player launched with, which
// the launcher records as PreferredProfile. Failing both, a lone server is unambiguous and anything
// else is the player's call.
func (i Install) SelectServer(wanted string) (Server, error) {
	settings, err := i.launcherSettings()
	if err != nil && !errors.Is(err, ErrNoLauncher) {
		return Server{}, err
	}

	servers := append([]Server{localServer}, settings.Servers...)

	if wanted != "" {
		for _, server := range servers {
			if strings.EqualFold(server.Name, wanted) || server.ServerID == wanted {
				return server, nil
			}
		}

		return Server{}, fmt.Errorf("no server named %q in %s. %s", wanted, LauncherConfig, describe(servers))
	}

	if settings.PreferredProfile != nil && settings.PreferredProfile.ServerID != "" {
		for _, server := range servers {
			if server.ServerID == settings.PreferredProfile.ServerID {
				return server, nil
			}
		}
		// The player removed the server they last used; fall through rather than guessing.
	}

	if len(servers) == 1 {
		return servers[0], nil
	}

	return Server{}, &AmbiguousServerError{Servers: servers}
}

func describe(servers []Server) string {
	names := make([]string, 0, len(servers))
	for _, server := range servers {
		names = append(names, server.String())
	}

	return "Configured: " + strings.Join(names, ", ")
}

// ErrNoLauncher means the launcher has never run here, which is normal on a headless.
var ErrNoLauncher = errors.New("no launcher settings")

// HeadlessServer reads the address from the variables a Fika headless container already sets, so it
// needs no NarcoNet configuration of its own. Empty when they are not both present.
func HeadlessServer() string {
	host := strings.TrimSpace(os.Getenv("SERVER_URL"))
	port := strings.TrimSpace(os.Getenv("SERVER_PORT"))

	if host == "" || port == "" {
		return ""
	}

	host = strings.TrimPrefix(strings.TrimPrefix(host, "https://"), "http://")

	return "https://" + host + ":" + port
}

func (i Install) launcherSettings() (launcherSettings, error) {
	var settings launcherSettings

	contents, err := os.ReadFile(i.Path(LauncherConfig))
	if errors.Is(err, fs.ErrNotExist) {
		return settings, ErrNoLauncher
	}

	if err != nil {
		return settings, fmt.Errorf("reading %s: %w", LauncherConfig, err)
	}

	if err := json.Unmarshal(contents, &settings); err != nil {
		return settings, fmt.Errorf("parsing %s: %w", LauncherConfig, err)
	}

	// Older builds persisted the built-in server; ConfigHelper drops it on load and so do we, or it
	// would appear twice.
	kept := settings.Servers[:0]
	for _, server := range settings.Servers {
		if server.ServerID != LocalServerID {
			kept = append(kept, server)
		}
	}

	settings.Servers = kept

	return settings, nil
}
