package clr_test

import (
	"errors"
	"os"
	"path/filepath"
	"reflect"
	"strings"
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
		_, _ = clr.ModMetadata(path)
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
		_, _ = clr.ModMetadata(path)
	}
}

func TestAServerModReportsWhatItDeclaresRatherThanWhatItWasBuiltAs(t *testing.T) {
	// The fixture declares 2.3.1 and its assembly says 0.0.1, as most real mods' do — betterkeys
	// declares 1.8.0 and builds as 0.0.1. Reading the easy number is wrong on nearly every mod.
	declared, err := clr.ModMetadata(serverModFixture)
	if err != nil {
		t.Fatalf("reading the fixture: %v", err)
	}

	if declared == nil {
		t.Fatal("the fixture declares IModMetadata and nothing was found")
	}

	if declared.Version != "2.3.1" {
		t.Errorf("version = %q, want 2.3.1", declared.Version)
	}

	if declared.Name != "Sample Server Mod" {
		t.Errorf("name = %q, want Sample Server Mod", declared.Name)
	}

	if declared.GUID != "sample.server.mod" {
		t.Errorf("guid = %q", declared.GUID)
	}
}

func TestTheVersionIsTheOneBuiltAsASemanticVersion(t *testing.T) {
	// SptVersion is a Range built from a literal the same way, in the same constructor. Taking the
	// wrong one reports the SPT version a mod targets as the mod's own.
	declared, err := clr.ModMetadata(serverModFixture)
	if err != nil || declared == nil {
		t.Fatalf("reading the fixture: %v", err)
	}

	if strings.Contains(declared.Version, "~") {
		t.Errorf("version = %q, which is the SPT range", declared.Version)
	}
}

func TestAnAssemblyDeclaringNoMetadataSaysNothing(t *testing.T) {
	// A client plugin, and a library a mod ships beside itself, are both this.
	declared, err := clr.ModMetadata(pluginFixture)
	if err != nil {
		t.Fatalf("reading the fixture: %v", err)
	}

	if declared != nil {
		t.Errorf("got %+v, want nothing", declared)
	}
}

func TestTheFixturePluginDeclaresTheSptItNeeds(t *testing.T) {
	found, err := clr.Dependencies(pluginFixture)
	if err != nil {
		t.Fatalf("reading the fixture: %v", err)
	}

	want := []clr.Dependency{{GUID: "com.SPT.core", Minimum: "4.0.0", Hard: true}}

	if !reflect.DeepEqual(found, want) {
		t.Errorf("got %+v, want %+v", found, want)
	}
}

func TestTheTwoReadersAgreeOnWhichFileTheyCanRead(t *testing.T) {
	// Each side is asked the way the thing that loads it asks, so exactly one of them answers.
	plugin, _ := clr.Plugin(pluginFixture)
	declared, _ := clr.ModMetadata(pluginFixture)

	if plugin == nil || declared != nil {
		t.Errorf("a client plugin should answer as a plugin only")
	}

	plugin, _ = clr.Plugin(serverModFixture)
	declared, _ = clr.ModMetadata(serverModFixture)

	if plugin != nil || declared == nil {
		t.Errorf("a server mod should answer as a mod only")
	}
}
