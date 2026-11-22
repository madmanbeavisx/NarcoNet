package gameroot

import (
	"os"
	"path/filepath"
	"testing"
)

// The bug this guards: run from an AppImage, the search for the install started in the AppImage's
// temporary mount and could never find it.
func TestAnAppImageIsLocatedByTheFileNotItsMount(t *testing.T) {
	got := appImageOr(
		"/tmp/.mount_NarcoNiIAEde/usr/bin/narconetgui",
		"/home/player/Games/SPT/NarcoNet_Data/NarcoNet-x86_64.AppImage",
		"/tmp/.mount_NarcoNiIAEde",
	)

	if got != "/home/player/Games/SPT/NarcoNet_Data/NarcoNet-x86_64.AppImage" {
		t.Fatalf("got %q, want the AppImage file", got)
	}
}

func TestOutsideAnAppImageTheExecutableIsUsed(t *testing.T) {
	const executable = "/home/player/Games/SPT/NarcoNet_Data/narconetsync"

	if got := appImageOr(executable, "", ""); got != executable {
		t.Fatalf("got %q, want %q", got, executable)
	}
}

// APPIMAGE and APPDIR pass down to anything an AppImage starts. A program launched from some other
// AppImage must not go looking next to that one.
func TestAnInheritedAppImageIsIgnored(t *testing.T) {
	const executable = "/home/player/Games/SPT/NarcoNet_Data/narconetsync"

	got := appImageOr(executable, "/home/player/Apps/Terminal.AppImage", "/tmp/.mount_TermXXXX")
	if got != executable {
		t.Fatalf("got %q, want %q", got, executable)
	}
}

func TestAMountWhoseNameMerelyStartsTheSameIsNotInside(t *testing.T) {
	const executable = "/tmp/.mount_NarcoNXXXX2/usr/bin/narconetgui"

	got := appImageOr(executable, "/home/player/NarcoNet.AppImage", "/tmp/.mount_NarcoNXXXX")
	if got != executable {
		t.Fatalf("got %q, want %q", got, executable)
	}
}

func TestLocateFindsTheInstallAboveTheAppImage(t *testing.T) {
	root := t.TempDir()
	if err := os.MkdirAll(filepath.Join(root, BepInExDir), 0o750); err != nil {
		t.Fatal(err)
	}

	executable, err := os.Executable()
	if err != nil {
		t.Fatal(err)
	}

	if executable, err = filepath.EvalSymlinks(executable); err != nil {
		t.Fatal(err)
	}

	t.Setenv("APPIMAGE", filepath.Join(root, DataDir, "NarcoNet-x86_64.AppImage"))
	t.Setenv("APPDIR", filepath.Dir(executable))

	got, err := Locate("")
	if err != nil {
		t.Fatal(err)
	}

	if got != root {
		t.Fatalf("got %q, want %q", got, root)
	}
}
