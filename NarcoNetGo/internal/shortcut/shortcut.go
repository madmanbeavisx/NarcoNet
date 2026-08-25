// Package shortcut makes a launcher for one server.
//
// A shortcut per server rather than a saved default: one executable serves them all, and which one
// you meant is visible in the thing you clicked. A saved default would pin an install to one server
// and quietly stop asking, which is hard to undo if you do not know it happened.
//
// Shared by both clients because they write the same file for the same reason. Only the name on it
// differs — "NarcoNet Sync" for the console one, "NarcoNet" for the window — so that is a parameter
// rather than a second copy of the platform handling.
package shortcut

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

// timeout bounds the shell call that writes a .lnk.
const timeout = 30 * time.Second

// Target is the launcher to make.
type Target struct {
	// Label is what the thing is called, before the server name in brackets.
	Label string

	// Executable is what the launcher runs.
	Executable string

	// ServerName is both what --server-name is set to and what the launcher is named after.
	ServerName string

	// Description is the one line the player may see on hover. Free text: this is the only part
	// that has to say what the executable actually does.
	Description string
}

// IsWindows is where the .lnk route applies; everywhere else gets a shell script.
func IsWindows() bool {
	return runtime.GOOS == "windows"
}

// Create makes the launcher and returns where it put it.
func Create(ctx context.Context, target Target) (string, error) {
	if IsWindows() {
		return createWindowsShortcut(ctx, target)
	}

	return createShellLauncher(target)
}

// Name is what the player will see, so it names the server.
func Name(target Target) string {
	return target.Label + " (" + target.ServerName + ")"
}

// createWindowsShortcut writes a .lnk on the desktop through the shell's own COM object, so it is a
// real shortcut the player can move, rename or pin.
func createWindowsShortcut(ctx context.Context, target Target) (string, error) {
	file, err := os.CreateTemp("", "narconet-shortcut-*.ps1")
	if err != nil {
		return "", err
	}

	defer func() { _ = os.Remove(file.Name()) }()

	if _, err := file.WriteString(WindowsScript(target)); err != nil {
		_ = file.Close()
		return "", err
	}

	if err := file.Close(); err != nil {
		return "", err
	}

	// Bounded: a shortcut is a convenience, and a wedged shell must not hold up what asked for it.
	ctx, cancel := context.WithTimeout(ctx, timeout)
	defer cancel()

	output, err := exec.CommandContext(ctx,
		"powershell", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", file.Name(),
	).Output()
	if err != nil {
		return "", fmt.Errorf("powershell could not create the shortcut: %w", err)
	}

	return strings.TrimSpace(string(output)), nil
}

// WindowsScript builds the PowerShell that writes the .lnk. Everything interpolated is quoted: a
// server name comes from the launcher's settings, not from this program.
func WindowsScript(target Target) string {
	return strings.Join([]string{
		`$desktop = [Environment]::GetFolderPath('Desktop')`,
		`$path = Join-Path $desktop ` + powerShellString(Name(target)+".lnk"),
		`$shell = New-Object -ComObject WScript.Shell`,
		`$link = $shell.CreateShortcut($path)`,
		`$link.TargetPath = ` + powerShellString(target.Executable),
		`$link.Arguments = ` + powerShellString(`--server-name "`+target.ServerName+`"`),
		// Derived there rather than here: Go's path handling only understands Windows separators
		// when it is running on Windows.
		`$link.WorkingDirectory = Split-Path -Parent $link.TargetPath`,
		`$link.Description = ` + powerShellString(target.Description),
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
func createShellLauncher(target Target) (string, error) {
	path := filepath.Join(filepath.Dir(target.Executable), ScriptName(target))

	script := "#!/bin/sh\n" +
		"# " + target.Description + ". Created by " + target.Label + ".\n" +
		"exec " + shellString(target.Executable) +
		" --server-name " + shellString(target.ServerName) + ` "$@"` + "\n"

	if err := os.WriteFile(path, []byte(script), 0o755); err != nil {
		return "", err
	}

	return path, nil
}

// ScriptName is the launcher name as a filename.
func ScriptName(target Target) string {
	return slug(target.Label) + "-" + slug(target.ServerName) + ".sh"
}

func slug(value string) string {
	name := strings.ToLower(value)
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

	return strings.Trim(name, "-")
}

func shellString(value string) string {
	return "'" + strings.ReplaceAll(value, "'", `'\''`) + "'"
}

// Words describe the thing this platform makes, so a prompt does not tell a Linux player to edit a
// shortcut Target, or promise a name that is not the one created.
type Words struct {
	Noun     string
	Holds    string
	Question string
	Use      string
	Another  string
}

// Say is the wording for what Create would actually make here.
func Say(target Target) Words {
	if IsWindows() {
		return Words{
			Noun:     "a shortcut per server",
			Holds:    "Its Target just needs:",
			Question: fmt.Sprintf("Put %q on your desktop now?", Name(target)),
			Use:      "Use it instead of the executable and this question will not come back.",
			Another:  "Copy it for another server and change the name in its Target.",
		}
	}

	return Words{
		Noun:     "a small launcher script per server",
		Holds:    "It just adds:",
		Question: fmt.Sprintf("Create %q beside the executable now?", ScriptName(target)),
		Use:      "Run it instead of the executable and this question will not come back.",
		Another:  "Copy it for another server and change the name inside.",
	}
}
