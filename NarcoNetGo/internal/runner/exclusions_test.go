package runner

import "testing"

// The client refuses its own data folder on its own account, without relying on the server to
// exclude it.
//
// Both ends do it, and the server's half is the one that shows up in the end-to-end run — which
// means it would hide a client that had stopped doing its half. It cannot be left to the server
// anyway: a server older than this change advertises the folder happily, and the client still has
// to keep its own state.
func TestTheClientsOwnDataFolderIsAlwaysExcluded(t *testing.T) {
	exclusions, err := compileExclusions(nil, nil)
	if err != nil {
		t.Fatalf("compiling: %v", err)
	}

	for _, path := range []string{
		"NarcoNet_Data/InstalledFiles.json",
		"NarcoNet_Data/Exclusions.json",
		"NarcoNet_Data/NarcoNetSync.ini",
		"NarcoNet_Data/PendingUpdates.json",
		"NarcoNet_Data/PendingUpdates/BepInEx/plugins/Some.dll",
	} {
		if !exclusions.Remote.Matches(path) {
			t.Errorf("%s should be excluded whatever the server says", path)
		}
	}
}

// On the server's list, not the local one: a local exclusion does not apply to an enforced path, and
// an admin enforcing a path over the data folder must not get a different answer.
func TestTheDataFolderExclusionAppliesToEnforcedPathsToo(t *testing.T) {
	exclusions, err := compileExclusions(nil, nil)
	if err != nil {
		t.Fatalf("compiling: %v", err)
	}

	const enforced = true

	if !exclusions.Remote.Matches("NarcoNet_Data/InstalledFiles.json") {
		t.Fatal("the exclusion has to be on the server's list to survive an enforced path")
	}

	// Sanity: the local list is the one that steps aside for enforced paths, so putting it there
	// would have been the wrong choice.
	if exclusions.Local.Matches("NarcoNet_Data/InstalledFiles.json") && enforced {
		t.Error("the data folder must not depend on the local list, which enforced paths ignore")
	}
}

func TestOrdinaryPathsAreNotCaughtByIt(t *testing.T) {
	exclusions, err := compileExclusions(nil, nil)
	if err != nil {
		t.Fatalf("compiling: %v", err)
	}

	for _, path := range []string{
		"BepInEx/plugins/AnyMod.dll",
		// The prefix is a directory, so a sibling that merely starts with the same letters stays in.
		"NarcoNet_DataBackup/thing.dll",
	} {
		if exclusions.Remote.Matches(path) {
			t.Errorf("%s should not be excluded", path)
		}
	}
}

func TestTheServersOwnExclusionsStillApply(t *testing.T) {
	exclusions, err := compileExclusions([]string{"**/*.log"}, nil)
	if err != nil {
		t.Fatalf("compiling: %v", err)
	}

	if !exclusions.Remote.Matches("BepInEx/LogOutput.log") {
		t.Error("prepending our own exclusion must not displace the server's")
	}
}

// The in-game plugin's settings file goes the same way, and for a sharper reason: BepInEx/config is
// somewhere an admin may legitimately sync, so unlike the data folder this one is genuinely in the
// line of fire. The file holds the player's sync-path choices, which decide what is installed.
func TestThePluginsSettingsFileIsAlwaysExcluded(t *testing.T) {
	exclusions, err := compileExclusions(nil, nil)
	if err != nil {
		t.Fatalf("compiling: %v", err)
	}

	for _, path := range []string{
		"BepInEx/config/com.madmanbeavis.narconet.cfg",
		// Releases up to 1.2.1 used a suffixed GUID; those files are still on disk.
		"BepInEx/config/com.madmanbeavis.narconet.client.cfg",
	} {
		if !exclusions.Remote.Matches(path) {
			t.Errorf("%s should be excluded whatever the server says", path)
		}
	}
}

func TestOtherModSettingsAreNotExcluded(t *testing.T) {
	// The point of allowing BepInEx/config to be synced at all.
	exclusions, err := compileExclusions(nil, nil)
	if err != nil {
		t.Fatalf("compiling: %v", err)
	}

	if exclusions.Remote.Matches("BepInEx/config/SAIN.cfg") {
		t.Error("another mod's settings should sync normally")
	}
}
