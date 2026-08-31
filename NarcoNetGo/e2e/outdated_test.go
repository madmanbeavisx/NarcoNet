//go:build e2e

package e2e

import (
	"strings"
	"sync"
	"testing"
)

// A client older than the version the server hands its full configuration to.
//
// The server answers such a client with NarcoNet's own folder and nothing else. That listing is
// deliberately partial, so every other mod on the install is absent from it — and absent is exactly
// what a removal looks like. A client that compared against it and obeyed the difference would
// delete the player's entire mod folder on an ordinary run.
//
// Everything else here runs a client stamped with this tree's version, which is the case that
// works. This is the other side, and it is the one where a mistake costs somebody their install.

// outdatedVersion is below minimumCompatibleClient, which the server reads to decide what to serve.
const outdatedVersion = "1.4.0"

var (
	outdatedOnce     sync.Once
	outdatedBinary   string
	errOutdatedBuild error
)

// outdated is an install running a client the server considers too old, built once and shared.
func outdated(t *testing.T) *install {
	t.Helper()

	outdatedOnce.Do(func() {
		outdatedBinary, errOutdatedBuild = buildClientAs(outdatedVersion)
	})

	if errOutdatedBuild != nil {
		t.Fatalf("building a %s client: %v", outdatedVersion, errOutdatedBuild)
	}

	game := newInstall(t)
	game.client = outdatedBinary

	return game
}

func TestAnOutdatedClientIsToldWhyNothingSynced(t *testing.T) {
	// Otherwise it reads as the server having lost its whole mod list.
	output := outdated(t).run()

	if !strings.Contains(output, outdatedVersion) || !strings.Contains(output, "older than") {
		t.Errorf("a client being served almost nothing should say why, got:\n%s", output)
	}
}

func TestAnOutdatedClientIsServedTheModAndNothingElse(t *testing.T) {
	game := outdated(t)
	game.run()

	game.assertFiles("BepInEx/plugins/MadManBeavis-NarcoNet/NarcoNetSync")
}

func TestAnOutdatedClientDeletesNothingItWasNotOffered(t *testing.T) {
	// The dangerous case. The mod is on disk, the narrowed listing does not mention it, and
	// deletions are on. Nothing in a partial listing licenses a removal.
	game := outdated(t)

	game.write("BepInEx/plugins/AlphaMod/Alpha.dll", "the player's copy")
	game.write("BepInEx/plugins/Stray.dll", "not something the server serves")

	game.run()

	for _, kept := range []string{"BepInEx/plugins/AlphaMod/Alpha.dll", "BepInEx/plugins/Stray.dll"} {
		if !game.exists(kept) {
			t.Errorf("%s was deleted against a listing the server deliberately narrowed", kept)
		}
	}
}

func TestAnOutdatedClientDeletesNothingUnderAnEnforcedPathEither(t *testing.T) {
	// Enforced usually means the client cannot opt out and its exclusions do not apply. It does not
	// mean the listing became authoritative: it is incomplete for this client whatever the path says.
	game := outdated(t)

	game.write("BepInEx/patchers/Patcher.dll", "patcher the server does have")
	game.write("BepInEx/patchers/Extra.dll", "patcher the server does not have")

	game.run()

	if !game.exists("BepInEx/patchers/Extra.dll") {
		t.Error("an enforced path does not make a narrowed listing authoritative")
	}
}

func TestAnOutdatedClientWritesNoInstalledRecord(t *testing.T) {
	// The record is what licenses a later removal. One written from a listing this narrow would
	// claim NarcoNet installed only its own folder, and the next client — updated, and trusting it —
	// would refuse to clean up after everything else.
	game := outdated(t)
	game.run()

	if game.exists(installedRecord) {
		t.Error("a run served a partial listing must not rewrite what it claims to have installed")
	}
}

func TestAnUpToDateClientIsNotHeldBack(t *testing.T) {
	// The contrast, so the four above cannot pass because the server is simply serving nobody.
	game := newInstall(t)
	output := game.run()

	// With the output, because the way this fails is an empty listing rather than an error: the
	// server answering "nothing here" for every path looks the same as a client asking for nothing.
	if !game.exists("BepInEx/plugins/AlphaMod/Alpha.dll") {
		t.Fatalf("a current client should receive the whole mod list, got:\n%s", output)
	}

	if !game.exists(installedRecord) {
		t.Error("a current client should record what it installed")
	}
}
