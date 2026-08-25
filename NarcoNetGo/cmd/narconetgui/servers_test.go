package main

import (
	"os"
	"path/filepath"
	"testing"

	"gitlab.com/flir063-spt/narconet/narconetgo/internal/runner"
)

func install(t *testing.T, launcher string) string {
	t.Helper()
	root := t.TempDir()
	if err := os.MkdirAll(filepath.Join(root, "BepInEx"), 0o755); err != nil {
		t.Fatal(err)
	}
	if launcher != "" {
		dir := filepath.Join(root, "SPT_Runtime", "user", "Launcher")
		if err := os.MkdirAll(dir, 0o755); err != nil {
			t.Fatal(err)
		}
		if err := os.WriteFile(filepath.Join(dir, "LauncherSettings.json"), []byte(launcher), 0o644); err != nil {
			t.Fatal(err)
		}
	}
	return root
}

const twoServers = `{"Servers":[
  {"Name":"Friends","IpAddress":"10.0.0.5:6969","ServerId":"aaa"},
  {"Name":"Solo","IpAddress":"10.0.0.6:6969","ServerId":"bbb"}]}`

func TestAmbiguousLauncherAsksRatherThanPicking(t *testing.T) {
	root := install(t, twoServers)
	s := &NarcoNetService{options: runner.Options{GameDir: root}}

	choice := s.Servers()
	if choice.Chosen != "" {
		t.Errorf("chose %q; it must ask", choice.Chosen)
	}
	if len(choice.Servers) != 3 {
		t.Errorf("listed %d, want local + 2", len(choice.Servers))
	}
	if choice.Reason == "" {
		t.Error("want a reason to show the picker")
	}
}

func TestServerNameFlagPinsIt(t *testing.T) {
	root := install(t, twoServers)
	s := &NarcoNetService{options: runner.Options{GameDir: root, ServerName: "Solo"}}

	choice := s.Servers()
	if choice.Chosen != "bbb" {
		t.Errorf("chosen = %q, want bbb", choice.Chosen)
	}
	if !choice.Pinned {
		t.Error("a shortcut's choice should read as pinned")
	}
	url, err := s.selected()
	if err != nil || url != "https://10.0.0.6:6969" {
		t.Errorf("selected = %q, %v", url, err)
	}
}

func TestPickingInTheWindowSettlesIt(t *testing.T) {
	root := install(t, twoServers)
	s := &NarcoNetService{options: runner.Options{GameDir: root}}

	if err := s.ChooseServer("aaa"); err != nil {
		t.Fatalf("choosing: %v", err)
	}
	if got := s.Servers().Chosen; got != "aaa" {
		t.Errorf("chosen = %q", got)
	}
	if s.Servers().Pinned {
		t.Error("a choice made here is not pinned; it is still offerable as a shortcut")
	}
	url, _ := s.selected()
	if url != "https://10.0.0.5:6969" {
		t.Errorf("selected = %q", url)
	}
}

func TestNoInstallStillLooksAtTheLocalServer(t *testing.T) {
	// Running the binary from the repo. It must keep working, now on purpose.
	s := &NarcoNetService{options: runner.Options{GameDir: filepath.Join(t.TempDir(), "nowhere")}}

	choice := s.Servers()
	if choice.InstallFound {
		t.Error("there is no install here")
	}
	url, err := s.selected()
	if err != nil || url != "https://127.0.0.1:6969" {
		t.Errorf("selected = %q, %v; want the local server", url, err)
	}
}

func TestWithNoInstallNoLauncherIsReadFromTheWorkingDirectory(t *testing.T) {
	// The window runs from anywhere. Reading SPT_Runtime/user/Launcher relative to wherever it was
	// started would hand it a stranger's server list, which is how this went wrong before.
	t.Chdir(install(t, twoServers))

	s := &NarcoNetService{options: runner.Options{GameDir: filepath.Join(t.TempDir(), "nowhere")}}

	choice := s.Servers()
	if len(choice.Servers) != 1 {
		t.Errorf("listed %d servers, want only the built-in one", len(choice.Servers))
	}

	for _, server := range choice.Servers {
		if server.Name == "Friends" || server.Name == "Solo" {
			t.Errorf("picked up %q from the working directory", server.Name)
		}
	}
}

func TestAnExplicitURLBypassesTheLauncher(t *testing.T) {
	root := install(t, twoServers)
	s := &NarcoNetService{options: runner.Options{GameDir: root, Server: "https://elsewhere:6969"}}

	url, err := s.selected()
	if err != nil || url != "https://elsewhere:6969" {
		t.Errorf("selected = %q, %v", url, err)
	}
	if !s.Servers().Pinned {
		t.Error("an explicit URL leaves nothing to choose")
	}
}
