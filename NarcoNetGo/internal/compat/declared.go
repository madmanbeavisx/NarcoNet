package compat

import (
	"strings"

	"gitlab.com/flir063-spt/narconet/narconetgo/internal/clr"
)

// pluginRoot is where BepInEx looks. An attributed assembly anywhere else is never loaded as one,
// so it neither provides a dependency nor declares one that matters.
const pluginRoot = "BepInEx/plugins/"

// narcoNetPlugins is what this mod's own client half declares itself as, mirroring
// NarcoNetConstants.PluginGuid the way internal/gameroot mirrors its directory name.
var narcoNetPlugins = []string{
	"com.madmanbeavis.narconet",
	"com.madmanbeavis.narconet.client",
	"com.madmanbeavis.narconet.patcher",
}

// alwaysPresent are the plugins a client has whatever this server serves.
//
// Both sit under a path excluded from sync — BepInEx/plugins/sptushonka and
// BepInEx/plugins/MadManBeavis-NarcoNet — so a check against what the server serves would find
// neither and call every mod in the world broken. SPT's own modules come with the client's SPT
// install, and NarcoNet's plugin is how the client is talking to this server at all.
//
// For SPT there is a second reason: whether this server is new enough is what Incompatible answers,
// and a worse second answer beside a good one helps nobody.
func alwaysPresent(guid string) bool {
	if sptPlugin(guid) {
		return true
	}

	for _, known := range narcoNetPlugins {
		if strings.EqualFold(guid, known) {
			return true
		}
	}

	return false
}

// Provided is a plugin an archive would install, by the GUID a dependent names it with.
type Provided struct {
	Path    string `json:"path"`
	GUID    string `json:"guid"`
	Version string `json:"version"`
}

// Required is what a plugin in an archive needs loaded before it.
type Required struct {
	Path string `json:"path"`
	GUID string `json:"guid"`

	// Minimum is empty when the attribute stated flags instead of a version.
	Minimum string `json:"minimum"`

	// Hard is BepInEx skipping the plugin entirely when this is absent.
	Hard bool `json:"hard"`
}

// Inspection is everything one read of an archive can say about it.
type Inspection struct {
	// Complete is false when the archive would not open here, or the walk stopped at its bounds.
	// Provides and Requires are then part of what it holds rather than all of it, and a caller must
	// not conclude anything is absent from them.
	Complete bool

	// Judged is false when there was no SPT version to compare against. Not a verdict: Incompatible
	// is empty because nothing was asked, not because nothing was wrong.
	Judged bool

	// Incompatible is what this SPT would refuse to load.
	Incompatible []Incompatible

	// Provides and Requires cover the client plugins only, and are readable whether or not the SPT
	// version was.
	Provides []Provided
	Requires []Required
}

// Inspect reads every assembly in an archive once and reports everything that read can say.
//
// One walk, because extracting the assemblies is the expensive part and a large archive must not be
// read twice to answer two questions about the same bytes.
func Inspect(archivePath, sptVersion string, onProgress func(done, total int)) (Inspection, error) {
	held, complete, err := assemblies(archivePath, onProgress)
	if err != nil {
		return Inspection{}, err
	}

	spt := parseVersion(sptVersion)
	found := Inspection{Complete: complete, Judged: spt != nil}

	for _, one := range held {
		serverMod := strings.HasPrefix(strings.ToLower(one.path), strings.ToLower(serverModRoot))

		if spt != nil {
			var reason string

			if serverMod {
				reason = serverRefusal(spt, one.bytes)
			} else {
				reason = pluginRefusal(spt, one.bytes)
			}

			if reason != "" {
				found.Incompatible = append(found.Incompatible, Incompatible{Path: one.path, Reason: reason})
			}
		}

		if !serverMod && strings.HasPrefix(strings.ToLower(one.path), strings.ToLower(pluginRoot)) {
			found.declare(one)
		}
	}

	return found, nil
}

// declare records what one client plugin is and what it asks for.
func (i *Inspection) declare(one assembly) {
	if identity, err := clr.PluginOf(one.bytes); err == nil && identity != nil {
		i.Provides = append(i.Provides, Provided{
			Path:    one.path,
			GUID:    identity.GUID,
			Version: identity.Version,
		})
	}

	dependencies, err := clr.DependenciesOf(one.bytes)
	if err != nil {
		return
	}

	for _, dependency := range dependencies {
		if alwaysPresent(dependency.GUID) {
			continue
		}

		i.Requires = append(i.Requires, Required{
			Path:    one.path,
			GUID:    dependency.GUID,
			Minimum: dependency.Minimum,
			Hard:    dependency.Hard,
		})
	}
}
