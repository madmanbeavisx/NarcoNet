package main

import (
	"io"
	"log"
	"os"
	"path/filepath"
	"strings"

	"gitlab.com/flir063-spt/narconet/narconetgo/internal/runner"
)

// runnerVersion is what this build reports, for the first line of the log.
func runnerVersion() string { return "NarcoNet " + runner.Version }

// logFileName sits beside the window state, which is the other thing this program keeps for itself.
const logFileName = "narconetgui.log"

// startLogging sends the log to a file as well as to the terminal.
//
// The Windows build is linked -H windowsgui, which hides the console and discards everything written
// to it: a startup failure exits with no message, and a geometry that could not be saved says
// nothing. Every message this program already writes was invisible on the one platform where being
// able to read them matters most.
//
// Two runs are kept: this one and the one before it. Appending would grow without limit, and
// keeping only the current run loses the evidence whenever the answer is "it worked the time before".
//
// The file is left open for the life of the process. Nothing here buffers, so every message has
// reached the operating system by the time it returns — and the paths worth reading about are the
// ones that end in log.Fatal, which no deferred close would run for anyway.
func startLogging() {
	for _, path := range logDestinations() {
		if err := os.MkdirAll(filepath.Dir(path), 0o755); err != nil {
			continue
		}

		keepPrevious(path)

		file, err := os.OpenFile(path, os.O_CREATE|os.O_WRONLY|os.O_TRUNC, 0o644)
		if err != nil {
			continue
		}

		log.SetOutput(bothOf(os.Stderr, file))
		log.Printf("narconet: %s, logging to %s", runnerVersion(), path)

		return
	}
}

// keepPrevious moves the last run's log aside, over whatever was there before it. Two runs is the
// whole of the retention: the rename drops the third.
//
// Best effort. A log that could not be moved aside is not a reason to start without one, and the
// first run of all has nothing to move.
func keepPrevious(path string) {
	_ = os.Rename(path, previousLog(path))
}

// previousLog is where the run before this one is kept: narconetgui.log becomes
// narconetgui.previous.log, so the two sort together and neither looks like a stray.
func previousLog(path string) string {
	extension := filepath.Ext(path)

	return strings.TrimSuffix(path, extension) + ".previous" + extension
}

// logDestinations is where the log may go, best first. The temporary directory is the fallback for
// a system that will not say where user files belong — which is itself something worth reading
// about, and unreadable if the only place to say it is the file that could not be opened.
func logDestinations() []string {
	var paths []string

	if directory, err := os.UserConfigDir(); err == nil {
		paths = append(paths, filepath.Join(directory, "NarcoNet", logFileName))
	}

	return append(paths, filepath.Join(os.TempDir(), logFileName))
}

// bothOf writes to each in turn and does not stop at the first refusal, which io.MultiWriter does.
// Under -H windowsgui the standard error handle is not valid, so a multi-writer holding it would
// fail on it and never reach the file.
type bothWriter struct{ writers []io.Writer }

func bothOf(writers ...io.Writer) io.Writer { return &bothWriter{writers: writers} }

func (b *bothWriter) Write(payload []byte) (int, error) {
	for _, writer := range b.writers {
		_, _ = writer.Write(payload)
	}

	return len(payload), nil
}
