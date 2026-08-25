package shortcut

import (
	"os"
	"path/filepath"
	"strings"
	"testing"
)

// sync is the console client's launcher, which is what these tests were written against and what
// must keep coming out byte for byte.
func sync(serverName string) Target {
	return Target{
		Label:       "NarcoNet Sync",
		Executable:  "narconetsync",
		ServerName:  serverName,
		Description: "Sync NarcoNet against " + serverName + " before starting the game",
	}
}

func TestShortcutNameNamesTheServer(t *testing.T) {
	// It is what the player reads to tell two of them apart.
	if got := Name(sync("Friends")); got != "NarcoNet Sync (Friends)" {
		t.Errorf("got %q", got)
	}
}

func TestTheLabelIsWhatChangesBetweenClients(t *testing.T) {
	// The window and the console client each make their own, and a player may hold both.
	window := Target{Label: "NarcoNet", ServerName: "Friends"}

	if got := Name(window); got != "NarcoNet (Friends)" {
		t.Errorf("got %q, want NarcoNet (Friends)", got)
	}

	if Name(window) == Name(sync("Friends")) {
		t.Error("the two clients' launchers must not collide")
	}

	if ScriptName(window) == ScriptName(sync("Friends")) {
		t.Errorf("both wrote %q", ScriptName(window))
	}
}

func TestAShellLauncherRunsTheExecutableForOneServer(t *testing.T) {
	if IsWindows() {
		t.Skip("shell launchers are the fallback for platforms without .lnk files")
	}

	directory := t.TempDir()
	executable := filepath.Join(directory, "narconetsync")

	target := sync("Friends")
	target.Executable = executable

	path, err := Create(t.Context(), target)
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
		if got := ScriptName(sync(name)); got != expected {
			t.Errorf("ScriptName(%q) = %q, want %q", name, got, expected)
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
	if IsWindows() {
		t.Skip("shell launchers are the fallback for platforms without .lnk files")
	}

	directory := t.TempDir()

	target := sync(`Bob's; rm -rf /`)
	target.Executable = filepath.Join(directory, "narconetsync")

	path, err := Create(t.Context(), target)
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
	target := sync("Friends")
	target.Executable = `C:\Game\BepInEx\plugins\MadManBeavis-NarcoNet\NarcoNetSync.exe`

	script := WindowsScript(target)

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
	target := sync(`Bob's'; Remove-Item C:\ -Recurse`)
	target.Executable = `C:\NarcoNetSync.exe`

	script := WindowsScript(target)

	// The arguments are where a name that closed its quoting would become code, so assert on that
	// line exactly rather than on the script as a whole — a looser check passes or fails on the
	// wording of the description, which has nothing to do with quoting.
	quoted := `$link.Arguments = '--server-name "Bob''s''; Remove-Item C:\ -Recurse"'`
	if !strings.Contains(script, quoted) {
		t.Errorf("the server name should reach the arguments doubled and quoted, got:\n%s", script)
	}
}

func TestThePromptWordsMatchWhatIsActuallyCreated(t *testing.T) {
	say := Say(sync("Friends"))

	if IsWindows() {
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
	target := sync("Friends")
	say := Say(target)

	expected := ScriptName(target)
	if IsWindows() {
		expected = Name(target)
	}

	if !strings.Contains(say.Question, expected) {
		t.Errorf("the question should name %q, got %q", expected, say.Question)
	}
}
