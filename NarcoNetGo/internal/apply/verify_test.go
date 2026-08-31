package apply

import (
	"context"
	"crypto/sha256"
	"encoding/hex"
	"fmt"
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

// serveBodyAndHashes stands in for a server that answers both a fetch and a hash listing, counting
// how often each is asked for.
func serveBodyAndHashes(t *testing.T, body, advertised string) (narconet *client.Client, listings, fetches *int) {
	t.Helper()

	var asked, fetched int

	server := httptest.NewServer(http.HandlerFunc(func(writer http.ResponseWriter, request *http.Request) {
		if strings.Contains(request.URL.Path, "hashes") {
			asked++
			writer.Header().Set("Content-Type", "application/json")
			_, _ = fmt.Fprintf(writer,
				`{"BepInEx/plugins":{%q:{"Hash":%q,"Size":%d}}}`, servedPath, advertised, len(body))

			return
		}

		fetched++

		_, _ = writer.Write([]byte(body))
	}))
	t.Cleanup(server.Close)

	built, err := client.New(client.Options{ServerURL: server.URL})
	if err != nil {
		t.Fatalf("building a client: %v", err)
	}

	return built, &asked, &fetched
}

func TestAFileChangedSinceTheListingIsAskedAboutAgain(t *testing.T) {
	// The case that fails without this: an admin edits a file, the cached listing still advertises
	// the old hash, and all five attempts compare fresh bytes against an expectation already out of
	// date. Retrying the transfer cannot help — only re-asking can.
	applier, root := newInstall(t)

	narconet, listings, _ := serveBodyAndHashes(t, served, sha256Of(served))
	applier.Client = narconet
	applier.RetryDelay = -1

	// The plan carries what the server said a minute ago, which is not what it serves now.
	result, err := applier.Apply(context.Background(), planFor(sha256Of("what it used to be")), true)
	if err != nil {
		t.Fatalf("unexpected error: %v", err)
	}

	if result.Downloaded != 1 {
		t.Errorf("downloaded %d, want the file to land once the hash was re-asked", result.Downloaded)
	}

	if len(result.Problems) != 0 {
		t.Errorf("problems = %v, want none", result.Problems)
	}

	if *listings != 1 {
		t.Errorf("asked the server for hashes %d times, want exactly one", *listings)
	}

	if found := readServed(t, root); found != served {
		t.Errorf("installed %q, want the body the server actually serves", found)
	}
}

// The transfer that discovers the listing has gone stale told us nothing was wrong with the
// transfer. Charging it to the budget would leave a file that changed on the server one attempt
// short of the five every other file gets, and the shortfall only shows on the one that then has a
// bad connection as well.
func TestReAskingTheHashDoesNotSpendOneOfTheAttempts(t *testing.T) {
	applier, _ := newInstall(t)

	// The listing moves once, to a hash this body still does not match. So the re-ask happens and is
	// adopted, every later attempt fails against the new expectation, and the budget runs to the end
	// — which is the only way to count what the budget was.
	narconet, listings, fetches := serveBodyAndHashes(
		t, "matches neither hash", sha256Of("what the server says now"))
	applier.Client = narconet
	applier.RetryDelay = -1

	result, err := applier.Apply(context.Background(), planFor(sha256Of("what the listing said")), true)
	if err != nil {
		t.Fatalf("unexpected error: %v", err)
	}

	if len(result.Problems) == 0 {
		t.Fatal("want the failure reported")
	}

	if *listings != 1 {
		t.Errorf("asked for hashes %d times, want exactly one", *listings)
	}

	// Every attempt against the hash that counts, plus the one that found it had moved.
	if want := downloadAttempts + 1; *fetches != want {
		t.Errorf("fetched %d times, want %d — the re-ask took an attempt with it", *fetches, want)
	}
}

func TestAMangledTransferIsStillARealFailure(t *testing.T) {
	// The server's answer has not moved, so the bytes are wrong rather than the expectation. Adopting
	// whatever arrived would defeat the check entirely.
	applier, root := newInstall(t)

	// Advertised and re-advertised as the same hash, while the body served is something else.
	narconet, listings, _ := serveBodyAndHashes(t, "mangled on the way", sha256Of(served))
	applier.Client = narconet
	applier.RetryDelay = -1

	result, err := applier.Apply(context.Background(), planFor(sha256Of(served)), true)
	if err != nil {
		t.Fatalf("unexpected error: %v", err)
	}

	if result.Downloaded != 0 {
		t.Errorf("downloaded %d, want the corrupt body refused", result.Downloaded)
	}

	if len(result.Problems) == 0 {
		t.Fatal("want the failure reported")
	}

	if landed := listFiles(t, root); len(landed) != 0 {
		t.Errorf("a body that never matched must not be installed, found %v", landed)
	}

	// Asked once, not once per attempt: the answer did not move, so there is nothing to re-ask.
	if *listings != 1 {
		t.Errorf("asked the server for hashes %d times, want exactly one", *listings)
	}
}

func TestAFailedDownloadSaysWhichFileAndWhatItWasDoing(t *testing.T) {
	// "0 downloaded" and a paragraph of prose is not enough to act on: a reader needs the file, and
	// the run needs to stop calling itself finished.
	applier, _ := newInstall(t)
	serveTo(t, applier, mangled)

	result, err := applier.Apply(context.Background(), planFor(sha256Of(served)), true)
	if err != nil {
		t.Fatalf("unexpected error: %v", err)
	}

	if len(result.Failed) != 1 {
		t.Fatalf("failed = %v, want the one file", result.Failed)
	}

	failure := result.Failed[0]
	if failure.Path != servedPath {
		t.Errorf("path = %q, want %q", failure.Path, servedPath)
	}

	if failure.Action != "download" {
		t.Errorf("action = %q, want download", failure.Action)
	}

	if failure.Reason == "" {
		t.Error("want the reason kept")
	}

	// The prose line callers have always printed is still there and still reads properly.
	if len(result.Problems) != 1 || !strings.HasPrefix(result.Problems[0], "downloading "+servedPath) {
		t.Errorf("problems = %v", result.Problems)
	}
}
