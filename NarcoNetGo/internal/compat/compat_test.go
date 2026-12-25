package compat_test

import (
	"archive/zip"
	"fmt"
	"os"
	"os/exec"
	"path/filepath"
	"strings"
	"testing"
	"time"

	"gitlab.com/flir063-spt/narconet/narconetgo/internal/compat"
)

// The same fixtures both readers are held to. The plugin asks for com.SPT.core 4.0.0 and the server
// mod declares SptVersion "~4.1.0", which is what makes the two rules distinguishable.
const (
	pluginFixture    = "../../../testdata/sample-plugin.dll"
	serverModFixture = "../../../testdata/sample-server-mod.dll"
)

// archive writes a zip holding each named entry, so a test can mix both halves in one file the way a
// real mod does.
func archive(t *testing.T, entries map[string]string) string {
	t.Helper()

	path := filepath.Join(t.TempDir(), "mod.zip")

	file, err := os.Create(path) //nolint:gosec // under t.TempDir()
	if err != nil {
		t.Fatal(err)
	}

	writer := zip.NewWriter(file)

	for name, fixture := range entries {
		body, err := os.ReadFile(fixture) //nolint:gosec // a committed fixture
		if err != nil {
			t.Fatal(err)
		}

		entry, err := writer.Create(name)
		if err != nil {
			t.Fatal(err)
		}

		if _, err := entry.Write(body); err != nil {
			t.Fatal(err)
		}
	}

	if err := writer.Close(); err != nil {
		t.Fatal(err)
	}

	if err := file.Close(); err != nil {
		t.Fatal(err)
	}

	return path
}

func check(t *testing.T, path, spt string) []compat.Incompatible {
	t.Helper()

	found, _, err := compat.Check(path, spt)
	if err != nil {
		t.Fatalf("checking: %v", err)
	}

	return found
}

// complete reports whether the walk got through the whole archive.
func complete(t *testing.T, path, spt string) bool {
	t.Helper()

	_, done, err := compat.Check(path, spt)
	if err != nil {
		t.Fatalf("checking: %v", err)
	}

	return done
}

func TestAPluginAskingForAnOlderSptIsFine(t *testing.T) {
	// The case that must never be reported: BepInEx reads the version as a floor, so a plugin asking
	// for 4.0.0 runs on 4.1.3. Flagging it would flag most of the mods anyone has.
	path := archive(t, map[string]string{"BepInEx/plugins/Some/plugin.dll": pluginFixture})

	if found := check(t, path, "4.1.3"); len(found) != 0 {
		t.Errorf("reported %+v, want nothing", found)
	}
}

func TestAPluginAskingForANewerSptIsRefused(t *testing.T) {
	path := archive(t, map[string]string{"BepInEx/plugins/Some/plugin.dll": pluginFixture})

	found := check(t, path, "3.9.0")
	if len(found) != 1 {
		t.Fatalf("reported %+v, want the plugin", found)
	}

	if !strings.Contains(found[0].Reason, "BepInEx will not load it") {
		t.Errorf("reason = %q", found[0].Reason)
	}
}

func TestAPluginBuiltForSpt4IsRefusedOn5(t *testing.T) {
	// Its floor of 4.0.0 is met, which is exactly why this needs saying: SPT 5.0 renamed the plugin
	// it asks for, so the dependency is missing whatever the version.
	path := archive(t, map[string]string{"BepInEx/plugins/Some/plugin.dll": pluginFixture})

	for _, spt := range []string{"5.0.0", "5.1.2"} {
		found := check(t, path, spt)
		if len(found) != 1 || !strings.Contains(found[0].Reason, "built for an older SPT") {
			t.Errorf("at %s reported %+v, want the plugin", spt, found)
		}
	}
}

func TestAServerModOutsideItsRangeIsRefused(t *testing.T) {
	path := archive(t, map[string]string{"SPT_Runtime/user/mods/Some/mod.dll": serverModFixture})

	found := check(t, path, "4.0.0")
	if len(found) != 1 || !strings.Contains(found[0].Reason, "SPT will not load it") {
		t.Fatalf("reported %+v", found)
	}
}

func TestBothHalvesOfOneArchiveAreChecked(t *testing.T) {
	// A mod routinely ships both, and an addon ships several plugins beside the one it extends. Every
	// assembly is read, not just the first, and each is judged by the rule that applies to it.
	path := archive(t, map[string]string{
		"BepInEx/plugins/Some/plugin.dll":  pluginFixture,
		"BepInEx/plugins/Some/addon.dll":   pluginFixture,
		"SPT_Runtime/user/mods/Some/a.dll": serverModFixture,
		"SPT_Runtime/user/mods/Some/b.dll": serverModFixture,
	})

	// At 4.0.0 the plugins' floor of 4.0.0 is met and the server mods' ~4.1.0 range is not.
	found := check(t, path, "4.0.0")
	if len(found) != 2 {
		t.Fatalf("reported %+v, want both server mods", found)
	}

	for _, entry := range found {
		if !strings.HasPrefix(entry.Path, "SPT_Runtime/") {
			t.Errorf("reported %q, which is a client plugin and satisfies its floor", entry.Path)
		}
	}

	// And at a version neither accepts, all four are reported rather than the first found.
	if all := check(t, path, "3.9.0"); len(all) != 4 {
		t.Errorf("reported %d of 4 assemblies", len(all))
	}
}

func TestAnArchiveWithNothingToJudgeReportsNothing(t *testing.T) {
	path := archive(t, map[string]string{"BepInEx/plugins/Some/notes.txt": pluginFixture})

	if found := check(t, path, "4.1.3"); len(found) != 0 {
		t.Errorf("reported %+v, want nothing — no .dll in there", found)
	}
}

func TestAServerThatWillNotSayItsVersionIsNotAVerdict(t *testing.T) {
	// Withholding an answer beats inventing one: an admin can act on neither, and a false refusal
	// would stop an upload that was fine.
	path := archive(t, map[string]string{"SPT_Runtime/user/mods/Some/mod.dll": serverModFixture})

	if found := check(t, path, ""); len(found) != 0 {
		t.Errorf("reported %+v, want nothing when the server did not say", found)
	}
}

func TestSomethingThatIsNotAnArchiveIsAnError(t *testing.T) {
	path := filepath.Join(t.TempDir(), "not.zip")
	if err := os.WriteFile(path, []byte("plain text"), 0o600); err != nil {
		t.Fatal(err)
	}

	if _, _, err := compat.Check(path, "4.1.3"); err == nil {
		t.Error("want an error rather than a silent pass")
	}
}

// sevenZip builds a .7z the way an admin's would be, so the reader is exercised against a real one
// rather than against a zip renamed.
func sevenZip(t *testing.T, entries map[string]string) string {
	t.Helper()

	if _, err := exec.LookPath("7z"); err != nil {
		t.Skip("no 7z to build a fixture with")
	}

	root := t.TempDir()
	out := filepath.Join(root, "mod.7z")

	for name, fixture := range entries {
		target := filepath.Join(root, "in", filepath.FromSlash(name))

		if err := os.MkdirAll(filepath.Dir(target), 0o750); err != nil {
			t.Fatal(err)
		}

		body, err := os.ReadFile(fixture) //nolint:gosec // a committed fixture
		if err != nil {
			t.Fatal(err)
		}

		if err := os.WriteFile(target, body, 0o600); err != nil { //nolint:gosec // under t.TempDir()
			t.Fatal(err)
		}
	}

	command := exec.CommandContext(t.Context(), "7z", "a", "-bso0", "-bsp0", out, ".") //nolint:gosec // fixed arguments
	command.Dir = filepath.Join(root, "in")

	if output, err := command.CombinedOutput(); err != nil {
		t.Fatalf("building the 7z: %v\n%s", err, output)
	}

	return out
}

func TestASevenZipIsReadTheSameWayAZipIs(t *testing.T) {
	// A different reader entirely, and the one an admin is most likely to hand over: 7z is what mod
	// pages ship. Solid compression is also why every entry is taken in one pass.
	entries := map[string]string{
		"BepInEx/plugins/Some/plugin.dll":  pluginFixture,
		"SPT_Runtime/user/mods/Some/a.dll": serverModFixture,
	}

	packed := sevenZip(t, entries)

	if found := check(t, packed, "4.1.3"); len(found) != 0 {
		t.Errorf("reported %+v, want nothing at 4.1.3", found)
	}

	found := check(t, packed, "4.0.0")
	if len(found) != 1 || !strings.HasPrefix(found[0].Path, "SPT_Runtime/") {
		t.Fatalf("reported %+v, want the server mod alone", found)
	}

	// The same archive as a zip must reach the same verdict, or one format is being read wrongly.
	if zipped := check(t, archive(t, entries), "4.0.0"); len(zipped) != len(found) {
		t.Errorf("zip reported %+v, 7z reported %+v", zipped, found)
	}
}

// bomb writes a zip of highly compressible entries named as assemblies. Zeroes deflate to almost
// nothing, so a few kilobytes on disk claims — and delivers — a great deal more in memory.
func bomb(t *testing.T, entries int, each int) string {
	t.Helper()

	path := filepath.Join(t.TempDir(), "bomb.zip")

	file, err := os.Create(path) //nolint:gosec // under t.TempDir()
	if err != nil {
		t.Fatal(err)
	}

	writer := zip.NewWriter(file)
	payload := make([]byte, each)

	for index := range entries {
		entry, err := writer.Create(fmt.Sprintf("BepInEx/plugins/Bomb/%d.dll", index))
		if err != nil {
			t.Fatal(err)
		}

		if _, err := entry.Write(payload); err != nil {
			t.Fatal(err)
		}
	}

	if err := writer.Close(); err != nil {
		t.Fatal(err)
	}

	if err := file.Close(); err != nil {
		t.Fatal(err)
	}

	return path
}

func TestOneEnormousEntryIsNotReadIntoMemory(t *testing.T) {
	// 512 MiB of zeroes compresses to a few hundred kilobytes. Reading it to find out whether it is a
	// plugin would cost half a gigabyte of memory for an answer that is obviously no.
	packed := bomb(t, 1, 512<<20)

	before := time.Now()

	if complete(t, packed, "4.1.3") {
		t.Error("an archive past the bounds must not report a complete check")
	}

	// Nothing was accumulated, so this returns on the entry rather than after half a gigabyte.
	if elapsed := time.Since(before); elapsed > 30*time.Second {
		t.Errorf("took %s, which is long enough to have read it", elapsed)
	}
}

func TestManyMiddlingEntriesAreBoundedTogether(t *testing.T) {
	// The same attack spread out: each entry is under the per-entry cap, and together they are not.
	// A cap that only counted one at a time would let this through.
	packed := bomb(t, 40, 32<<20)

	if complete(t, packed, "4.1.3") {
		t.Error("the running total must be bounded, not just each entry")
	}
}

func TestAnIncompleteWalkIsNotACleanBillOfHealth(t *testing.T) {
	// The point of reporting completeness: having stopped at a bound, saying "nothing wrong here"
	// would be a claim about files nobody read.
	packed := bomb(t, 1, 512<<20)

	found, done, err := compat.Check(packed, "4.1.3")
	if err != nil {
		t.Fatalf("checking: %v", err)
	}

	if done {
		t.Fatal("want the walk reported as incomplete")
	}

	if len(found) != 0 {
		t.Errorf("reported %+v from a walk that stopped early", found)
	}
}

func TestAnOrdinaryArchiveStillReportsAsComplete(t *testing.T) {
	// The bounds must not make every check inconclusive, or the pre-flight stops meaning anything.
	packed := archive(t, map[string]string{"BepInEx/plugins/Some/plugin.dll": pluginFixture})

	if !complete(t, packed, "4.1.3") {
		t.Error("a real mod is well inside the bounds and must read as checked")
	}
}

// serverRoots is what a 4.x server publishes.
var serverRoots = []string{
	"BepInEx/plugins",
	"BepInEx/patchers",
	"BepInEx/config",
	"SPT_Runtime/user/mods",
	"EscapeFromTarkov_Data/Managed",
}

// named writes a zip of empty entries with the given paths, for the checks that read no contents.
func named(t *testing.T, paths ...string) string {
	t.Helper()

	out := filepath.Join(t.TempDir(), "mod.zip")

	file, err := os.Create(out) //nolint:gosec // under t.TempDir()
	if err != nil {
		t.Fatal(err)
	}

	writer := zip.NewWriter(file)

	for _, name := range paths {
		if _, err := writer.Create(name); err != nil {
			t.Fatal(err)
		}
	}

	if err := writer.Close(); err != nil {
		t.Fatal(err)
	}

	if err := file.Close(); err != nil {
		t.Fatal(err)
	}

	return out
}

// paths checks against a case-sensitive server, which is the one where casing matters.
func paths(t *testing.T, archivePath string, roots []string) []compat.PathProblem {
	t.Helper()

	found, _, err := compat.CheckPaths(archivePath, roots, true)
	if err != nil {
		t.Fatalf("checking: %v", err)
	}

	return found
}

func TestAnArchiveLaidOutForAnOlderSptIsCaughtHere(t *testing.T) {
	// "SPT/user/mods" was the folder before 4.1.3; a mod packaged then puts everything there. The
	// server refuses the whole archive for it, so there is no reason to send it first.
	out := named(t, "SPT/user/mods/OldMod/mod.dll", "SPT/user/mods/OldMod/config.json")

	found := paths(t, out, serverRoots)
	if len(found) != 2 {
		t.Fatalf("found %+v, want both entries", found)
	}

	if !strings.Contains(found[0].Reason, "outside every folder an upload may write to") {
		t.Errorf("reason = %q", found[0].Reason)
	}
}

func TestAnArchiveInTheRightPlaceIsNotRefused(t *testing.T) {
	out := named(t,
		"BepInEx/plugins/Mod/mod.dll",
		"SPT_Runtime/user/mods/Mod/mod.dll",
		"EscapeFromTarkov_Data/Managed/Some.dll")

	if found := paths(t, out, serverRoots); len(found) != 0 {
		t.Errorf("found %+v, want nothing", found)
	}
}

func TestAPathClimbingOutIsRefused(t *testing.T) {
	out := named(t, "BepInEx/plugins/../../../etc/passwd")

	if found := paths(t, out, serverRoots); len(found) != 1 {
		t.Errorf("found %+v, want the traversal caught", found)
	}
}

func TestTwoEntriesDifferingOnlyInCaseAreRefused(t *testing.T) {
	// No install can hold both, so the archive has to say which it means.
	out := named(t, "BepInEx/plugins/Mod/Mod.dll", "BepInEx/plugins/Mod/mod.dll")

	found := paths(t, out, serverRoots)
	if len(found) != 1 || !strings.Contains(found[0].Reason, "differ only in case") {
		t.Errorf("found %+v", found)
	}
}

func TestAServerThatDoesNotPublishItsRootsJudgesNothing(t *testing.T) {
	// Guessing the layout and refusing an upload on the guess would be worse than sending it.
	out := named(t, "SPT/user/mods/OldMod/mod.dll")

	found, complete, err := compat.CheckPaths(out, nil, true)
	if err != nil {
		t.Fatalf("checking: %v", err)
	}

	if complete || len(found) != 0 {
		t.Errorf("found %+v complete=%v, want nothing judged", found, complete)
	}
}

func TestADirectoryEntryIsNotAFileOutsideTheRoots(t *testing.T) {
	// Archives list folders in their own right; a trailing slash is not a path violation.
	out := named(t, "BepInEx/", "BepInEx/plugins/", "BepInEx/plugins/Mod/mod.dll")

	if found := paths(t, out, serverRoots); len(found) != 0 {
		t.Errorf("found %+v, want nothing", found)
	}
}

func TestARootSpelledDifferentlyIsAcceptedWhereTheFilesystemDoesNotCare(t *testing.T) {
	// On Windows it lands where it should, so refusing it would turn away an upload that works. The
	// server says which it is; this end does not guess from its own filesystem.
	out := named(t, "bepinex/plugins/Mod/mod.dll")

	found, _, err := compat.CheckPaths(out, serverRoots, false)
	if err != nil {
		t.Fatalf("checking: %v", err)
	}

	if len(found) != 0 {
		t.Errorf("found %+v, want nothing", found)
	}
}

func TestARootSpelledDifferentlyIsCaughtRatherThanAccepted(t *testing.T) {
	// On Linux "bepinex/plugins" is not "BepInEx/plugins": the file lands in a second folder beside
	// the real one and BepInEx never reads it. The mod appears to install and is simply absent.
	out := named(t, "bepinex/plugins/Mod/mod.dll")

	found := paths(t, out, serverRoots)
	if len(found) != 1 {
		t.Fatalf("found %+v, want the misspelling caught", found)
	}

	if !strings.Contains(found[0].Reason, "BepInEx/plugins") {
		t.Errorf("reason should name the spelling to use, got %q", found[0].Reason)
	}

	// Said as a near miss rather than as "outside every folder", which is the difference between a
	// rename and a hunt.
	if strings.Contains(found[0].Reason, "outside every folder") {
		t.Errorf("reason = %q", found[0].Reason)
	}
}

func TestTheRightSpellingIsStillAccepted(t *testing.T) {
	out := named(t, "BepInEx/plugins/Mod/mod.dll", "SPT_Runtime/user/mods/Mod/mod.dll")

	if found := paths(t, out, serverRoots); len(found) != 0 {
		t.Errorf("found %+v, want nothing", found)
	}
}
