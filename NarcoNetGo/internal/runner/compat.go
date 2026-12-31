package runner

import (
	"os"
	"strconv"
	"strings"
)

// minimumCompatibleClient is the oldest version a server hands its full configuration to.
//
// Mirrors NarcoNetConstants.MinimumCompatibleClient. A copy rather than a shared value because the
// two sides do not share a build; TestMinimumMatchesTheServerConstant reads the C# and fails if they
// drift, which is what actually keeps them together.
const minimumCompatibleClient = "2.1.0"

// tooOldForServer reports whether this client is below the floor, and so will be served NarcoNet's
// own plugin folder and nothing else.
//
// Unparseable or empty counts as compatible, matching the server: it will not gate a client it
// cannot place, and neither should the message we print about it.
func tooOldForServer(reported string) bool {
	client, ok := parseVersion(reported)
	if !ok {
		return false
	}

	floor, ok := parseVersion(minimumCompatibleClient)
	if !ok {
		return false
	}

	return compareVersion(client, floor) < 0
}

// parseVersion reads major.minor.build, ignoring any pre-release suffix and any fourth part. A
// two-part version has a build of zero, so "1.2" and "1.2.0" are the same release.
func parseVersion(value string) ([3]int, bool) {
	var parsed [3]int

	trimmed := strings.TrimSpace(value)
	if trimmed == "" {
		return parsed, false
	}

	// "1.5.0-dev" and the like: the suffix says nothing about ordering here.
	if dash := strings.IndexByte(trimmed, '-'); dash >= 0 {
		trimmed = trimmed[:dash]
	}

	parts := strings.Split(trimmed, ".")
	if len(parts) == 0 || len(parts) > 4 {
		return parsed, false
	}

	for index := 0; index < len(parts) && index < 3; index++ {
		number, err := strconv.Atoi(parts[index])
		if err != nil || number < 0 {
			return [3]int{}, false
		}

		parsed[index] = number
	}

	return parsed, true
}

func compareVersion(left, right [3]int) int {
	for index := range left {
		if left[index] != right[index] {
			if left[index] < right[index] {
				return -1
			}

			return 1
		}
	}

	return 0
}

// selfExecutable is this binary's path, for telling the user which file to replace. Falls back to
// the name it is normally shipped as, since a message is not worth failing a sync over.
func selfExecutable() string {
	if path, err := os.Executable(); err == nil {
		return path
	}

	return "NarcoNetSync"
}
