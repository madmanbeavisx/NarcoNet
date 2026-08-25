package console

import (
	"os"
	"path/filepath"
	"strings"
	"testing"
)

func TestShortcutNameNamesTheServer(t *testing.T) {
	// It is what the player reads to tell two of them apart.
	if got := shortcutName("Friends"); got != "NarcoNet Sync (Friends)" {
		t.Errorf("got %q", got)
	}
}

func TestAShellLauncherRunsTheExecutableForOneServer(t *testing.T) {
	if isWindows() {
		t.Skip("shell launchers are the fallback for platforms without .lnk files")
	}

	directory := t.TempDir()
	executable := filepath.Join(directory, "narconetsync")

	path, err := createShellLauncher(executable, "Friends")
	if err != nil {
		t.Fatalf("creating the launcher: %v", err)
	}

	if filepath.Dir(path) != directory {
		t.Errorf("got %q, want it beside the executable", path)
	}

	info, err := os.Stat(path)
	if err != nil {
		t.Fatalf("stat: %v", err)
	}

	if info.Mode()&0o111 == 0 {
		t.Errorf("mode %v, want it executable", info.Mode())
	}

	body, err := os.ReadFile(path)
	if err != nil {
		t.Fatalf("reading it: %v", err)
	}

	for _, expected := range []string{executable, "--server-name", "Friends", `"$@"`} {
		if !strings.Contains(string(body), expected) {
			t.Errorf("the launcher should contain %q, got:\n%s", expected, body)
		}
	}
}

func TestALauncherNameSurvivesAwkwardServerNames(t *testing.T) {
	cases := map[string]string{
		"Friends":       "narconet-sync-friends.sh",
		"My Server 2":   "narconet-sync-my-server-2.sh",
		"  Odd/Name!  ": "narconet-sync-odd-name.sh",
		"Ünïcödé":       "narconet-sync-n-c-d.sh",
	}

	for name, expected := range cases {
		if got := shellLauncherName(name); got != expected {
			t.Errorf("shellLauncherName(%q) = %q, want %q", name, got, expected)
		}
	}
}

func TestQuotingKeepsAServerNameFromEscapingTheScript(t *testing.T) {
	// Server names come from the launcher's settings file, so they are not this program's to trust.
	if got := shellString(`it's`); got != `'it'\''s'` {
		t.Errorf("shellString: got %q", got)
	}

	if got := powerShellString(`it's`); got != `'it''s'` {
		t.Errorf("powerShellString: got %q", got)
	}
}

func TestAShellLauncherQuotesWhatItRuns(t *testing.T) {
	if isWindows() {
		t.Skip("shell launchers are the fallback for platforms without .lnk files")
	}

	directory := t.TempDir()
	executable := filepath.Join(directory, "narconetsync")

	path, err := createShellLauncher(executable, `Bob's; rm -rf /`)
	if err != nil {
		t.Fatalf("creating the launcher: %v", err)
	}

	body, err := os.ReadFile(path)
	if err != nil {
		t.Fatalf("reading it: %v", err)
	}

	if strings.Contains(string(body), "; rm -rf /\n") {
		t.Errorf("the server name reached the script unquoted:\n%s", body)
	}

	if !strings.Contains(string(body), `'Bob'\''s; rm -rf /'`) {
		t.Errorf("the server name should be quoted, got:\n%s", body)
	}
}

func TestTheWindowsScriptBuildsTheShortcutWeMean(t *testing.T) {
	// Not runnable here, so assert on what would be handed to PowerShell.
	script := windowsShortcutScript(`C:\Game\BepInEx\plugins\MadManBeavis-NarcoNet\NarcoNetSync.exe`, "Friends")

	for _, expected := range []string{
		`[Environment]::GetFolderPath('Desktop')`,
		`'NarcoNet Sync (Friends).lnk'`,
		`$link.TargetPath = 'C:\Game\BepInEx\plugins\MadManBeavis-NarcoNet\NarcoNetSync.exe'`,
		`$link.Arguments = '--server-name "Friends"'`,
		`$link.WorkingDirectory = Split-Path -Parent $link.TargetPath`,
		`$link.Save()`,
		`Write-Output $path`,
	} {
		if !strings.Contains(script, expected) {
			t.Errorf("the script should contain %q, got:\n%s", expected, script)
		}
	}
}

func TestTheWindowsScriptQuotesAnAwkwardServerName(t *testing.T) {
	script := windowsShortcutScript(`C:\NarcoNetSync.exe`, `Bob's'; Remove-Item C:\ -Recurse`)

	// A quote that closed the string would let the rest run as code.
	if strings.Contains(script, `Remove-Item C:\ -Recurse'`+"\n") {
		t.Errorf("the server name escaped its quoting:\n%s", script)
	}

	if !strings.Contains(script, `Bob''s''; Remove-Item`) {
		t.Errorf("single quotes should be doubled, got:\n%s", script)
	}
}

func TestThePromptWordsMatchWhatIsActuallyCreated(t *testing.T) {
	say := platformWords("Friends")

	if isWindows() {
		if !strings.Contains(say.Holds, "Target") {
			t.Errorf("Windows wording should talk about a shortcut Target, got %q", say.Holds)
		}

		return
	}

	// Telling a Linux player to edit a shortcut's Target would be nonsense.
	for _, phrase := range []string{say.Noun, say.Holds, say.Question, say.Use, say.Another} {
		if strings.Contains(phrase, "Target") || strings.Contains(phrase, "shortcut") {
			t.Errorf("wording outside Windows should not mention shortcuts or Targets, got %q", phrase)
		}
	}
}

func TestThePromptNamesTheFileItWillCreate(t *testing.T) {
	// Promising one name and writing another is how a player loses track of what they clicked.
	say := platformWords("Friends")

	expected := shellLauncherName("Friends")
	if isWindows() {
		expected = shortcutName("Friends")
	}

	if !strings.Contains(say.Question, expected) {
		t.Errorf("the question should name %q, got %q", expected, say.Question)
	}
}
