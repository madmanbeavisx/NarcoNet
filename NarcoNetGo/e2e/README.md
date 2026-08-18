# End-to-end tests

A real SPT server running the real NarcoNet server mod, driven by the real `narconetsync` binary.
Unit tests assert the sync rules as this client understands them; these prove the client and the
server agree on them.

```bash
mise run go:e2e        # from the repo root: builds the server mod, then runs these
mise run e2e           # from NarcoNetGo/, if the server mod is already built
```

They are skipped unless `NARCONET_E2E` is set, so `mise run go:test` stays fast and needs no Docker.

## How it works

`harness_test.go` builds `server/` from the mod build plus `fixtures/config.yaml`, laid out the way
a server admin gets it from the release zip. Docker Compose then mounts it into
`ghcr.io/sp-tushonka/server-csharp` on port 6971, under its own project name so it cannot collide
with a development stack.

Readiness is `GET /narconet/version`, not `/health`: the server answers HTTP a couple of seconds
before the mod has loaded, and a test that started then would fail for the wrong reason.

Each test gets a throwaway game install in a temp directory — `BepInEx/`, a launcher config pointing
at the test server, and whatever else the case needs — and runs the client against it.

`NARCONET_E2E_KEEP=1` leaves the server up afterwards for poking at:

```bash
curl -sk https://127.0.0.1:6971/narconet/syncpaths | jq
```

## What the fixtures cover

`fixtures/config.yaml` defines an ordinary sync path, an enforced one, a path the server has nothing
under (for the full-wipe guard), server exclusions, and a `headless` profile that adds one. The
served tree in `harness_test.go` includes nested directories, an empty directory, a file the server
excludes, and one a client may exclude locally.
