package compat

import (
	"strings"

	"github.com/Masterminds/semver/v3"

	"gitlab.com/flir063-spt/narconet/narconetgo/internal/clr"
)

// Incompatible is one assembly in an archive a server would refuse to load.
type Incompatible struct {
	Path   string `json:"path"`
	Reason string `json:"reason"`
}

// sptPlugins are the SPT modules a client plugin can depend on, all stamped with the SPT version by
// the modules' Directory.Build.props. A dependency on anything else is another mod's business.
var sptPlugins = []string{
	"com.sptushonka.core",
	"com.sptushonka.custom",
	"com.sptushonka.singleplayer",
	"com.sptushonka.debugging",
	"com.SPT.core",
	"com.SPT.custom",
	"com.SPT.singleplayer",
	"com.SPT.debugging",
}

// retiredSptPrefix is what the same plugins were called up to 4.1. SPT 5.0 has nothing under these
// names, so a plugin that requires one was built for the Mono client and cannot load.
const retiredSptPrefix = "com.spt."

// firstRenamedMajor is the first SPT whose client is IL2CPP and whose plugins carry the new names.
const firstRenamedMajor = 5

// serverModRoot is where a server mod lives. What is under it is judged by its IModMetadata; what is
// not is a client plugin and is judged by its BepInEx dependencies.
const serverModRoot = "SPT_Runtime/user/mods/"

// Check reads every assembly in an archive and reports what the given SPT would refuse to load.
//
// Both halves, because one archive routinely holds both — a mod with a client plugin and a server
// mod, or a folder of addons beside the plugin they extend. Each is judged the way the thing that
// loads it judges it: a server mod against the SptVersion range it declares, which SPT enforces
// exactly; a client plugin against the floor its [BepInDependency] states, which BepInEx treats as
// "this version or later".
//
// An empty sptVersion means the server would not say what it runs. Nothing is reported then, because
// there is nothing to judge against and inventing a verdict is worse than withholding one.
//
// `complete` is false when the archive could not be read within its bounds, or when there was no
// version to judge against. A caller must not present an incomplete check as a clean bill of health:
// the upload should go ahead and the server should answer.
func Check(archivePath, sptVersion string) (found []Incompatible, complete bool, err error) {
	return CheckWithProgress(archivePath, sptVersion, nil)
}

// CheckWithProgress is Check, saying how far through the archive it is.
//
// Reading assemblies out of a large archive takes long enough to look like nothing is happening,
// which is the whole reason the window asks before uploading rather than after.
func CheckWithProgress(
	archivePath, sptVersion string, onProgress func(done, total int),
) (found []Incompatible, complete bool, err error) {
	inspection, err := Inspect(archivePath, sptVersion, onProgress)
	if err != nil {
		return nil, false, err
	}

	// Nothing to judge against reads as incomplete here, because a caller of this asks only about
	// compatibility and an empty answer to a question never put must not pass for a clean one.
	return inspection.Incompatible, inspection.Complete && inspection.Judged, nil
}

// serverRefusal is a server mod's declared range, which SPT enforces.
func serverRefusal(spt *semver.Version, assembly []byte) string {
	declared, err := clr.ModMetadataOf(assembly)
	if err != nil || declared == nil || declared.SptVersion == "" {
		return ""
	}

	constraint, err := semver.NewConstraint(declared.SptVersion)
	if err != nil {
		// A range this cannot parse is one it cannot judge.
		return ""
	}

	if constraint.Check(spt) {
		return ""
	}

	return "targets SPT " + declared.SptVersion + ", and this server is " + spt.String() + ". SPT will not load it."
}

// pluginRefusal is a plugin asking for an SPT newer than the server's, which BepInEx refuses.
func pluginRefusal(spt *semver.Version, assembly []byte) string {
	dependencies, err := clr.DependenciesOf(assembly)
	if err != nil {
		return ""
	}

	for _, dependency := range dependencies {
		if spt.Major() >= firstRenamedMajor && dependency.Hard &&
			strings.HasPrefix(strings.ToLower(dependency.GUID), retiredSptPrefix) {
			return "needs " + dependency.GUID + ", which SPT 4.x had and SPT " + spt.String() +
				" does not. It was built for an older SPT, and BepInEx will not load it."
		}

		if dependency.Minimum == "" || !sptPlugin(dependency.GUID) {
			continue
		}

		minimum, err := semver.NewVersion(dependency.Minimum)
		if err != nil {
			continue
		}

		// Only ever too new. A floor below this version is the floor doing its job — Enemy Markers
		// asks for 4.0.0 and runs on 4.1.3.
		if spt.LessThan(minimum) {
			return "needs " + dependency.GUID + " " + dependency.Minimum + " or later, and this server is " +
				spt.String() + ". BepInEx will not load it."
		}
	}

	return ""
}

// parseVersion is the server's answer, or nil when it did not give one this understands.
func parseVersion(reported string) *semver.Version {
	parsed, err := semver.NewVersion(strings.TrimSpace(reported))
	if err != nil {
		return nil
	}

	return parsed
}

func sptPlugin(guid string) bool {
	for _, known := range sptPlugins {
		if strings.EqualFold(guid, known) {
			return true
		}
	}

	return false
}
