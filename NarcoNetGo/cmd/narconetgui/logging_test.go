package main

import (
	"os"
	"path/filepath"
	"testing"
)

func TestThePreviousLogSitsBesideTheCurrentOne(t *testing.T) {
	// Same directory, same extension, sorting next to it. A '.log.1' beside a '.log' reads as a
	// stray that something failed to clean up.
	if got := previousLog(filepath.Join("somewhere", "narconetgui.log")); got != filepath.Join("somewhere", "narconetgui.previous.log") {
		t.Errorf("got %q", got)
	}
}

func TestTwoRunsAreKeptAndTheThirdDropsTheOldest(t *testing.T) {
	directory := t.TempDir()
	path := filepath.Join(directory, logFileName)

	// Three runs, each writing its own line where the last one left off.
	for _, run := range []string{"first", "second", "third"} {
		keepPrevious(path)

		if err := os.WriteFile(path, []byte(run), 0o600); err != nil {
			t.Fatalf("writing %s: %v", run, err)
		}
	}

	if got := read(t, path); got != "third" {
		t.Errorf("the current log holds %q, want the run that just happened", got)
	}

	if got := read(t, previousLog(path)); got != "second" {
		t.Errorf("the previous log holds %q, want the run before this one", got)
	}

	// Two files and no more: the first run is gone rather than kept under a third name.
	entries, err := os.ReadDir(directory)
	if err != nil {
		t.Fatal(err)
	}

	if len(entries) != 2 {
		t.Errorf("kept %d file(s), want the current run and the one before it", len(entries))
	}
}

func TestAFirstRunWithNothingToMoveAsideIsNotAFailure(t *testing.T) {
	path := filepath.Join(t.TempDir(), logFileName)

	keepPrevious(path)

	if _, err := os.Stat(previousLog(path)); !os.IsNotExist(err) {
		t.Errorf("a run with no predecessor invented one: %v", err)
	}
}

func read(t *testing.T, path string) string {
	t.Helper()

	contents, err := os.ReadFile(path)
	if err != nil {
		t.Fatalf("reading %s: %v", path, err)
	}

	return string(contents)
}
