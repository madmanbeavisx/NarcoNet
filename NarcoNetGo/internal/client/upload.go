package client

import (
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net/http"
	"os"
	"path/filepath"

	"gitlab.com/flir063-spt/narconet/narconetgo/internal/api"
)

// ErrKeyRefused is what a server says when upload is on and the key is not its own.
var ErrKeyRefused = errors.New("the server did not accept that key")

// ErrUploadsOff is what a server says when it does not accept uploads at all.
//
// Told apart from a refused key on purpose: an admin who cannot upload because the server was never
// configured for it should stop looking for a key that would not have helped.
var ErrUploadsOff = errors.New("this server does not accept uploads")

// uploadKeyHeader carries the key. Only the upload endpoints look at it.
const uploadKeyHeader = "narconet-upload-key"

// Capabilities checks a key and reads the limits, before an archive that may be gigabytes is sent.
func (c *Client) Capabilities(ctx context.Context, key string) (json.RawMessage, error) {
	var capabilities json.RawMessage

	err := c.getJSON(ctx, "upload capabilities", &capabilities, func() (*http.Response, error) {
		return c.api.GetUploadCapabilities(ctx, &api.GetUploadCapabilitiesParams{}, withKey(key))
	})

	return capabilities, translate(err)
}

// Upload streams an archive to the server, which stages and checks it without installing anything.
//
// Sent with Expect: 100-continue, so a refusal — the wrong key, too large, no room — arrives before
// the body rather than after it. Without the header a client discovers it after pushing the lot, or
// not at all: an early response to a request still uploading is a connection reset for some clients.
func (c *Client) Upload(ctx context.Context, archivePath string, key string) (json.RawMessage, error) {
	return c.UploadWithProgress(ctx, archivePath, key, nil)
}

// UploadWithProgress is Upload, reporting how much of the body has gone.
//
// Counted as the request reads it rather than estimated from the file: a retry rewinds and a
// connection stalls, and either would make a count kept here diverge from what actually left. The
// callback runs on whichever goroutine is writing the body.
func (c *Client) UploadWithProgress(
	ctx context.Context, archivePath string, key string, onProgress func(sent, total int64),
) (json.RawMessage, error) {
	file, err := os.Open(archivePath) //nolint:gosec // the path is the one the admin picked
	if err != nil {
		return nil, fmt.Errorf("opening %q: %w", archivePath, err)
	}
	defer func() { _ = file.Close() }()

	size, err := file.Stat()
	if err != nil {
		return nil, fmt.Errorf("sizing %q: %w", archivePath, err)
	}

	name := filepath.Base(archivePath)
	var plan json.RawMessage

	var body io.Reader = file
	if onProgress != nil {
		body = &counting{reader: file, total: size.Size(), report: onProgress}
	}

	err = c.getJSON(ctx, "the upload", &plan, func() (*http.Response, error) {
		return c.api.UploadArchiveWithBody(
			ctx,
			&api.UploadArchiveParams{Name: name},
			"application/octet-stream",
			body,
			withKey(key),
			expectContinue(size.Size()),
		)
	})

	return plan, translate(err)
}

// Apply installs a staged archive. The step the admin agrees to after reading the plan.
func (c *Client) Apply(ctx context.Context, id string, key string) (json.RawMessage, error) {
	var report json.RawMessage

	err := c.getJSON(ctx, "the install", &report, func() (*http.Response, error) {
		return c.api.ApplyUpload(ctx, &api.ApplyUploadParams{Id: id}, withKey(key))
	})

	return report, translate(err)
}

// Discard throws a staged archive away, for an admin who reads the plan and says no.
func (c *Client) Discard(ctx context.Context, id string, key string) error {
	response, err := c.api.DiscardUpload(ctx, &api.DiscardUploadParams{Id: id}, withKey(key))
	if err != nil {
		return fmt.Errorf("discarding the upload: %w", err)
	}
	defer func() { _ = response.Body.Close() }()

	_, _ = io.Copy(io.Discard, response.Body)

	if response.StatusCode != http.StatusNoContent {
		return translate(statusError("the discard", response))
	}

	return nil
}

func withKey(key string) api.RequestEditorFn {
	return func(_ context.Context, request *http.Request) error {
		request.Header.Set(uploadKeyHeader, key)

		return nil
	}
}

// expectContinue also sets the length, because a body the transport cannot size is sent chunked and
// the server then has nothing to check before reading it.
func expectContinue(size int64) api.RequestEditorFn {
	return func(_ context.Context, request *http.Request) error {
		request.Header.Set("Expect", "100-continue")
		request.ContentLength = size

		return nil
	}
}

// translate turns the two refusals worth telling apart into errors a caller can branch on, and
// leaves everything else as it came.
func translate(err error) error {
	if err == nil {
		return nil
	}

	var status *StatusError
	if !errors.As(err, &status) {
		return err
	}

	switch status.Code {
	case http.StatusUnauthorized:
		return fmt.Errorf("%w: %s", ErrKeyRefused, status.Body)
	case http.StatusForbidden:
		return fmt.Errorf("%w: %s", ErrUploadsOff, status.Body)
	default:
		return err
	}
}

// counting reports how much of a body has been read out of it.
//
// A retry rewinds the file and starts the body again, so the count restarts with it rather than
// carrying on past the total and reading as more sent than there is.
type counting struct {
	reader io.ReadSeeker
	total  int64
	sent   int64
	report func(sent, total int64)
}

func (c *counting) Read(into []byte) (int, error) {
	read, err := c.reader.Read(into)
	if read > 0 {
		c.sent += int64(read)
		c.report(c.sent, c.total)
	}

	return read, err
}

// Seek keeps the file rewindable — the request needs that to retry — and resets the count with it.
func (c *counting) Seek(offset int64, whence int) (int64, error) {
	at, err := c.reader.Seek(offset, whence)
	if err == nil {
		c.sent = at
		c.report(c.sent, c.total)
	}

	return at, err
}
