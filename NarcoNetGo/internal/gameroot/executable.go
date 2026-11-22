package gameroot

import (
	"os"
	"path/filepath"
	"strings"
)

// Executable is the file the user launched, symlinks resolved.
//
// Normally that is os.Executable. Inside an AppImage it is not: the binary runs from a temporary
// mount such as /tmp/.mount_NarcoNXXXX/usr/bin, which says nothing about where the person put the
// .AppImage, and is gone as soon as the program exits. The AppImage runtime records the real file
// in APPIMAGE and the mount in APPDIR, and that file is what has to be searched from — and pointed
// at by a shortcut.
func Executable() (string, error) {
	executable, err := os.Executable()
	if err != nil {
		return "", err
	}

	if resolved, resolveErr := filepath.EvalSymlinks(executable); resolveErr == nil {
		executable = resolved
	}

	return appImageOr(executable, os.Getenv("APPIMAGE"), os.Getenv("APPDIR")), nil
}

// appImageOr returns the AppImage file when executable is running from inside its mount.
//
// Both variables are inherited by everything an AppImage starts, so APPIMAGE alone is not enough:
// a program launched from some other AppImage would otherwise go looking next to that one. Only
// when this binary sits inside APPDIR is it the AppImage's own.
func appImageOr(executable, appImage, appDir string) string {
	if appImage == "" || appDir == "" || !filepath.IsAbs(appImage) {
		return executable
	}

	relative, err := filepath.Rel(appDir, executable)
	if err != nil || relative == ".." || strings.HasPrefix(relative, ".."+string(filepath.Separator)) {
		return executable
	}

	return appImage
}
