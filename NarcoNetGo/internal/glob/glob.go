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

// The three rewrites, in the order the C# applies them.
var (
	dotPattern  = regexp.MustCompile(`\.`)
	restPattern = regexp.MustCompile(`\*\*$`)
	globPattern = regexp.MustCompile(`\*\*/|\*\*|\*`)
)

// translate turns one glob into the body of a regular expression, without anchors.
func translate(pattern string) string {
	// A trailing / means "this directory and everything in it".
	if strings.HasSuffix(pattern, "/") {
		pattern += "**"
	}

	escaped := dotPattern.ReplaceAllString(pattern, `\.`)
	trailing := restPattern.ReplaceAllString(escaped, `(.+)`)

	return globPattern.ReplaceAllStringFunc(trailing, func(token string) string {
		switch token {
		case "*":
			return `([^/]+)` // no slashes: one path segment
		case "**":
			return `(.+/)?([^/]+)` // short for "**/*"
		case "**/":
			return `(.+/)?` // one or more directories
		default:
			return token
		}
	})
}

// Compile anchors a pattern at both ends: the whole path must match.
func Compile(pattern string) (*regexp.Regexp, error) {
	return regexp.Compile(`(?i)^` + translate(pattern) + `$`)
}

// CompileNoEnd anchors a pattern at the start only, so it matches a path and everything below it.
// This is what exclusions use.
func CompileNoEnd(pattern string) (*regexp.Regexp, error) {
	return regexp.Compile(`(?i)^` + translate(pattern))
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
