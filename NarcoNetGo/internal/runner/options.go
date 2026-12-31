package runner

import (
	"errors"
	"fmt"
	"io/fs"
	"os"
	"path/filepath"
	"reflect"
	"strings"

	flags "github.com/jessevdk/go-flags"

	"gitlab.com/flir063-spt/narconet/narconetgo/internal/gameroot"
)

// ConfigFile is where per-install settings live. Under NarcoNet_Data because the executable sits in
// BepInEx/plugins, which a sync would overwrite.
const ConfigFile = "NarcoNet_Data/NarcoNetSync.ini"

// Options are the command line. Each also has an environment variable, which is how a headless
// container configures it, and a key of the same name in ConfigFile.
//
// A flag beats the environment, which beats the config file.
type Options struct {
	Server     string `long:"server" env:"NARCONET_SERVER" description:"Server URL, overriding the launcher entirely."`
	ServerName string `long:"server-name" env:"NARCONET_SERVER_NAME" description:"Which of the launcher's servers to sync against, by name or id."`
	GameDir    string `long:"game-dir" env:"NARCONET_GAME_DIR" description:"Game install root. Defaults to the folder this executable sits in."`
	Profile    string `long:"profile" env:"NARCONET_PROFILE" description:"Sync as this profile."`
	Player     string `long:"player" env:"NARCONET_PLAYER" description:"SPT profile ID, to get the mods of your group."`

	DryRun bool `long:"dry-run" short:"n" env:"NARCONET_DRY_RUN" description:"Report what would change without touching anything."`

	DeleteRemoved      *bool `long:"delete-removed" env:"NARCONET_DELETE_REMOVED" description:"Delete files the server no longer has. Defaults to the in-game plugin's setting."`
	AllowFullPathWipes *bool `long:"allow-full-path-wipes" env:"NARCONET_ALLOW_FULL_PATH_WIPES" description:"Obey a server that lists nothing at all for a sync path. Defaults to the in-game plugin's setting."`

	Chown string `long:"chown" env:"NARCONET_CHOWN" description:"Give created files to this uid:gid. Defaults to PUID/PGID when a container sets them. Ignored on Windows."`

	VerifyTLS bool `long:"verify-tls" env:"NARCONET_VERIFY_TLS" description:"Validate the server's certificate. Off by default: SPT generates a self-signed one per install."`
	Force     bool `long:"force" env:"NARCONET_FORCE" description:"Run even if the game looks like it is still open."`

	Concurrency int `long:"concurrency" env:"NARCONET_CONCURRENCY" default:"8" description:"Simultaneous downloads."`

	Quiet   bool `long:"quiet" short:"q" env:"NARCONET_QUIET" description:"Only report problems and the summary."`
	NoPause bool `long:"no-pause" env:"NARCONET_NO_PAUSE" description:"Do not wait for a keypress before exiting."`
	Version bool `long:"version" short:"V" description:"Print the version and exit."`
}

// ParseOptions reads the command line and environment, then fills any gaps from the config file in
// the install those pointed at.
func ParseOptions(arguments []string) (Options, error) {
	var options Options

	parser := flags.NewParser(&options, flags.Default)
	parser.LongDescription = "Syncs an SPT install against its server before the game starts, " +
		"while nothing holds the files open.\n\n" +
		"Every option can also be set through the environment variable shown above, or as a line " +
		"in " + ConfigFile + " — for example:\n\n" +
		"    server-name = My Server\n\n" +
		"A flag beats the environment, which beats the config file."

	if _, err := parser.ParseArgs(arguments); err != nil {
		return options, err
	}

	if options.Version {
		return options, nil
	}

	root, err := gameroot.Locate(options.GameDir)
	if err != nil {
		return options, err
	}

	options.GameDir = root

	if err := applyConfigFile(parser, filepath.Join(root, filepath.FromSlash(ConfigFile)), arguments); err != nil {
		return options, err
	}

	return options, nil
}

// applyConfigFile lets the config file supply anything the command line and environment did not.
func applyConfigFile(parser *flags.Parser, path string, arguments []string) error {
	contents, err := os.ReadFile(path)
	if errors.Is(err, fs.ErrNotExist) {
		return nil
	}

	if err != nil {
		return fmt.Errorf("reading %s: %w", path, err)
	}

	body := dropKeys(string(contents), environmentKeys())

	if err := flags.NewIniParser(parser).Parse(strings.NewReader(body)); err != nil {
		return fmt.Errorf("reading %s: %w", path, err)
	}

	// The ini parser overwrites what the command line set, so replay the arguments over the top.
	if _, err := parser.ParseArgs(arguments); err != nil {
		return err
	}

	return nil
}

// environmentKeys is the option names whose environment variable is set, so a container's
// configuration wins over a config file left in the install.
//
// An empty value counts as unset: that is how a wrapper neutralises an inherited variable.
func environmentKeys() map[string]bool {
	keys := map[string]bool{}
	fields := reflect.TypeOf(Options{})

	for index := range fields.NumField() {
		field := fields.Field(index)

		name, hasName := field.Tag.Lookup("long")
		variable, hasVariable := field.Tag.Lookup("env")

		if hasName && hasVariable && os.Getenv(variable) != "" {
			keys[name] = true
		}
	}

	return keys
}

// dropKeys removes the config file's lines for those options, leaving the rest.
func dropKeys(body string, keys map[string]bool) string {
	if len(keys) == 0 {
		return body
	}

	var kept []string

	for _, line := range strings.Split(body, "\n") {
		key, _, found := strings.Cut(strings.TrimSpace(line), "=")
		if found && keys[strings.TrimSpace(key)] {
			continue
		}

		kept = append(kept, line)
	}

	return strings.Join(kept, "\n")
}
