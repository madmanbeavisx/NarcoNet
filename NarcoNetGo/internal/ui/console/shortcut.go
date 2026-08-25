package console

import (
	"context"
	"fmt"
	"os"
	"os/exec"
	"path/filepath"
	"runtime"
	"strings"
	"time"
)

// shortcutTimeout bounds the shell call that writes a .lnk.
const shortcutTimeout = 30 * time.Second

// isWindows is where the .lnk route applies; everywhere else gets a shell script.
func isWindows() bool {
	return runtime.GOOS == "windows"
}

// createShortcut makes a launcher for one server beside the ones already there, and returns where
// it put it.
//
// A shortcut per server rather than a saved default: one executable serves them all, and which one
// you meant is visible in the thing you clicked.
func createShortcut(ctx context.Context, executable, serverName string) (string, error) {
	if isWindows() {
		return createWindowsShortcut(ctx, executable, serverName)
	}

	return createShellLauncher(executable, serverName)
}

// shortcutName is what the player will see, so it names the server.
func shortcutName(serverName string) string {
	return "NarcoNet Sync (" + serverName + ")"
}

// createWindowsShortcut writes a .lnk on the desktop through the shell's own COM object, so it is a
// real shortcut the player can move, rename or pin.
func createWindowsShortcut(ctx context.Context, executable, serverName string) (string, error) {
	file, err := os.CreateTemp("", "narconet-shortcut-*.ps1")
	if err != nil {
		return "", err
	}

	defer func() { _ = os.Remove(file.Name()) }()

	if _, err := file.WriteString(windowsShortcutScript(executable, serverName)); err != nil {
		_ = file.Close()
		return "", err
	}

	if err := file.Close(); err != nil {
		return "", err
	}

	// Bounded: a shortcut is a convenience, and a wedged shell must not hold up the sync.
	ctx, cancel := context.WithTimeout(ctx, shortcutTimeout)
	defer cancel()

	output, err := exec.CommandContext(ctx,
		"powershell", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", file.Name(),
	).Output()
	if err != nil {
		return "", fmt.Errorf("powershell could not create the shortcut: %w", err)
	}

	return strings.TrimSpace(string(output)), nil
}

// windowsShortcutScript builds the PowerShell that writes the .lnk. Everything interpolated is
// quoted: a server name comes from the launcher's settings, not from this program.
func windowsShortcutScript(executable, serverName string) string {
	return strings.Join([]string{
		`$desktop = [Environment]::GetFolderPath('Desktop')`,
		`$path = Join-Path $desktop ` + powerShellString(shortcutName(serverName)+".lnk"),
		`$shell = New-Object -ComObject WScript.Shell`,
		`$link = $shell.CreateShortcut($path)`,
		`$link.TargetPath = ` + powerShellString(executable),
		`$link.Arguments = ` + powerShellString(`--server-name "`+serverName+`"`),
		// Derived there rather than here: Go's path handling only understands Windows separators
		// when it is running on Windows.
		`$link.WorkingDirectory = Split-Path -Parent $link.TargetPath`,
		`$link.Description = ` + powerShellString("Sync NarcoNet against "+serverName+" before starting the game"),
		`$link.Save()`,
		`Write-Output $path`,
	}, "\n")
}

// powerShellString quotes a value for the script. Single quotes take nothing but themselves, which
// doubling escapes.
func powerShellString(value string) string {
	return "'" + strings.ReplaceAll(value, "'", "''") + "'"
}

// createShellLauncher is the same idea where there are no .lnk files: a small script beside the
// executable, which a desktop environment will happily take as a launcher target.
func createShellLauncher(executable, serverName string) (string, error) {
	path := filepath.Join(filepath.Dir(executable), shellLauncherName(serverName))

	script := "#!/bin/sh\n" +
		"# Syncs NarcoNet against " + serverName + ". Created by NarcoNetSync.\n" +
		"exec " + shellString(executable) + " --server-name " + shellString(serverName) + ` "$@"` + "\n"

	if err := os.WriteFile(path, []byte(script), 0o755); err != nil {
		return "", err
	}

	return path, nil
}

// shellLauncherName is the shortcut name as a filename.
func shellLauncherName(serverName string) string {
	name := strings.ToLower(serverName)
	name = strings.Map(func(character rune) rune {
		switch {
		case character >= 'a' && character <= 'z', character >= '0' && character <= '9':
			return character
		default:
			return '-'
		}
	}, name)

	for strings.Contains(name, "--") {
		name = strings.ReplaceAll(name, "--", "-")
	}

	return "narconet-sync-" + strings.Trim(name, "-") + ".sh"
}

func shellString(value string) string {
	return "'" + strings.ReplaceAll(value, "'", `'\''`) + "'"
}

// words describe the thing this platform makes, so the prompt does not tell a Linux player to edit
// a shortcut Target, or promise a name that is not the one created.
type words struct {
	Noun     string
	Holds    string
	Question string
	Use      string
	Another  string
}

func platformWords(serverName string) words {
	if isWindows() {
		return words{
			Noun:     "a shortcut per server",
			Holds:    "Its Target just needs:",
			Question: fmt.Sprintf("Put %q on your desktop now?", shortcutName(serverName)),
			Use:      "Use it instead of the executable and this question will not come back.",
			Another:  "Copy it for another server and change the name in its Target.",
		}
	}

	return words{
		Noun:     "a small launcher script per server",
		Holds:    "It just adds:",
		Question: fmt.Sprintf("Create %q beside the executable now?", shellLauncherName(serverName)),
		Use:      "Run it instead of the executable and this question will not come back.",
		Another:  "Copy it for another server and change the name inside.",
	}
}
