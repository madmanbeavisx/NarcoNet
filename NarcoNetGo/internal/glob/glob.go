// Package glob translates NarcoNet's exclusion patterns into regular expressions.
//
// Port of NarcoNet.Utilities/Glob.cs. Both must agree, so testdata/glob-conformance.json is run by
// this package and by NarcoNet.Tests.
package glob

import (
	"fmt"
	"regexp"
	"strings"
)

// restPattern is what a trailing "**" becomes: everything below, across directories.
const restPattern = `(.+)`

// tokens, longest first, so "**/" is never read as "**" followed by a literal slash.
var tokens = []string{"**/", "**", "*"}

var globPatterns = map[string]string{
	"*":   `([^/]+)`,       // one path segment
	"**":  `(.+/)?([^/]+)`, // short for "**/*"
	"**/": `(.+/)?`,        // one or more directories
}

// translate turns one glob into the body of a regular expression, without anchors.
//
// Everything that is not a glob token is a literal and is quoted. Only "." used to be, so a pattern
// naming a folder the way it is actually spelled on disk — "Mod (1)", "C++ Stuff", "Mod [beta]" —
// had its punctuation compiled as regex. That either failed to compile or, worse, matched something
// else: an exclusion that quietly matches the wrong path serves the file it was meant to hold back.
func translate(pattern string) string {
	// A trailing / means "this directory and everything in it".
	if strings.HasSuffix(pattern, "/") {
		pattern += "**"
	}

	// Taken off before scanning. A trailing "**" crosses directories, which is not what the
	// scanner's "**" (short for "**/*") means.
	rest := strings.HasSuffix(pattern, "**")
	if rest {
		pattern = pattern[:len(pattern)-2]
	}

	var built, literal strings.Builder

	for index := 0; index < len(pattern); {
		token := matchToken(pattern, index)
		if token == "" {
			literal.WriteByte(pattern[index])
			index++

			continue
		}

		built.WriteString(regexp.QuoteMeta(literal.String()))
		literal.Reset()
		built.WriteString(globPatterns[token])
		index += len(token)
	}

	built.WriteString(regexp.QuoteMeta(literal.String()))

	if rest {
		built.WriteString(restPattern)
	}

	return built.String()
}

// matchToken returns the glob token starting at index, or "" when it is a literal.
func matchToken(pattern string, index int) string {
	for _, token := range tokens {
		if strings.HasPrefix(pattern[index:], token) {
			return token
		}
	}

	return ""
}

// rejectBackslashes refuses a pattern written with backslashes. Patterns use forward slashes and
// paths are normalised to them before matching, so a backslash can never match whatever it meant.
// Rejected rather than quoted to a literal: silently excluding nothing is the failure mode that
// looks exactly like working.
func rejectBackslashes(pattern string) error {
	if !strings.Contains(pattern, `\`) {
		return nil
	}

	return fmt.Errorf(
		"pattern %q contains a backslash; patterns must use forward slashes, "+
			"since paths are normalised to them before matching", pattern)
}

// Compile anchors a pattern at both ends: the whole path must match.
func Compile(pattern string) (*regexp.Regexp, error) {
	if err := rejectBackslashes(pattern); err != nil {
		return nil, err
	}

	return regexp.Compile(`(?i)^` + translate(pattern) + `$`)
}

// CompileNoEnd anchors a pattern at the start, then a separator or the end of the path, so it
// matches the path it names and everything below it. This is what exclusions use.
// "BepInEx/plugins/spt" covers that folder, not a sibling named "SPTHelloWorld"; "spt*" covers the
// sibling.
func CompileNoEnd(pattern string) (*regexp.Regexp, error) {
	if err := rejectBackslashes(pattern); err != nil {
		return nil, err
	}

	return regexp.Compile(`(?i)^` + translate(pattern) + `($|/)`)
}

// Matcher is a set of exclusion patterns, ready to test paths against.
type Matcher struct {
	patterns []*regexp.Regexp
	sources  []string
}

// NewMatcher compiles exclusion patterns. One that will not compile is an error, not a skip.
func NewMatcher(patterns []string) (*Matcher, error) {
	matcher := &Matcher{
		patterns: make([]*regexp.Regexp, 0, len(patterns)),
		sources:  make([]string, 0, len(patterns)),
	}

	for _, pattern := range patterns {
		compiled, err := CompileNoEnd(pattern)
		if err != nil {
			return nil, &InvalidPatternError{Pattern: pattern, Err: err}
		}

		matcher.patterns = append(matcher.patterns, compiled)
		matcher.sources = append(matcher.sources, pattern)
	}

	return matcher, nil
}

// Matches reports whether any pattern excludes this path.
func (m *Matcher) Matches(path string) bool {
	_, matched := m.Match(path)
	return matched
}

// Match returns the pattern that excluded the path, for diagnostics.
func (m *Matcher) Match(path string) (string, bool) {
	if m == nil {
		return "", false
	}

	normalised := strings.ReplaceAll(path, `\`, "/")
	for index, pattern := range m.patterns {
		if pattern.MatchString(normalised) {
			return m.sources[index], true
		}
	}

	return "", false
}

// Len is the number of patterns held.
func (m *Matcher) Len() int {
	if m == nil {
		return 0
	}

	return len(m.patterns)
}

// InvalidPatternError names the pattern that would not compile.
type InvalidPatternError struct {
	Pattern string
	Err     error
}

func (e *InvalidPatternError) Error() string {
	return fmt.Sprintf("exclusion pattern %q is not a valid glob: %v", e.Pattern, e.Err)
}

func (e *InvalidPatternError) Unwrap() error { return e.Err }
