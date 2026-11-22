// Command appimagefix makes the webkit inside a wails AppDir relocatable.
//
// Webkit spawns two helper processes by an absolute path fixed at compile
// time, /usr/lib/<arch>/webkitgtk-6.0. An AppImage mounts somewhere else, so
// on a machine without webkit installed that path does not exist and the app
// dies before its first window.
//
// There is no environment variable for it: WEBKIT_EXEC_PATH only exists in
// developer builds. What there is, is AppRun's working directory, which is
// $APPDIR/usr. Dropping the leading /usr/ turns the compiled path into one
// relative to that, which lands exactly where linuxdeploy put the helpers.
//
// Editing a distribution's library is not pretty. It is the only lever, and
// the alternative is an AppImage that only runs where it was built.
//
// It also stops linuxdeploy's gtk hook from forcing the X11 backend; see
// letGtkPickItsBackend.
package main

import (
	"bytes"
	"fmt"
	"os"
	"path/filepath"
	"regexp"
)

// The compiled-in libexec directory, both webkit flavours, and what this tool leaves behind once it
// has rewritten one.
var (
	libexecPath  = regexp.MustCompile(`/usr/lib/[^/\x00]+/webkit2?gtk-[0-9.]+\x00`)
	relocatedYet = regexp.MustCompile(`\x00lib/[^/\x00]+/webkit2?gtk-[0-9.]+\x00`)
)

func main() {
	if len(os.Args) != 2 {
		fmt.Fprintln(os.Stderr, "usage: appimagefix <AppDir>")
		os.Exit(2)
	}
	if err := fix(os.Args[1]); err != nil {
		fmt.Fprintln(os.Stderr, "appimagefix:", err)
		os.Exit(1)
	}
}

func fix(appDir string) error {
	if err := makeHelpersExecutable(appDir); err != nil {
		return err
	}
	if err := relocateLibexec(appDir); err != nil {
		return err
	}
	return letGtkPickItsBackend(appDir)
}

// The line linuxdeploy's gtk plugin writes, what replaces it, and the hook it is in.
var (
	forcedX11Backend = regexp.MustCompile(`(?m)^export GDK_BACKEND=x11\b.*$`)
	chosenBackend    = []byte(`export GDK_BACKEND="${GDK_BACKEND:-wayland,x11}" # narconet: appimagefix`)
	gtkHook          = filepath.Join("apprun-hooks", "linuxdeploy-plugin-gtk.sh")
)

// letGtkPickItsBackend stops the gtk hook from forcing X11 on everyone.
//
// The plugin exports GDK_BACKEND=x11 unconditionally, a workaround for GTK 3
// crashing on Wayland. This window is GTK 4. Forced, a Wayland desktop has to go
// through XWayland, and the player cannot even opt out: the hook overwrites
// whatever they set. Wayland first with X11 behind it is GTK 4's own order, and
// a GDK_BACKEND the player exports is now kept.
func letGtkPickItsBackend(appDir string) error {
	hook := filepath.Join(appDir, gtkHook)
	content, err := os.ReadFile(hook) // #nosec G304 -- inside the AppDir this tool was handed
	if err != nil {
		return err
	}

	if bytes.Contains(content, chosenBackend) {
		fmt.Println("backend already chosen:", gtkHook)
		return nil
	}

	// Loud rather than silent: a plugin that changed the line would otherwise ship X11 forced again.
	if !forcedX11Backend.Match(content) {
		return fmt.Errorf("no forced GDK_BACKEND line in %s; check what linuxdeploy writes now", gtkHook)
	}

	info, err := os.Stat(hook)
	if err != nil {
		return err
	}

	fmt.Println("backend left to gtk:", gtkHook)
	// #nosec G703 -- the hook just read above, written back in place
	return os.WriteFile(hook, forcedX11Backend.ReplaceAllLiteral(content, chosenBackend), info.Mode())
}

// makeHelpersExecutable restores the bit wails drops when it copies the helper
// processes in. Without it webkit gets as far as spawning them and is refused.
func makeHelpersExecutable(appDir string) error {
	helpers, err := filepath.Glob(
		filepath.Join(appDir, "usr", "lib", "*", "webkit*gtk-*", "WebKit*Process"),
	)
	if err != nil {
		return err
	}
	if len(helpers) == 0 {
		return fmt.Errorf("no webkit helper processes under %s", appDir)
	}
	for _, helper := range helpers {
		// #nosec G703 -- the AppDir to package is this tool's only argument
		if err := os.Chmod(helper, 0o755); err != nil {
			return err
		}
		fmt.Println("executable:", rel(appDir, helper))
	}
	return nil
}

// relocateLibexec rewrites the absolute libexec path in place. The replacement
// is the same string without its leading /usr/, padded back to the original
// length with the NUL that already terminates it, so nothing in the library
// moves.
func relocateLibexec(appDir string) error {
	libraries, err := filepath.Glob(filepath.Join(appDir, "usr", "lib", "libwebkit*gtk-*.so*"))
	if err != nil {
		return err
	}

	patched, done := 0, 0
	for _, library := range libraries {
		n, already, err := relocateOne(appDir, library)
		if err != nil {
			return err
		}
		patched += n
		done += already
	}
	// nothing to do is only fine when a previous run already did it
	if patched == 0 && done == 0 {
		return fmt.Errorf("no compiled-in libexec path found in %s", appDir)
	}
	return nil
}

func relocateOne(appDir, library string) (patched, already int, err error) {
	content, err := os.ReadFile(library) // #nosec G703 -- a path this tool was handed
	if err != nil {
		return 0, 0, err
	}

	replaced := libexecPath.ReplaceAllFunc(content, func(match []byte) []byte {
		relative := bytes.TrimPrefix(match, []byte("/usr/"))
		// the AppDir has to hold what the new path points at
		target := filepath.Join(appDir, "usr", string(bytes.TrimRight(relative, "\x00")))
		// #nosec G703 -- built from the AppDir this tool was handed
		if _, err := os.Stat(target); err != nil {
			return match
		}
		patched++
		fmt.Printf("relocated: %s -> %s\n", match, relative)
		return append(relative, bytes.Repeat([]byte{0}, len(match)-len(relative))...)
	})
	if patched == 0 {
		if already = len(relocatedYet.FindAll(content, -1)); already > 0 {
			fmt.Println("already relocated:", rel(appDir, library))
		}
		return 0, already, nil
	}

	info, err := os.Stat(library) // #nosec G703 -- the library just read above
	if err != nil {
		return 0, 0, err
	}
	// #nosec G703 -- the library just read above, written back in place
	return patched, 0, os.WriteFile(library, replaced, info.Mode())
}

func rel(base, path string) string {
	if r, err := filepath.Rel(base, path); err == nil {
		return r
	}
	return path
}
