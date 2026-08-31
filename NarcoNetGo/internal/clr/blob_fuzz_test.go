package clr

import "testing"

// One custom attribute blob, which is where the length-prefixed strings live.
//
// Separate from the whole-assembly target because it reaches the same code far more cheaply: a
// mutation of a whole PE usually fails a header check and never gets here, where every input to
// this one is a blob by construction.
func FuzzDecodeDependency(f *testing.F) {
	f.Add(dependencyBlob(serText("com.SPT.core"), serText("4.0.0")))
	f.Add(dependencyBlob(serText("com.fika.core"), serFlags(1)))
	f.Add(dependencyBlob(serText("com.fika.core"), serFlags(2)))
	f.Add(dependencyBlob(serText("")))
	f.Add([]byte{0x01, 0x00, 0xFF})
	f.Add([]byte{0x01, 0x00, 0x40, 'a'})
	f.Add([]byte{})

	f.Fuzz(func(t *testing.T, value []byte) {
		found, ok := decodeDependency(value)
		if !ok {
			return
		}

		// A dependency that is accepted has to name something. One with an empty guid would be
		// compared against every plugin's guid and match none, and get reported as missing.
		if found.GUID == "" {
			t.Errorf("accepted a dependency on nothing: %+v", found)
		}

		// Minimum is either a version or absent. Anything else reaching it means the flags overload
		// was read as a string, which is what tells the two constructors apart.
		if found.Minimum != "" && !looksLikeVersion(found.Minimum) {
			t.Errorf("accepted %q as a version", found.Minimum)
		}
	})
}
