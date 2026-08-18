// Package client talks to the NarcoNet server.
//
// Request building comes from internal/api; reading the response stays here, since downloads are
// streamed with retries.
package client

import (
	"context"
	"crypto/tls"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net/http"
	"strconv"
	"time"

	"gitlab.com/flir063-spt/narconet/narconetgo/internal/api"
)

// Header names the contract gives meaning to.
const (
	profileHeader        = "narconet-profile"
	versionHeader        = "narconet-version"
	profileAppliedHeader = "narconet-profile-applied"
	uncompressedHeader   = "X-Uncompressed-Length"
)

const (
	downloadAttempts = 5
	requestTimeout   = 3 * time.Minute
)

// Options configure a Client.
type Options struct {
	// ServerURL is the backend address, normally read from the launcher config.
	ServerURL string

	// Profile is what this client asks to sync as. Empty means no profile.
	Profile string

	// Version is this client's own version, sent for the server's logs.
	Version string

	// VerifyTLS turns on certificate validation. Off by default: SPT's certificate is self-signed and
	// generated per install.
	VerifyTLS bool

	// Concurrency bounds simultaneous downloads.
	Concurrency int
}

// Client is a NarcoNet server as seen from a game install.
type Client struct {
	api     *api.Client
	options Options

	// applied is the profile the server said it honoured, from the last response.
	applied string
}

// New builds a client for a server.
func New(options Options) (*Client, error) {
	transport := &http.Transport{}
	if base, ok := http.DefaultTransport.(*http.Transport); ok {
		transport = base.Clone()
	}

	if !options.VerifyTLS {
		transport.TLSClientConfig = &tls.Config{InsecureSkipVerify: true} //nolint:gosec // see Options.VerifyTLS
	}

	client := &Client{options: options}

	generated, err := api.NewClient(options.ServerURL,
		api.WithHTTPClient(&http.Client{Transport: transport, Timeout: requestTimeout}),
		api.WithRequestEditorFn(client.addHeaders))
	if err != nil {
		return nil, fmt.Errorf("building a client for %q: %w", options.ServerURL, err)
	}

	client.api = generated

	return client, nil
}

func (c *Client) addHeaders(_ context.Context, request *http.Request) error {
	if c.options.Profile != "" {
		request.Header.Set(profileHeader, c.options.Profile)
	}

	if c.options.Version != "" {
		request.Header.Set(versionHeader, c.options.Version)
	}

	return nil
}

// AppliedProfile is the profile the server said it applied, empty when it served the base
// configuration or is too old to say.
func (c *Client) AppliedProfile() string { return c.applied }

// Version asks for the server mod's version.
func (c *Client) Version(ctx context.Context) (string, error) {
	var version string
	err := c.getJSON(ctx, "version", &version, func() (*http.Response, error) {
		return c.api.GetVersion(ctx, &api.GetVersionParams{})
	})

	return version, err
}

// SyncPaths asks which paths this client should keep in sync.
func (c *Client) SyncPaths(ctx context.Context) ([]api.SyncPath, error) {
	var paths []api.SyncPath
	err := c.getJSON(ctx, "sync paths", &paths, func() (*http.Response, error) {
		return c.api.GetSyncPaths(ctx, &api.GetSyncPathsParams{})
	})

	return paths, err
}

// Exclusions asks for the server's exclusion patterns.
func (c *Client) Exclusions(ctx context.Context) ([]string, error) {
	var exclusions []string
	err := c.getJSON(ctx, "exclusions", &exclusions, func() (*http.Response, error) {
		return c.api.GetExclusions(ctx, &api.GetExclusionsParams{})
	})

	return exclusions, err
}

// Hashes asks for the server's file listing under the given sync paths.
func (c *Client) Hashes(ctx context.Context, paths []string) (map[string]map[string]api.ModFile, error) {
	var hashes map[string]map[string]api.ModFile
	err := c.getJSON(ctx, "hashes", &hashes, func() (*http.Response, error) {
		return c.api.GetHashes(ctx, &api.GetHashesParams{Path: &paths})
	})

	return hashes, err
}

// Download streams one file into dest, retrying a failed transfer.
//
// onBytes, when set, is called with the running total and the expected size, -1 until known.
func (c *Client) Download(ctx context.Context, relativePath string, dest io.Writer, onBytes func(done, total int64)) error {
	var lastErr error

	for attempt := 1; attempt <= downloadAttempts; attempt++ {
		if err := ctx.Err(); err != nil {
			return err
		}

		if attempt > 1 {
			select {
			case <-ctx.Done():
				return ctx.Err()
			case <-time.After(time.Duration(attempt-1) * time.Second):
			}
		}

		err := c.downloadOnce(ctx, relativePath, dest, onBytes)
		if err == nil {
			return nil
		}

		if errors.Is(err, context.Canceled) || errors.Is(err, context.DeadlineExceeded) {
			return err
		}

		lastErr = err
	}

	return fmt.Errorf("downloading %s after %d attempts: %w", relativePath, downloadAttempts, lastErr)
}

func (c *Client) downloadOnce(ctx context.Context, relativePath string, dest io.Writer, onBytes func(done, total int64)) error {
	response, err := c.api.FetchFile(ctx, relativePath, &api.FetchFileParams{})
	if err != nil {
		return err
	}
	defer func() { _ = response.Body.Close() }()

	c.captureAppliedProfile(response)

	if response.StatusCode != http.StatusOK {
		return statusError(relativePath, response)
	}

	total := int64(-1)
	// A gzip response has no Content-Length, so the real size arrives in its own header.
	if raw := response.Header.Get(uncompressedHeader); raw != "" {
		if parsed, parseErr := strconv.ParseInt(raw, 10, 64); parseErr == nil {
			total = parsed
		}
	} else if response.ContentLength >= 0 {
		total = response.ContentLength
	}

	var written int64
	buffer := make([]byte, 64*1024)

	for {
		read, readErr := response.Body.Read(buffer)
		if read > 0 {
			if _, writeErr := dest.Write(buffer[:read]); writeErr != nil {
				return writeErr
			}

			written += int64(read)
			if onBytes != nil {
				onBytes(written, total)
			}
		}

		if errors.Is(readErr, io.EOF) {
			return nil
		}

		if readErr != nil {
			return readErr
		}
	}
}

// getJSON runs a request and decodes its body, capturing the applied-profile header on the way.
func (c *Client) getJSON(ctx context.Context, what string, into any, send func() (*http.Response, error)) error {
	if err := ctx.Err(); err != nil {
		return err
	}

	response, err := send()
	if err != nil {
		return fmt.Errorf("asking the server for %s: %w", what, err)
	}
	defer func() { _ = response.Body.Close() }()

	c.captureAppliedProfile(response)

	if response.StatusCode != http.StatusOK {
		return fmt.Errorf("asking the server for %s: %w", what, statusError(what, response))
	}

	if err := json.NewDecoder(response.Body).Decode(into); err != nil {
		return fmt.Errorf("reading the server's %s: %w", what, err)
	}

	return nil
}

func (c *Client) captureAppliedProfile(response *http.Response) {
	c.applied = response.Header.Get(profileAppliedHeader)
}

func statusError(what string, response *http.Response) error {
	body, _ := io.ReadAll(io.LimitReader(response.Body, 2048))

	message := string(body)
	if message == "" {
		message = response.Status
	}

	return fmt.Errorf("%s: server answered %d: %s", what, response.StatusCode, message)
}
