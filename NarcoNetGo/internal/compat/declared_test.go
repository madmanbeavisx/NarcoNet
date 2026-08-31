package compat_test

import (
	"bytes"
	"os"
	"path/filepath"
	"testing"

	"gitlab.com/flir063-spt/narconet/narconetgo/internal/compat"
)

// rebranded is the plugin fixture with its dependency pointed at another mod instead of at SPT.
//
// The replacement is the same length, so every offset the metadata tables hold still lands where
// they say it does. What comes back is an assembly a compiler emitted, asking for something this
// check does not already answer somewhere else.
func rebranded(t *testing.T, guid string) string {
	t.Helper()

	const declared = "com.SPT.core"

	if len(guid) != len(declared) {
		t.Fatalf("%q must be %d bytes to leave the metadata offsets alone", guid, len(declared))
	}

	body, err := os.ReadFile(pluginFixture)
	if err != nil {
		t.Fatal(err)
	}

	swapped := bytes.ReplaceAll(body, []byte(declared), []byte(guid))
	if bytes.Equal(swapped, body) {
		t.Fatalf("%q is not in the fixture", declared)
	}

	path := filepath.Join(t.TempDir(), "rebranded.dll")
	if err := os.WriteFile(path, swapped, 0o600); err != nil { //nolint:gosec // under t.TempDir()
		t.Fatal(err)
	}

	return path
}

func inspect(t *testing.T, path, spt string) compat.Inspection {
	t.Helper()

	found, err := compat.Inspect(path, spt, nil)
	if err != nil {
		t.Fatalf("inspecting: %v", err)
	}

	return found
}

func TestAnArchiveSaysWhichPluginsItWouldInstall(t *testing.T) {
	found := inspect(t, archive(t, map[string]string{
		"BepInEx/plugins/some-folder/whatever.dll": pluginFixture,
	}), "4.1.3")

	want := []compat.Provided{
		{Path: "BepInEx/plugins/some-folder/whatever.dll", GUID: "flir.enemymarkers", Version: "1.4.0"},
	}

	if len(found.Provides) != 1 || found.Provides[0] != want[0] {
		t.Errorf("got %+v, want %+v", found.Provides, want)
	}
}

func TestSptsOwnModulesAreNotReportedAsRequirements(t *testing.T) {
	// Whether this server is new enough for them is what Incompatible answers, and a client carries
	// them from its own SPT install rather than from anything the server serves.
	found := inspect(t, archive(t, map[string]string{
		"BepInEx/plugins/Mod/Mod.dll": pluginFixture,
	}), "4.1.3")

	if len(found.Requires) != 0 {
		t.Errorf("got %+v, want nothing", found.Requires)
	}
}

func TestADependencyOnAnotherModIsReported(t *testing.T) {
	found := inspect(t, archive(t, map[string]string{
		"BepInEx/plugins/Mod/Mod.dll": rebranded(t, "com.fika.bot"),
	}), "4.1.3")

	want := compat.Required{
		Path:    "BepInEx/plugins/Mod/Mod.dll",
		GUID:    "com.fika.bot",
		Minimum: "4.0.0",
		Hard:    true,
	}

	if len(found.Requires) != 1 || found.Requires[0] != want {
		t.Fatalf("got %+v, want %+v", found.Requires, want)
	}

	// It is a requirement, not an incompatibility: nothing here says this server is the wrong one.
	if len(found.Incompatible) != 0 {
		t.Errorf("got %+v, want nothing", found.Incompatible)
	}
}

func TestWhatAnArchiveDeclaresIsReadableWithoutAnSptVersion(t *testing.T) {
	// A server too old to say what it runs leaves nothing to judge compatibility against. What the
	// archive declares about itself does not depend on that answer.
	found := inspect(t, archive(t, map[string]string{
		"BepInEx/plugins/Mod/Mod.dll": rebranded(t, "com.fika.bot"),
	}), "")

	if found.Judged {
		t.Error("nothing was compared, so nothing was judged")
	}

	if !found.Complete {
		t.Error("the archive was read through")
	}

	if len(found.Provides) != 1 || len(found.Requires) != 1 {
		t.Errorf("got %+v and %+v, want one of each", found.Provides, found.Requires)
	}
}

func TestOnlyWhatLandsWhereBepInExLooksDeclaresAnything(t *testing.T) {
	// BepInEx loads from its own plugins folder. The same assembly anywhere else is a library that
	// happens to carry an attribute, and nothing resolves it.
	for _, path := range []string{
		"SPT_Runtime/user/mods/some-mod/Mod.dll",
		"EscapeFromTarkov_Data/Managed/Unity.VectorGraphics.dll",
		"BepInEx/patchers/Prepatch/Prepatch.dll",
	} {
		t.Run(path, func(t *testing.T) {
			found := inspect(t, archive(t, map[string]string{path: pluginFixture}), "4.1.3")

			if len(found.Provides) != 0 || len(found.Requires) != 0 {
				t.Errorf("got %+v and %+v, want nothing", found.Provides, found.Requires)
			}
		})
	}
}

func TestAnAssemblyThatIsNotAPluginProvidesNothing(t *testing.T) {
	// A server mod, and a library a mod ships beside itself, are both this.
	found := inspect(t, archive(t, map[string]string{
		"BepInEx/plugins/Mod/Library.dll": serverModFixture,
	}), "4.1.3")

	if len(found.Provides) != 0 {
		t.Errorf("got %+v, want nothing", found.Provides)
	}
}

func TestOneArchiveHoldingSeveralPluginsReportsEach(t *testing.T) {
	// A mod and an addon built on top of it travel together, and BepInEx resolves each on its own.
	found := inspect(t, archive(t, map[string]string{
		"BepInEx/plugins/Host/Host.dll":   pluginFixture,
		"BepInEx/plugins/Host/Addon.dll":  rebranded(t, "com.fika.bot"),
		"SPT_Runtime/user/mods/M/Mod.dll": serverModFixture,
	}), "4.1.3")

	if len(found.Provides) != 2 {
		t.Errorf("got %+v, want both plugins", found.Provides)
	}

	if len(found.Requires) != 1 {
		t.Errorf("got %+v, want the one non-SPT dependency", found.Requires)
	}
}
