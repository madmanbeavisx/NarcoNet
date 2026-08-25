package main

import (
	"os"
	"path/filepath"
)

// Inside an AppImage the bundled webkit still looks for its injected bundle at the absolute path it
// was compiled with. That one has an environment variable, unlike the helper processes, which
// appimagefix rewrites at packaging time.
//
// The location comes from the executable rather than APPDIR: AppRun does not export it.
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

	_ = os.Setenv("WEBKIT_INJECTED_BUNDLE_PATH", bundles[0])
}
