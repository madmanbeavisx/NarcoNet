package apply

import (
	"context"
	"crypto/sha256"
	"encoding/hex"
	"io/fs"
	"net/http"
	"net/http/httptest"
	"os"
	"path/filepath"
	"strconv"
	"strings"
	"testing"

	"gitlab.com/flir063-spt/narconet/narconetgo/internal/api"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/client"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/syncplan"
)

const (
	served      = "the real contents"
	servedPath  = "BepInEx/plugins/AnyMod.dll"
	alreadyHeld = "the copy already installed"
	mangled     = "something else entirely"
)

func sha256Of(contents string) string {
	sum := sha256.Sum256([]byte(contents))

	return hex.EncodeToString(sum[:])
}

// readServed reads the one file every test in here downloads.
func readServed(t *testing.T, root string) string {
	t.Helper()

	contents, err := os.ReadFile(filepath.Join(root, filepath.FromSlash(servedPath)))
	if err != nil {
		t.Fatalf("reading %s: %v", servedPath, err)
	}

	return string(contents)
}

func listFiles(t *testing.T, root string) []string {
	t.Helper()

	var found []string

	err := filepath.WalkDir(root, func(path string, entry fs.DirEntry, err error) error {
		if err != nil {
			return err
		}

		if !entry.IsDir() {
			found = append(found, path)
		}

		return nil
	})
	if err != nil {
		t.Fatalf("walking %s: %v", root, err)
	}

	return found
}

// serveFixedBody stands in for the server, handing back the same body for any fetch.
func serveFixedBody(t *testing.T, body string) *client.Client {
	t.Helper()

	server := httptest.NewServer(http.HandlerFunc(func(writer http.ResponseWriter, _ *http.Request) {
		_, _ = writer.Write([]byte(body))
	}))
	t.Cleanup(server.Close)

	narconet, err := client.New(client.Options{ServerURL: server.URL})
	if err != nil {
		t.Fatalf("building a client: %v", err)
	}

	return narconet
}

// serveTo points an applier at a fixed body and takes the backoff out of its retries, since a
// mismatch test deliberately exhausts all five attempts.
func serveTo(t *testing.T, applier *Applier, body string) {
	t.Helper()

	applier.Client = serveFixedBody(t, body)
	applier.RetryDelay = -1
}

func planFor(hash string) syncplan.Plan {
	return syncplan.Plan{Paths: []syncplan.PathPlan{{
		SyncPath: api.SyncPath{Path: "BepInEx/plugins"},
		Added:    []string{servedPath},
		Hashes:   map[string]string{servedPath: hash},
	}}}
}

func TestDownloadLandsWhenTheHashMatches(t *testing.T) {
	applier, root := newInstall(t)
	serveTo(t, applier, served)

	result, err := applier.Apply(context.Background(), planFor(sha256Of(served)), true)
	if err != nil {
		t.Fatalf("unexpected error: %v", err)
	}

	if len(result.Problems) != 0 {
		t.Fatalf("unexpected problems: %v", result.Problems)
	}

	if got := readServed(t, root); got != served {
		t.Errorf("got %q, want %q", got, served)
	}
}

// The case the check exists for: a body that is not what was advertised must not be installed, and
// whatever the client already had must survive untouched.
func TestDownloadIsDiscardedWhenTheHashDoesNotMatch(t *testing.T) {
	applier, root := newInstall(t)
	serveTo(t, applier, mangled)

	write(t, root, servedPath, alreadyHeld)

	result, err := applier.Apply(context.Background(), planFor(sha256Of(served)), true)
	if err != nil {
		t.Fatalf("unexpected error: %v", err)
	}

	if got := readServed(t, root); got != alreadyHeld {
		t.Errorf("the installed copy was replaced with %q", got)
	}

	if result.Downloaded != 0 {
		t.Errorf("counted %d downloads, want 0", result.Downloaded)
	}

	// Both hashes named: a report saying only "does not match" leaves an admin no way to tell a
	// mangled transfer from a listing that has gone stale under them.
	if len(result.Problems) != 1 || !strings.Contains(result.Problems[0], "does not match") {
		t.Fatalf("problems = %v, want one naming the mismatch", result.Problems)
	}

	for _, hash := range []string{sha256Of(served), sha256Of(mangled)} {
		if !strings.Contains(result.Problems[0], hash) {
			t.Errorf("the mismatch should name %s:\n%s", hash, result.Problems[0])
		}
	}
}

func TestDiscardedDownloadLeavesNoPartFile(t *testing.T) {
	applier, root := newInstall(t)
	serveTo(t, applier, mangled)

	if _, err := applier.Apply(context.Background(), planFor(sha256Of(served)), true); err != nil {
		t.Fatalf("unexpected error: %v", err)
	}

	if exists(root, servedPath) {
		t.Error("a rejected download must not reach the destination")
	}

	for _, leftover := range listFiles(t, root) {
		if strings.HasSuffix(leftover, ".narconet_part") {
			t.Errorf("left a part file behind: %s", leftover)
		}
	}
}

// A retry has to start from an empty file. The retry used to run inside the client, writing every
// attempt into the same writer, so a transfer that died halfway and then succeeded produced the tail
// of one body appended to the whole of the next — installed, because nothing checked.
func TestRetryAfterAPartialBodyDoesNotConcatenate(t *testing.T) {
	applier, root := newInstall(t)

	var attempts int
	server := httptest.NewServer(http.HandlerFunc(func(writer http.ResponseWriter, _ *http.Request) {
		attempts++
		if attempts == 1 {
			// Promise the whole body, send a fragment, hang up. The client sees a short read.
			writer.Header().Set("Content-Length", strconv.Itoa(len(served)))
			_, _ = writer.Write([]byte(served[:5]))

			return
		}

		_, _ = writer.Write([]byte(served))
	}))
	t.Cleanup(server.Close)

	narconet, err := client.New(client.Options{ServerURL: server.URL})
	if err != nil {
		t.Fatalf("building a client: %v", err)
	}

	applier.Client = narconet
	applier.RetryDelay = -1

	result, err := applier.Apply(context.Background(), planFor(sha256Of(served)), true)
	if err != nil {
		t.Fatalf("unexpected error: %v", err)
	}

	if len(result.Problems) != 0 {
		t.Fatalf("unexpected problems: %v", result.Problems)
	}

	if attempts < 2 {
		t.Fatalf("the first attempt was meant to fail, saw %d attempt(s)", attempts)
	}

	if got := readServed(t, root); got != served {
		t.Errorf("got %q, want %q", got, served)
	}
}

// An empty advertised hash means the server could not read the file. Refusing it would make the
// file impossible to download at all, so the check is skipped instead.
func TestDownloadLandsWhenNoHashWasAdvertised(t *testing.T) {
	applier, root := newInstall(t)
	serveTo(t, applier, served)

	result, err := applier.Apply(context.Background(), planFor(""), true)
	if err != nil {
		t.Fatalf("unexpected error: %v", err)
	}

	if len(result.Problems) != 0 {
		t.Fatalf("unexpected problems: %v", result.Problems)
	}

	if got := readServed(t, root); got != served {
		t.Errorf("got %q, want %q", got, served)
	}
}
