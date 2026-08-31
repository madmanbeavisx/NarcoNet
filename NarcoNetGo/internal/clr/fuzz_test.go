package clr_test

import (
	"os"
	"testing"

	"gitlab.com/flir063-spt/narconet/narconetgo/internal/clr"
)

// Reading assemblies out of an uploaded archive, on bytes nobody vouched for.
//
// These readers walk PE headers and metadata tables by offsets the file itself supplies, which is
// the shape where a length one byte too long reads off the end of a slice. Every entry point takes
// an admin's archive, so the bytes are attacker-influenced in the only sense that matters: nobody
// checked them before they got here.
//
// The contract is narrow and the same for all three — answer, or say it cannot, and never panic.
// The unit tests pin a handful of hand-made corruptions; this is the same claim without the guessing.
//
//	mise run go:fuzz

// seedFrom puts the real fixtures in, plus the truncations and single-byte edits that the shaped
// tests use. A fuzzer starting from valid metadata finds far more than one starting from noise.
func seedFrom(f *testing.F) {
	f.Helper()

	for _, fixture := range []string{pluginFixture, serverModFixture} {
		whole, err := os.ReadFile(fixture) //nolint:gosec // a committed fixture
		if err != nil {
			f.Fatalf("reading %s: %v", fixture, err)
		}

		f.Add(whole)

		for _, keep := range []int{64, 512, 4096, len(whole) / 2} {
			if keep < len(whole) {
				f.Add(whole[:keep])
			}
		}
	}

	// Neither an assembly nor nothing: the two shapes the readers have to tell apart.
	f.Add([]byte{0x4D, 0x5A})
	f.Add([]byte{})
}

func FuzzReadingAnAssembly(f *testing.F) {
	seedFrom(f)

	f.Fuzz(func(t *testing.T, assembly []byte) {
		// A plugin that answers has to answer with something. An identity with no guid would be
		// attributed to a mod named after nothing, which is worse than not answering at all.
		if identity, err := clr.PluginOf(assembly); err == nil && identity != nil {
			if identity.GUID == "" || identity.Version == "" {
				t.Errorf("read a plugin with nothing to identify it: %+v", identity)
			}
		}

		if declared, err := clr.ModMetadataOf(assembly); err == nil && declared != nil {
			// SptVersion may be absent — plenty of mods state none — but a name that is not there is
			// the same problem as a guid that is not.
			if declared.Name == "" {
				t.Errorf("read a server mod with no name: %+v", declared)
			}
		}

		for _, dependency := range dependenciesOf(t, assembly) {
			if dependency.GUID == "" {
				t.Error("read a dependency on nothing in particular")
			}
		}
	})
}

func dependenciesOf(t *testing.T, assembly []byte) []clr.Dependency {
	t.Helper()

	found, err := clr.DependenciesOf(assembly)
	if err != nil {
		return nil
	}

	return found
}
