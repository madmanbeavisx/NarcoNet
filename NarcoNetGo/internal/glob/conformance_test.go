package glob_test

import (
	"encoding/json"
	"os"
	"path/filepath"
	"testing"

	"gitlab.com/flir063-spt/narconet/narconetgo/internal/glob"
)

// corpusPath is the shared corpus at the repo root, which NarcoNet.Tests runs as well. Both suites
// reading the same file is the only thing keeping the two ports of Glob.cs honest.
const corpusPath = "../../../testdata/glob-conformance.json"

type conformanceCase struct {
	Pattern string `json:"pattern"`
	Path    string `json:"path"`
	Mode    string `json:"mode"`
	Matches bool   `json:"matches"`
	Why     string `json:"why"`
}

type corpus struct {
	Cases []conformanceCase `json:"cases"`
}

func loadCorpus(t *testing.T) []conformanceCase {
	t.Helper()

	contents, err := os.ReadFile(filepath.Clean(corpusPath))
	if err != nil {
		t.Fatalf("reading the shared corpus: %v", err)
	}

	var loaded corpus
	if err := json.Unmarshal(contents, &loaded); err != nil {
		t.Fatalf("parsing the shared corpus: %v", err)
	}

	if len(loaded.Cases) == 0 {
		t.Fatal("the shared corpus is empty, so this test would pass without checking anything")
	}

	return loaded.Cases
}

func TestSharedCorpus(t *testing.T) {
	for _, testCase := range loadCorpus(t) {
		name := testCase.Pattern + " vs " + testCase.Path
		t.Run(name, func(t *testing.T) {
			var (
				matcher any
				matched bool
			)

			switch testCase.Mode {
			case "", "prefix":
				compiled, err := glob.CompileNoEnd(testCase.Pattern)
				if err != nil {
					t.Fatalf("compiling %q: %v", testCase.Pattern, err)
				}
				matcher, matched = compiled, compiled.MatchString(normalise(testCase.Path))

			case "exact":
				compiled, err := glob.Compile(testCase.Pattern)
				if err != nil {
					t.Fatalf("compiling %q: %v", testCase.Pattern, err)
				}
				matcher, matched = compiled, compiled.MatchString(normalise(testCase.Path))

			default:
				t.Fatalf("unknown mode %q in the shared corpus", testCase.Mode)
			}

			if matched != testCase.Matches {
				t.Errorf("pattern %q against %q: got %v, want %v\n  why: %s\n  regex: %v",
					testCase.Pattern, testCase.Path, matched, testCase.Matches, testCase.Why, matcher)
			}
		})
	}
}

// normalise mirrors what Matcher does before testing a path, so the corpus can state paths the way
// they appear on Windows.
func normalise(path string) string {
	out := make([]rune, 0, len(path))
	for _, character := range path {
		if character == '\\' {
			character = '/'
		}
		out = append(out, character)
	}

	return string(out)
}

func TestMatcherReportsWhichPatternExcluded(t *testing.T) {
	matcher, err := glob.NewMatcher([]string{"BepInEx/patchers/", "BepInEx/plugins/spt/"})
	if err != nil {
		t.Fatalf("compiling the matcher: %v", err)
	}

	pattern, matched := matcher.Match(`BepInEx\plugins\spt\SPT.Custom.dll`)
	if !matched {
		t.Fatal("expected the path to be excluded")
	}

	if pattern != "BepInEx/plugins/spt/" {
		t.Errorf("got pattern %q, want the one that actually matched", pattern)
	}
}

func TestMatcherRejectsABackslashPattern(t *testing.T) {
	// Patterns use forward slashes and paths are normalised to them before matching, so a backslash
	// can never match. An error rather than a silent skip: quoting it to a literal would turn a typo
	// into an exclusion covering nothing, which reads exactly like one that works — and the file the
	// server meant to withhold gets synced.
	for _, pattern := range []string{`BepInEx\plugins`, `BepInEx\plugins\*.dll`} {
		if _, err := glob.NewMatcher([]string{pattern}); err == nil {
			t.Errorf("pattern %q: expected an error, got none", pattern)
		}
	}
}

// TestPunctuationCompiles covers the half the shared corpus cannot: that these reach a working
// matcher at all. Unescaped, "C++Stuff" is a nested quantifier and "BepInEx/[plugins" an unclosed
// character class — both failed to compile, taking config load down with them.
func TestPunctuationCompiles(t *testing.T) {
	patterns := []string{
		"BepInEx/plugins/C++Stuff",
		"BepInEx/[plugins",
		"BepInEx/plugins/Mod (1)",
		"BepInEx/plugins/Mod [beta]",
		"BepInEx/plugins/mod{2}",
		"BepInEx/plugins/a^b",
		"BepInEx/plugins/$dir",
		"BepInEx/plugins/ab?.dll",
		"BepInEx/plugins/x|y",
	}

	matcher, err := glob.NewMatcher(patterns)
	if err != nil {
		t.Fatalf("compiling the matcher: %v", err)
	}

	for _, pattern := range patterns {
		if !matcher.Matches(pattern) {
			t.Errorf("pattern %q does not match its own literal spelling", pattern)
		}
	}
}

func TestNilMatcherExcludesNothing(t *testing.T) {
	var matcher *glob.Matcher

	if matcher.Matches("BepInEx/plugins/AnyMod.dll") {
		t.Error("a nil matcher must exclude nothing")
	}

	if matcher.Len() != 0 {
		t.Error("a nil matcher holds no patterns")
	}
}
