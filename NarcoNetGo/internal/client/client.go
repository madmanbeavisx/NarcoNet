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
	playerHeader         = "narconet-player"
	serverIDHeader       = "narconet-server-id"
	settingsHeader       = "narconet-settings"
	uncompressedHeader   = "X-Uncompressed-Length"

	// How SPT's own client says who is playing.
	sessionCookie = "PHPSESSID"
)

const requestTimeout = 3 * time.Minute

// Options configure a Client.
type Options struct {
	// ServerURL is the backend address, normally read from the launcher config.
	ServerURL string

	// Profile is what this client asks to sync as. Empty means no profile.
	Profile string

	// PlayerID is the SPT profile ID of whoever plays here, which decides what group they are in.
	// Empty when it is not known.
	PlayerID string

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

	// playerKnown and serverID are from the last response as well.
	playerKnown bool
	serverID    string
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

	if c.options.PlayerID != "" {
		request.AddCookie(&http.Cookie{Name: sessionCookie, Value: c.options.PlayerID})
	}

	if c.options.Version != "" {
		request.Header.Set(versionHeader, c.options.Version)
	}

	return nil
}

// AppliedProfile is the profile the server said it applied, empty when it served the base
// configuration or is too old to say.
func (c *Client) AppliedProfile() string { return c.applied }

// PlayerKnown reports whether the server could tell which player is asking.
func (c *Client) PlayerKnown() bool { return c.playerKnown }

// ServerID tells this server from another. Empty for one that is older than groups.
func (c *Client) ServerID() string { return c.serverID }

// UploadRoots are the folders this server lets an upload write to.
//
// Published so a client can refuse an archive laid out for somewhere else before sending it. Empty
// when the server is too old to say, which is not grounds to refuse anything.
func (c *Client) UploadRoots(ctx context.Context) ([]string, error) {
	var roots []string
	err := c.getJSON(ctx, "upload roots", &roots, func() (*http.Response, error) {
		return c.api.GetUploadRoots(ctx, &api.GetUploadRootsParams{})
	})

	return roots, err
}

// PathCasing reports whether this server's filesystem tells "BepInEx" from "bepinex".
//
// "sensitive", "insensitive", or empty from a server too old to say — which a caller should treat as
// "do not judge casing" rather than as either answer.
func (c *Client) PathCasing(ctx context.Context) (string, error) {
	var casing string
	err := c.getJSON(ctx, "path casing", &casing, func() (*http.Response, error) {
		return c.api.GetPathCasing(ctx, &api.GetPathCasingParams{})
	})

	return casing, err
}

// SptVersion reports the SPT this server runs, which is what a mod's declared compatibility is
// judged against.
//
// Empty when the server will not say, which a caller should read as "cannot judge" rather than as a
// mismatch.
func (c *Client) SptVersion(ctx context.Context) (string, error) {
	var version string
	err := c.getJSON(ctx, "spt version", &version, func() (*http.Response, error) {
		return c.api.GetSptVersion(ctx, &api.GetSptVersionParams{})
	})

	return version, err
}

// Version asks for the server mod's version.
func (c *Client) Version(ctx context.Context) (string, error) {
	var version string
	err := c.getJSON(ctx, "version", &version, func() (*http.Response, error) {
		return c.api.GetVersion(ctx, &api.GetVersionParams{})
	})

	return version, err
}

// Mods asks what the server has installed, grouped into mods.
//
// Returned as raw JSON: the shape belongs to the contract and the window decodes it itself, so a
// struct here would be a third copy to keep in step with the spec and the frontend.
func (c *Client) Mods(ctx context.Context) (json.RawMessage, error) {
	var mods json.RawMessage
	err := c.getJSON(ctx, "mods", &mods, func() (*http.Response, error) {
		return c.api.GetMods(ctx, &api.GetModsParams{})
	})

	return mods, err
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

// Settings asks what the server decides about this player's mod settings.
//
// Not known when the server cannot tell who is asking, has rules it cannot read, or is older than
// this. What the client already has then still counts. The rules are raw, since they are only kept.
func (c *Client) Settings(ctx context.Context) (rules json.RawMessage, known bool, err error) {
	response, err := c.api.GetSettings(ctx, &api.GetSettingsParams{})
	if err != nil {
		return nil, false, fmt.Errorf("asking the server for settings: %w", err)
	}
	defer func() { _ = response.Body.Close() }()

	// The answer's other headers are not kept: one from an older server says nothing about the player.
	if response.StatusCode == http.StatusNotFound {
		return nil, false, nil
	}

	if response.StatusCode != http.StatusOK {
		return nil, false, statusError("settings", response)
	}

	if response.Header.Get(settingsHeader) != "known" {
		return nil, false, nil
	}

	if err := json.NewDecoder(response.Body).Decode(&rules); err != nil {
		return nil, false, fmt.Errorf("reading the server's settings: %w", err)
	}

	return rules, true, nil
}

// DownloadOnce streams one file into dest. One attempt, no retry.
//
// The caller owns the retry, because a retry has to start from an empty destination and only the
// caller knows how to produce one. Retrying in here wrote each attempt into the same writer, so a
// transfer that failed halfway and then succeeded left the two bodies stuck together.
//
// onBytes, when set, is called with the running total and the expected size, -1 until known.
func (c *Client) DownloadOnce(ctx context.Context, relativePath string, dest io.Writer, onBytes func(done, total int64)) error {
	response, err := c.api.FetchFile(ctx, relativePath, &api.FetchFileParams{})
	if err != nil {
		return err
	}
	defer func() { _ = response.Body.Close() }()

	c.captureAnswer(response)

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

// getJSON runs a request and decodes its body, capturing what the headers say on the way.
func (c *Client) getJSON(ctx context.Context, what string, into any, send func() (*http.Response, error)) error {
	if err := ctx.Err(); err != nil {
		return err
	}

	response, err := send()
	if err != nil {
		return fmt.Errorf("asking the server for %s: %w", what, err)
	}
	defer func() { _ = response.Body.Close() }()

	c.captureAnswer(response)

	// Any success, not only 200: staging an upload answers 202, because the archive has been taken
	// and checked but nothing installed. Treating that as a failure is how a working upload came
	// back reported as refused, with the plan it had just produced as the error text.
	if response.StatusCode < 200 || response.StatusCode >= 300 {
		// Not wrapped: statusError already names what was asked for, and wrapping said it twice.
		return statusError(what, response)
	}

	if err := json.NewDecoder(response.Body).Decode(into); err != nil {
		return fmt.Errorf("reading the server's %s: %w", what, err)
	}

	return nil
}

func (c *Client) captureAnswer(response *http.Response) {
	c.applied = response.Header.Get(profileAppliedHeader)
	c.playerKnown = response.Header.Get(playerHeader) == "known"
	c.serverID = response.Header.Get(serverIDHeader)
}

// StatusError is a server answering with something other than success.
//
// A type rather than a formatted string so a caller can tell one refusal from another — an upload
// key being wrong reads differently from a server that does not do uploads at all.
type StatusError struct {
	What string
	Code int
	Body string
}

func (e *StatusError) Error() string {
	return fmt.Sprintf("%s: server answered %d: %s", e.What, e.Code, e.Body)
}

func statusError(what string, response *http.Response) error {
	body, _ := io.ReadAll(io.LimitReader(response.Body, 2048))

	message := string(body)
	if message == "" {
		message = response.Status
	}

	return &StatusError{What: what, Code: response.StatusCode, Body: message}
}
