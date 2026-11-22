package main

import (
	"os"
	"path/filepath"
	"strings"
	"testing"
)

// As linuxdeploy-plugin-gtk writes it, trimmed to the lines around the one that matters.
const shippedHook = `export GTK_THEME="$APPIMAGE_GTK_THEME" # Custom themes are broken
export GDK_BACKEND=x11 # Crash with Wayland backend on Wayland
export XDG_DATA_DIRS="$APPDIR/usr/share:/usr/share:$XDG_DATA_DIRS"
`

func writeHook(t *testing.T, content string) string {
	t.Helper()

	appDir := t.TempDir()
	hook := filepath.Join(appDir, gtkHook)
	if err := os.MkdirAll(filepath.Dir(hook), 0o750); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(hook, []byte(content), 0o600); err != nil {
		t.Fatal(err)
	}

	return appDir
}

func readHook(t *testing.T, appDir string) string {
	t.Helper()

	content, err := os.ReadFile(filepath.Join(appDir, gtkHook)) // #nosec G304 -- a test fixture
	if err != nil {
		t.Fatal(err)
	}

	return string(content)
}

func TestTheForcedX11BackendIsReplaced(t *testing.T) {
	appDir := writeHook(t, shippedHook)

	if err := letGtkPickItsBackend(appDir); err != nil {
		t.Fatal(err)
	}

	got := readHook(t, appDir)
	if strings.Contains(got, "export GDK_BACKEND=x11") {
		t.Fatalf("X11 still forced:\n%s", got)
	}
	// Written literally: a regexp replacement would have expanded the ${...}.
	if !strings.Contains(got, `export GDK_BACKEND="${GDK_BACKEND:-wayland,x11}"`) {
		t.Fatalf("backend line missing:\n%s", got)
	}
	// The lines around it are untouched.
	if !strings.Contains(got, "export GTK_THEME=") || !strings.Contains(got, "export XDG_DATA_DIRS=") {
		t.Fatalf("neighbouring lines lost:\n%s", got)
	}
}

func TestReplacingTheBackendTwiceIsHarmless(t *testing.T) {
	appDir := writeHook(t, shippedHook)

	for range 2 {
		if err := letGtkPickItsBackend(appDir); err != nil {
			t.Fatal(err)
		}
	}

	if n := strings.Count(readHook(t, appDir), "GDK_BACKEND"); n != 2 {
		t.Fatalf("want one line naming GDK_BACKEND twice, found %d mentions", n)
	}
}

// A plugin that changed its line must stop the build, not ship X11 forced again unnoticed.
func TestAnUnrecognisedHookFailsTheBuild(t *testing.T) {
	appDir := writeHook(t, "export GTK_THEME=Adwaita\n")

	if err := letGtkPickItsBackend(appDir); err == nil {
		t.Fatal("want an error for a hook with no forced backend line")
	}
}
