package main

import (
	"os"
	"path/filepath"
)

// useBundledWebKit points the webkit and gtk inside an AppImage at what they need to start.
//
// Nothing here happens outside one: a build that found no bundled webkit next to it is running
// against the distribution's own libraries, which need none of it.
//
// The location comes from the executable rather than APPDIR: AppRun does not export it. Nor does it
// run apprun-hooks/, so the environment linuxdeploy's gtk plugin writes there never reaches the
// window either, and whatever the bundle needs has to be set here.
func useBundledWebKit() {
	exe, err := os.Executable()
	if err != nil {
		return
	}

	// $APPDIR/usr/bin/narconetgui
	appDir := filepath.Dir(filepath.Dir(filepath.Dir(exe)))
	bundles, err := filepath.Glob(
		filepath.Join(appDir, "usr", "lib", "*", "webkit*gtk-*", "injected-bundle"),
	)
	if err != nil || len(bundles) == 0 {
		return
	}

	// The bundled webkit still looks for its injected bundle at the absolute path it was compiled
	// with. That one has an environment variable, unlike the helper processes, which appimagefix
	// rewrites at packaging time.
	_ = os.Setenv("WEBKIT_INJECTED_BUNDLE_PATH", bundles[0])

	// The helpers appimagefix relocated are found relative to AppRun's working directory, and
	// bubblewrap cannot bind a relative path into the sandbox: it dies with "Can't mkdir parents
	// for lib/x86_64-linux-gnu/webkitgtk-6.0" and webkit aborts. The sandbox cannot run from this
	// bundle at all, for the narrow guard it is here; see allowWebViewToStart.
	_ = os.Setenv("WEBKIT_DISABLE_SANDBOX_THIS_IS_DANGEROUS", "1")

	// The bundled GTK is 4.18, whose Wayland backend crashes opening the display against KWin 6.8
	// (the dmabuf feedback it now sends, at version 6, ends in a NULL dereference in tranche_done).
	// GTK 4.24 handles it, but the bundle is whatever the build image ships. Through XWayland it
	// opens, with Wayland behind it for a desktop that has no XWayland. Only a default: a GDK_BACKEND
	// the player sets is kept.
	if _, set := os.LookupEnv("GDK_BACKEND"); !set {
		_ = os.Setenv("GDK_BACKEND", "x11,wayland")
	}
}
