package compat

import (
	"fmt"
	"path"
	"strings"
)

// PathProblem is one entry an archive holds that the server would refuse it for.
type PathProblem struct {
	Path   string `json:"path"`
	Reason string `json:"reason"`
}

// CheckPaths reports what a server would refuse this archive for, from its entry listing alone.
//
// No file is read and no SPT version is needed: these are the rules about where an upload may put
// things, and they are the same whichever server it goes to. The one worth catching is an archive
// laid out for an older SPT — "SPT/user/mods/..." rather than "SPT_Runtime/user/mods/..." — which is
// refused wholesale and is worth learning before a few hundred megabytes cross the network.
//
// `roots` is what the server published. An empty list means it did not say, and nothing is judged:
// guessing the layout and refusing an upload on it would be worse than sending it.
//
// `caseSensitive` is whether that server's filesystem tells "BepInEx" from "bepinex". Only there does
// a differently spelled root matter: the file is written at the path the archive gives, so it would
// land in a second folder beside the real one. On Windows the same archive works, and refusing it
// would turn away an upload that was fine.
func CheckPaths(archivePath string, roots []string, caseSensitive bool) (found []PathProblem, complete bool, err error) {
	if len(roots) == 0 {
		return nil, false, nil
	}

	names, complete, err := entryNames(archivePath)
	if err != nil {
		return nil, false, err
	}

	seen := make(map[string]string, len(names))

	for _, name := range names {
		// Archives list folders in their own right. The server skips them and so must this, or an
		// ordinary "BepInEx/" entry reads as a file outside every root and refuses a good archive.
		if strings.HasSuffix(name, "/") || strings.HasSuffix(name, "\\") {
			continue
		}

		cleaned, ok := normalisePath(name)
		if !ok {
			found = append(found, PathProblem{
				Path:   name,
				Reason: "is not a path an archive may contain — it is absolute, names a drive, or climbs out with '..'.",
			})

			continue
		}

		if cleaned == "" {
			continue
		}

		switch meant, exact := rootOf(cleaned, roots); {
		case exact:
			// Where it should be, spelled the way the game spells it.

		case meant != "" && !caseSensitive:
			// The server's filesystem does not tell the two apart, so it lands where it should.

		case meant != "":
			found = append(found, PathProblem{
				Path: cleaned,
				Reason: fmt.Sprintf(
					"spells its folder differently from the game: it has to start '%s/' exactly. "+
						"This server's filesystem tells them apart, so it would land in a second "+
						"folder beside the real one where nothing would read it.", meant),
			})

			continue

		default:
			found = append(found, PathProblem{
				Path: cleaned,
				Reason: fmt.Sprintf(
					"is outside every folder an upload may write to (%s).", strings.Join(roots, ", ")),
			})

			continue
		}

		// Case-insensitive, because the install this lands on may be. Two entries differing only in
		// case cannot both exist there, so the archive has to say which it means.
		folded := strings.ToLower(cleaned)
		if already, clash := seen[folded]; clash {
			reason := "appears twice in the archive."
			if already != cleaned {
				reason = fmt.Sprintf("and '%s' differ only in case; no install can hold both.", already)
			}

			found = append(found, PathProblem{Path: cleaned, Reason: reason})

			continue
		}

		seen[folded] = cleaned
	}

	return found, complete, nil
}

// rootOf is the root a path sits under, and whether it spelled it the way the game does.
//
// The file is written at the path the archive gives, so on a case-sensitive filesystem
// "bepinex/plugins/Mod.dll" does not land in "BepInEx/plugins": it makes a second folder beside it
// that BepInEx never reads, and the mod is silently absent. Which is why a near miss is reported as
// its own thing rather than as "outside every folder" — the archive is nearly right, and saying so
// is the difference between a rename and a hunt.
func rootOf(cleaned string, roots []string) (meant string, exact bool) {
	lowered := strings.ToLower(cleaned)

	for _, root := range roots {
		trimmed := strings.TrimSuffix(root, "/")

		if strings.HasPrefix(cleaned, trimmed+"/") {
			return trimmed, true
		}

		if strings.HasPrefix(lowered, strings.ToLower(trimmed)+"/") {
			meant = trimmed
		}
	}

	return meant, false
}

// normalisePath is the entry as the server would read it, or false for one it would refuse outright.
func normalisePath(name string) (string, bool) {
	cleaned := strings.ReplaceAll(name, "\\", "/")

	// A drive letter or a UNC path is not relative to anything.
	if strings.HasPrefix(cleaned, "/") || strings.Contains(cleaned, ":") {
		return "", false
	}

	cleaned = strings.TrimPrefix(cleaned, "./")
	cleaned = strings.TrimSuffix(cleaned, "/")

	for _, segment := range strings.Split(cleaned, "/") {
		if segment == ".." {
			return "", false
		}
	}

	return path.Clean(cleaned), true
}
