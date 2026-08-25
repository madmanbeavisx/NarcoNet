package runner

import (
	"os"
	"path/filepath"
	"testing"
)

// A flag beats the environment, which beats the config file. The middle rule is the one that
// matters: a headless container sets environment variables, and a config file someone left in the
// install must not quietly win.

func installWithConfig(t *testing.T, body string) string {
	t.Helper()

	root := t.TempDir()
	if err := os.MkdirAll(filepath.Join(root, "BepInEx"), 0o755); err != nil {
		t.Fatalf("creating BepInEx: %v", err)
	}

	if body != "" {
		path := filepath.Join(root, filepath.FromSlash(ConfigFile))
		if err := os.MkdirAll(filepath.Dir(path), 0o755); err != nil {
			t.Fatalf("creating the config directory: %v", err)
		}

		if err := os.WriteFile(path, []byte(body), 0o644); err != nil {
			t.Fatalf("writing the config: %v", err)
		}
	}

	return root
}

func TestConfigFileSuppliesWhatIsNotGiven(t *testing.T) {
	root := installWithConfig(t, "server-name = FromFile\nconcurrency = 3\n")

	options, err := ParseOptions([]string{"--game-dir", root})
	if err != nil {
		t.Fatalf("parsing: %v", err)
	}

	if options.ServerName != "FromFile" || options.Concurrency != 3 {
		t.Errorf("got server-name=%q concurrency=%d, want the config file's values",
			options.ServerName, options.Concurrency)
	}
}

func TestAFlagBeatsTheConfigFile(t *testing.T) {
	root := installWithConfig(t, "server-name = FromFile\n")

	options, err := ParseOptions([]string{"--game-dir", root, "--server-name", "FromFlag"})
	if err != nil {
		t.Fatalf("parsing: %v", err)
	}

	if options.ServerName != "FromFlag" {
		t.Errorf("got %q, want the flag to win", options.ServerName)
	}
}

func TestTheEnvironmentBeatsTheConfigFile(t *testing.T) {
	root := installWithConfig(t, "server-name = FromFile\nprofile = fromfile\n")
	t.Setenv("NARCONET_SERVER_NAME", "FromEnv")

	options, err := ParseOptions([]string{"--game-dir", root})
	if err != nil {
		t.Fatalf("parsing: %v", err)
	}

	if options.ServerName != "FromEnv" {
		t.Errorf("got server-name=%q, want the environment to win", options.ServerName)
	}

	// Only the key the environment set is overridden; the rest of the file still applies.
	if options.Profile != "fromfile" {
		t.Errorf("got profile=%q, want the config file's value for a key the environment did not set",
			options.Profile)
	}
}

func TestAFlagBeatsTheEnvironment(t *testing.T) {
	root := installWithConfig(t, "")
	t.Setenv("NARCONET_SERVER_NAME", "FromEnv")

	options, err := ParseOptions([]string{"--game-dir", root, "--server-name", "FromFlag"})
	if err != nil {
		t.Fatalf("parsing: %v", err)
	}

	if options.ServerName != "FromFlag" {
		t.Errorf("got %q, want the flag to win", options.ServerName)
	}
}

func TestAnEmptyEnvironmentVariableDoesNotSuppressTheConfigFile(t *testing.T) {
	// A wrapper clears an inherited variable by setting it empty, which should mean "unset" rather
	// than "override the file with nothing".
	root := installWithConfig(t, "profile = fromfile\n")
	t.Setenv("NARCONET_PROFILE", "")

	options, err := ParseOptions([]string{"--game-dir", root})
	if err != nil {
		t.Fatalf("parsing: %v", err)
	}

	if options.Profile != "fromfile" {
		t.Errorf("got profile=%q, want the config file's value", options.Profile)
	}
}

func TestTheTriStateOptionsStayUnsetWhenNobodySaysAnything(t *testing.T) {
	// nil means "follow the in-game plugin's setting", which is not the same as false.
	options, err := ParseOptions([]string{"--game-dir", installWithConfig(t, "")})
	if err != nil {
		t.Fatalf("parsing: %v", err)
	}

	if options.DeleteRemoved != nil || options.AllowFullPathWipes != nil {
		t.Errorf("got delete-removed=%v allow-full-path-wipes=%v, want both unset",
			options.DeleteRemoved, options.AllowFullPathWipes)
	}
}

func TestATriStateOptionCanBeSetFromTheEnvironment(t *testing.T) {
	t.Setenv("NARCONET_DELETE_REMOVED", "false")

	options, err := ParseOptions([]string{"--game-dir", installWithConfig(t, "")})
	if err != nil {
		t.Fatalf("parsing: %v", err)
	}

	if options.DeleteRemoved == nil || *options.DeleteRemoved {
		t.Errorf("got %v, want an explicit false", options.DeleteRemoved)
	}
}
