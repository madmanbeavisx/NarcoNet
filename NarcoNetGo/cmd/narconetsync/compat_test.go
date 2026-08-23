package main

import (
	"os"
	"regexp"
	"testing"
)

// constantsPath is the C# side of the floor. Both ends have to agree on it or a client is gated by
// one and not the other, which reads as the server randomly withholding mods.
const constantsPath = "../../../NarcoNet.Utilities/NarcoNetConstants.cs"

func TestMinimumMatchesTheServerConstant(t *testing.T) {
	source, err := os.ReadFile(constantsPath)
	if err != nil {
		t.Fatalf("reading %s: %v", constantsPath, err)
	}

	pattern := regexp.MustCompile(`MinimumCompatibleClient\s*=\s*"([^"]+)"`)

	match := pattern.FindSubmatch(source)
	if match == nil {
		t.Fatalf("no MinimumCompatibleClient in %s — was it renamed?", constantsPath)
	}

	if got := string(match[1]); got != minimumCompatibleClient {
		t.Errorf("the server's floor is %q and this client's is %q; they must be the same release",
			got, minimumCompatibleClient)
	}
}

func TestTooOldForServer(t *testing.T) {
	cases := []struct {
		version string
		tooOld  bool
		why     string
	}{
		{"1.1.0", true, "below the floor"},
		{"0.9.9", true, "well below the floor"},
		{"1.1", true, "a two-part version below the floor"},
		{"1.2.0", false, "exactly the floor"},
		{"1.2", false, "the floor written with two parts is the same release, not an older one"},
		{"1.2.0.0", false, "a four-part spelling of the floor is the same release"},
		{"1.2.1", false, "above the floor"},
		{"1.4.4", false, "current"},
		{"2.0.0", false, "a future major"},
		{"", false, "a client that says nothing is not evidence of being old"},
		{"not-a-version", false, "unparseable is not evidence either"},
		{"1.2.0-rc1", false, "a pre-release suffix says nothing about ordering here"},
	}

	for _, testCase := range cases {
		if got := tooOldForServer(testCase.version); got != testCase.tooOld {
			t.Errorf("tooOldForServer(%q) = %v, want %v — %s",
				testCase.version, got, testCase.tooOld, testCase.why)
		}
	}
}
