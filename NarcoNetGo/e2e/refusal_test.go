//go:build e2e

package e2e

import (
	"archive/zip"
	"context"
	"crypto/tls"
	"encoding/json"
	"io"
	"net/http"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"

	"gitlab.com/flir063-spt/narconet/narconetgo/internal/compat"
)

// What an upload is turned away for, and how much of it was pushed first.
//
// The order of the server's checks is the claim: the key, the name, the cap and free disk are all
// settled before the body is touched, so a client sending Expect: 100-continue learns it is refused
// in milliseconds rather than after a few hundred megabytes. Nothing below this level can show that
// — it needs a real Kestrel deciding when to send its 100, and a real transport deciding whether to
// go on.

// counted hands out a body and remembers how much of it was taken. Zeros, because what is in a body
// nobody should read does not matter.
type counted struct {
	remaining int
	sent      int
}

func (c *counted) Read(into []byte) (int, error) {
	if c.remaining <= 0 {
		return 0, io.EOF
	}

	size := min(len(into), c.remaining)
	clear(into[:size])

	c.remaining -= size
	c.sent += size

	return size, nil
}

// offer starts an upload by hand, so the declared length and the key can be chosen separately from
// what is actually sent.
func offer(t *testing.T, key string, declared int64, body *counted) (int, error) {
	t.Helper()

	request, err := http.NewRequestWithContext(
		context.Background(), http.MethodPost, serverURL+"/narconet/upload?name=refused.zip", body)
	if err != nil {
		t.Fatal(err)
	}

	request.Header.Set("Content-Type", "application/octet-stream")
	request.Header.Set("narconet-upload-key", key)
	request.Header.Set("Expect", "100-continue")
	request.ContentLength = declared

	sending := &http.Client{
		Transport: &http.Transport{
			TLSClientConfig: &tls.Config{InsecureSkipVerify: true}, //nolint:gosec // self-signed by design

			// Without this the transport does not wait for the 100 at all: it writes the body
			// immediately and the header becomes decoration.
			ExpectContinueTimeout: 10 * time.Second,
		},
		Timeout: time.Minute,
	}

	response, err := sending.Do(request)
	if err != nil {
		return 0, err
	}

	defer func() { _ = response.Body.Close() }()

	_, _ = io.Copy(io.Discard, response.Body)

	return response.StatusCode, nil
}

// declared is what these offers claim they will send. Large, so the share actually handed over
// before the refusal is unmistakable either way.
const declared = 256 << 20

// barely is how much of a refused body may have gone. Not zero, and not the transport's fault
// either: `sent` counts what the transport took from the reader, and it buffers ahead of the socket.
// A megabyte or so goes before the status lands. What this rules out is the body being read.
const barely = declared / 16

func TestAnUploadWithTheWrongKeyIsRefusedBeforeItsBody(t *testing.T) {
	body := &counted{remaining: declared}

	status, err := offer(t, "not-the-key", declared, body)
	if err != nil {
		t.Fatalf("offering the upload: %v", err)
	}

	if status == http.StatusAccepted {
		t.Fatal("an archive was staged without the key")
	}

	if body.sent > barely {
		t.Errorf("%d of %d bytes went before the refusal arrived, so the key is checked too late",
			body.sent, declared)
	}
}

func TestAnUploadThatWillNotFitIsRefusedBeforeItsBody(t *testing.T) {
	// Declared far beyond any disk. The check is on what the request says it will send, which is the
	// only figure available before the body — and the reason this can be answered at all.
	const moreThanAnyDisk = 1 << 44

	body := &counted{remaining: 8 << 20}

	status, err := offer(t, uploadKey(t), moreThanAnyDisk, body)
	if err != nil {
		// A length the body never satisfies is an error at the transport once it gives up waiting.
		// That only happens if the server started reading, which is the thing being ruled out.
		if body.sent > barely {
			t.Fatalf("%d bytes went before the refusal: %v", body.sent, err)
		}

		return
	}

	if status != http.StatusRequestEntityTooLarge {
		t.Fatalf("answered %d, want a refusal for not fitting", status)
	}

	if body.sent > barely {
		t.Errorf("%d bytes went before the refusal arrived, so free disk is checked too late",
			body.sent)
	}
}

func TestAnArchiveClimbingOutOfItsRootIsRefusedAtBothEnds(t *testing.T) {
	// The roots exist so an archive cannot reach the game executable, the launcher, or NarcoNet
	// itself. An entry naming a root and then climbing back out of it is the way that is tried.
	for _, entry := range []string{
		"../EscapeFromTarkov.exe",
		"BepInEx/plugins/../../EscapeFromTarkov.exe",
		"BepInEx/plugins/../../SPT_Runtime/user/Launcher/LauncherSettings.json",
	} {
		t.Run(entry, func(t *testing.T) {
			archive := modArchive(t, map[string]string{entry: pluginFixture})

			roots, err := api(t).UploadRoots(context.Background())
			if err != nil {
				t.Fatalf("asking where an archive may write: %v", err)
			}

			refused, complete, err := compat.CheckPaths(archive, roots, false)
			if err != nil || !complete {
				t.Fatalf("checking the layout: %v (complete %v)", err, complete)
			}

			if len(refused) == 0 {
				t.Error("the client would have sent an archive climbing out of its root")
			}

			if _, err := api(t).Upload(context.Background(), archive, uploadKey(t)); err == nil {
				t.Error("the server took an archive climbing out of its root")
			}
		})
	}

	// Whatever either end thought, nothing may have landed outside the roots.
	for _, path := range []string{
		filepath.Join("server", "EscapeFromTarkov.exe"),
		filepath.Join("server", "SPT_Runtime", "user", "Launcher", "LauncherSettings.json"),
	} {
		if _, err := os.Stat(path); err == nil {
			t.Errorf("%s was written by an upload", path)
		}
	}
}

func TestAnUploadedModIsRecordedRatherThanWorkedOut(t *testing.T) {
	// NarcoNet knows exactly what it installed itself, and says so. Everything else in the list is
	// read off assemblies and folder names and is marked as inference — a list that mixed the two
	// without saying which invites trusting the wrong half.
	key := uploadKey(t)
	held := api(t)

	// Not the plugin fixture. Every copy of it declares the same [BepInPlugin], and BepInEx loads
	// attributes rather than folders — so an upload of it joins the copy the harness already serves
	// and the pair reads as partly inferred, which is the grouping working and not this claim.
	const landing = "BepInEx/plugins/E2ERecorded/settings.json"

	raw, err := held.Upload(context.Background(), dataArchive(t, landing, "{}"), key)
	if err != nil {
		t.Fatalf("uploading: %v", err)
	}

	var plan struct {
		Id string `json:"Id"`
	}

	if err := json.Unmarshal(raw, &plan); err != nil {
		t.Fatal(err)
	}

	if _, err := held.Apply(context.Background(), plan.Id, key); err != nil {
		t.Fatalf("installing: %v", err)
	}

	t.Cleanup(func() {
		_ = os.RemoveAll(filepath.Join("server", "BepInEx", "plugins", "E2ERecorded"))
	})

	owner := modHolding(t, landing)
	if owner == nil {
		t.Fatalf("nothing in the mod list holds %s", landing)
	}

	if owner.Attribution != "recorded" {
		t.Errorf("an upload NarcoNet performed is %q, not recorded — it was grouped into %q holding %d file(s)",
			owner.Attribution, owner.Name, len(owner.Files))
	}

	// The contrast, so 'recorded' cannot be what everything says.
	inferred := modHolding(t, "BepInEx/plugins/AlphaMod/Alpha.dll")
	if inferred == nil || inferred.Attribution != "inferred" {
		t.Errorf("a mod nobody uploaded should be worked out, got %+v", inferred)
	}
}

// dataArchive writes a zip holding one entry with the given contents.
func dataArchive(t *testing.T, name, contents string) string {
	t.Helper()

	path := filepath.Join(t.TempDir(), "data.zip")

	file, err := os.Create(path) //nolint:gosec // under t.TempDir()
	if err != nil {
		t.Fatal(err)
	}

	writer := zip.NewWriter(file)

	entry, err := writer.Create(name)
	if err != nil {
		t.Fatal(err)
	}

	if _, err := entry.Write([]byte(contents)); err != nil {
		t.Fatal(err)
	}

	if err := writer.Close(); err != nil {
		t.Fatal(err)
	}

	if err := file.Close(); err != nil {
		t.Fatal(err)
	}

	return path
}

// installedMod is as much of the mod list as these tests read.
type installedMod struct {
	Name        string `json:"Name"`
	Attribution string `json:"Attribution"`
	Files       []struct {
		Path string `json:"Path"`
	} `json:"Files"`
}

// modHolding is the mod the server says a given file belongs to.
func modHolding(t *testing.T, file string) *installedMod {
	t.Helper()

	raw, err := api(t).Mods(context.Background())
	if err != nil {
		t.Fatalf("asking what is installed: %v", err)
	}

	var payload struct {
		Mods []installedMod `json:"Mods"`
	}

	if err := json.Unmarshal(raw, &payload); err != nil {
		t.Fatalf("reading the mod list: %v", err)
	}

	for _, mod := range payload.Mods {
		for _, held := range mod.Files {
			if strings.EqualFold(held.Path, file) {
				return &mod
			}
		}
	}

	return nil
}
