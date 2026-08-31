package glob_test

import (
	"strings"
	"testing"

	"gitlab.com/flir063-spt/narconet/narconetgo/internal/glob"
)

// Patterns out of a config, matched against paths off the wire.
//
// What these decide is what a client does not download and does not delete, so a pattern that
// compiles into the wrong regex quietly changes which files survive a sync. A pattern that panics
// is worse: it takes the run down at whatever point it was reached.
//
//	mise run go:fuzz

func seedPatterns(f *testing.F) {
	f.Helper()

	// The shipped exclusions, the shapes an admin writes, and the ones that have to be refused.
	for _, pattern := range []string{
		"BepInEx/plugins/spt/",
		"**/*.log",
		"SPT_Runtime/user/mods/**/node_modules",
		"BepInEx/plugins/Fika/Fika.Headless*",
		"SPT_Runtime/user/mods/*/config.json",
		"**/*.narconet_old",
		`BepInEx\plugins`,
		"[",
		"**",
		"*",
		"",
	} {
		f.Add(pattern, "BepInEx/plugins/SomeMod/Some.dll")
	}
}

func FuzzCompile(f *testing.F) {
	seedPatterns(f)

	f.Fuzz(func(t *testing.T, pattern, path string) {
		compiled, err := glob.Compile(pattern)
		if err != nil {
			if compiled != nil {
				t.Error("a pattern that would not compile came back with a regex anyway")
			}

			return
		}

		// Matching is where a bad translation shows up, and it must survive any path — including the
		// ones a filesystem would never produce, since these come off the wire.
		compiled.MatchString(path)

		// A backslash is refused rather than translated, because a pattern written with them would
		// silently match nothing against paths that are normalised to forward slashes.
		if strings.Contains(pattern, `\`) {
			t.Errorf("pattern %q holds a backslash and compiled anyway", pattern)
		}
	})
}

func FuzzMatcher(f *testing.F) {
	seedPatterns(f)

	f.Fuzz(func(t *testing.T, pattern, path string) {
		matcher, err := glob.NewMatcher([]string{pattern})
		if err != nil {
			return
		}

		// Two calls on one matcher, because a matcher is built once at startup and used for every
		// file in the walk: an answer that depends on what was asked before it would exclude a
		// different set each run.
		first, matched := matcher.Match(path)

		again, matchedAgain := matcher.Match(path)
		if first != again || matched != matchedAgain {
			t.Errorf("pattern %q gave two answers for %q", pattern, path)
		}

		// Matches is the same question without the pattern that answered it, so the two cannot
		// disagree about whether a path is excluded.
		if matcher.Matches(path) != matched {
			t.Errorf("Matches and Match disagree on %q against %q", path, pattern)
		}
	})
}
