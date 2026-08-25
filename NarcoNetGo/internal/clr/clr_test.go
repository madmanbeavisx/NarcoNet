package clr_test

import (
	"errors"
	"os"
	"path/filepath"
	"testing"

	"gitlab.com/flir063-spt/narconet/narconetgo/internal/clr"
)

// The same fixtures the C# reader is tested against. Two readers of one format that disagree are
// worse than one, so they are held to the same files and the same answers.
const (
	pluginFixture    = "../../../testdata/sample-plugin.dll"
	serverModFixture = "../../../testdata/sample-server-mod.dll"
)

func TestPluginReportsWhatThePlayerWouldRecognise(t *testing.T) {
	identity, err := clr.Plugin(pluginFixture)
	if err != nil {
		t.Fatalf("reading the fixture: %v", err)
	}

	if identity == nil {
		t.Fatal("the fixture declares [BepInPlugin] and nothing was found")
	}

	if identity.GUID != "flir.enemymarkers" {
		t.Errorf("guid = %q, want flir.enemymarkers", identity.GUID)
	}

	// The display name, not the file name. This is the point of reading the attribute at all.
	if identity.Name != "Enemy Markers" {
		t.Errorf("name = %q, want Enemy Markers", identity.Name)
	}

	if identity.Version != "1.4.0" {
		t.Errorf("version = %q, want 1.4.0", identity.Version)
	}
}

func TestAnAssemblyThatIsNotAPluginHasNoIdentity(t *testing.T) {
	identity, err := clr.Plugin(serverModFixture)
	if err != nil {
		t.Fatalf("reading the fixture: %v", err)
	}

	if identity != nil {
		t.Errorf("a server mod is not a plugin, got %+v", identity)
	}
}

func TestAssemblyReportsTheVersionItsAuthorSet(t *testing.T) {
	identity, err := clr.Assembly(serverModFixture)
	if err != nil {
		t.Fatalf("reading the fixture: %v", err)
	}

	if identity == nil {
		t.Fatal("the fixture carries assembly attributes and nothing was found")
	}

	if identity.Name != "Sample Server Mod" {
		t.Errorf("name = %q, want Sample Server Mod", identity.Name)
	}

	// The fixture's informational version is "2.3.1+9f2c1ab7deadbeef", its file version 2.3.1.0, and
	// its AssemblyVersion an untouched 1.0.0.0. Only one of those is the answer.
	if identity.Version != "2.3.1" {
		t.Errorf("version = %q, want 2.3.1", identity.Version)
	}
}

func TestTheCommitAnAssemblyWasBuiltFromIsNotPartOfItsVersion(t *testing.T) {
	identity, err := clr.Assembly(serverModFixture)
	if err != nil || identity == nil {
		t.Fatalf("reading the fixture: %v", err)
	}

	for _, at := range identity.Version {
		if at == '+' {
			t.Fatalf("version %q still carries its build metadata", identity.Version)
		}
	}
}

func TestAPluginAlsoAnswersAsAnAssembly(t *testing.T) {
	// Nothing stops a mod shipping one assembly, and the two readers must not disagree about which
	// files they can read.
	identity, err := clr.Assembly(pluginFixture)
	if err != nil {
		t.Fatalf("reading the fixture: %v", err)
	}

	if identity == nil || identity.Version != "1.4.0" {
		t.Fatalf("assembly version = %+v, want 1.4.0", identity)
	}
}

func TestServerModsAreToldFromTheLibrariesTheyShip(t *testing.T) {
	declares, err := clr.DeclaresModMetadata(serverModFixture)
	if err != nil {
		t.Fatalf("reading the fixture: %v", err)
	}

	if !declares {
		t.Error("the fixture implements IModMetadata and was not recognised")
	}

	// A plugin stands in for the YamlDotNets of the world: real metadata, no claim to being a mod.
	declares, err = clr.DeclaresModMetadata(pluginFixture)
	if err != nil {
		t.Fatalf("reading the fixture: %v", err)
	}

	if declares {
		t.Error("a library a mod ships beside itself must not answer for the mod")
	}
}

func TestSomethingThatIsNotAnAssemblyIsRefusedRatherThanGuessedAt(t *testing.T) {
	path := filepath.Join(t.TempDir(), "native.dll")
	if err := os.WriteFile(path, []byte{0x4D, 0x5A, 0x01, 0x02, 0x03, 0x04}, 0o600); err != nil {
		t.Fatal(err)
	}

	if _, err := clr.Plugin(path); !errors.Is(err, clr.ErrNotManaged) {
		t.Errorf("err = %v, want ErrNotManaged", err)
	}
}

func TestAMissingFileIsAnError(t *testing.T) {
	if _, err := clr.Plugin(filepath.Join(t.TempDir(), "absent.dll")); err == nil {
		t.Error("a missing file should not read as a plugin with nothing to say")
	}
}

// A truncated file is an upload interrupted or a disk that filled. Nothing here may panic at a
// caller walking a directory of them.
func TestATruncatedAssemblyDoesNotPanic(t *testing.T) {
	whole, err := os.ReadFile(pluginFixture)
	if err != nil {
		t.Fatal(err)
	}

	for _, keep := range []int{64, 512, 4096, len(whole) / 2, len(whole) - 1} {
		if keep <= 0 || keep >= len(whole) {
			continue
		}

		path := filepath.Join(t.TempDir(), "truncated.dll")
		if err := os.WriteFile(path, whole[:keep], 0o600); err != nil { //nolint:gosec // under t.TempDir()
			t.Fatal(err)
		}

		_, _ = clr.Plugin(path)
		_, _ = clr.Assembly(path)
		_, _ = clr.DeclaresModMetadata(path)
	}
}

// Every byte flipped in turn would be slow; a scattering of them across the metadata is enough to
// show that a malformed table cannot take the process down.
func TestCorruptedMetadataDoesNotPanic(t *testing.T) {
	whole, err := os.ReadFile(pluginFixture)
	if err != nil {
		t.Fatal(err)
	}

	for at := 0; at < len(whole); at += 97 {
		damaged := make([]byte, len(whole))
		copy(damaged, whole)
		damaged[at] ^= 0xFF

		path := filepath.Join(t.TempDir(), "damaged.dll")
		if err := os.WriteFile(path, damaged, 0o600); err != nil { //nolint:gosec // under t.TempDir()
			t.Fatal(err)
		}

		_, _ = clr.Plugin(path)
		_, _ = clr.Assembly(path)
	}
}
