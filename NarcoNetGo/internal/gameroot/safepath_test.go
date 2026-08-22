package gameroot_test

import (
	"errors"
	"path/filepath"
	"testing"

	"gitlab.com/flir063-spt/narconet/narconetgo/internal/gameroot"
)

func install(t *testing.T) gameroot.Install {
	t.Helper()

	return gameroot.Install{Root: t.TempDir()}
}

func TestSafePathResolvesInsideTheInstall(t *testing.T) {
	target := install(t)

	for _, relative := range []string{
		"BepInEx/plugins/AnyMod.dll",
		"BepInEx/plugins/deep/nested/AnyMod.dll",
		"NarcoNet_Data/PendingUpdates.json",
		"BepInEx/plugins/Mod (1)/thing.dll",
	} {
		resolved, err := target.SafePath(relative)
		if err != nil {
			t.Errorf("%q: unexpected error: %v", relative, err)
			continue
		}

		if want := filepath.Join(target.Root, filepath.FromSlash(relative)); resolved != want {
			t.Errorf("%q: got %q, want %q", relative, resolved, want)
		}
	}
}

// Containment is about where a path ends up, not about the characters in it.
func TestSafePathAllowsDotDotThatStaysInside(t *testing.T) {
	target := install(t)

	resolved, err := target.SafePath("BepInEx/plugins/../config/thing.cfg")
	if err != nil {
		t.Fatalf("unexpected error: %v", err)
	}

	if want := filepath.Join(target.Root, "BepInEx", "config", "thing.cfg"); resolved != want {
		t.Errorf("got %q, want %q", resolved, want)
	}
}

func TestSafePathRefusesEscapes(t *testing.T) {
	target := install(t)

	for _, relative := range []string{
		"../outside.dll",
		"../../../etc/passwd",
		"BepInEx/plugins/../../../outside.dll",
		".",
		"BepInEx/..",
	} {
		if _, err := target.SafePath(relative); err == nil {
			t.Errorf("%q: expected a refusal, got none", relative)
		}
	}
}

// filepath.Join already folds an absolute second argument under the root, so these cannot escape —
// but pinning it means a change to that behaviour is caught here rather than in the field.
func TestSafePathFoldsAbsolutePathsUnderTheRoot(t *testing.T) {
	target := install(t)

	for _, relative := range []string{"/etc/passwd", `C:\Windows\System32\evil.dll`} {
		resolved, err := target.SafePath(relative)
		if err != nil {
			continue // refused outright is also fine
		}

		if within, relErr := filepath.Rel(target.Root, resolved); relErr != nil || within == ".." ||
			filepath.IsAbs(within) || len(within) >= 2 && within[:2] == ".." {
			t.Errorf("%q resolved to %q, which is outside the install", relative, resolved)
		}
	}
}

func TestSafePathErrorNamesThePath(t *testing.T) {
	target := install(t)

	_, err := target.SafePath("../outside.dll")
	if err == nil {
		t.Fatal("expected a refusal")
	}

	var escapes *gameroot.EscapesInstallError
	if !errors.As(err, &escapes) {
		t.Fatalf("got %T, want *gameroot.EscapesInstallError", err)
	}

	if escapes.Relative != "../outside.dll" {
		t.Errorf("got %q, want the path that was refused", escapes.Relative)
	}
}
