package clr

import (
	"encoding/binary"
	"testing"
)

// dependencyBlob is a custom attribute value: the prolog, the arguments, then no named arguments.
func dependencyBlob(args ...[]byte) []byte {
	value := []byte{0x01, 0x00}
	for _, arg := range args {
		value = append(value, arg...)
	}

	return append(value, 0x00, 0x00)
}

// serText is a length-prefixed string. One byte of prefix covers anything up to 0x7F, which every
// guid and version here is far short of.
func serText(value string) []byte {
	return append([]byte{byte(len(value))}, value...) //nolint:gosec // test literals, all under 0x7F
}

func serFlags(value uint32) []byte {
	raw := make([]byte, 4)
	binary.LittleEndian.PutUint32(raw, value)

	return raw
}

func TestWhichOverloadTheAttributeUsed(t *testing.T) {
	for _, held := range []struct {
		name  string
		value []byte
		want  Dependency
	}{
		{
			// [BepInDependency("com.SPT.core", "4.0.0")]
			name:  "a stated version",
			value: dependencyBlob(serText("com.SPT.core"), serText("4.0.0")),
			want:  Dependency{GUID: "com.SPT.core", Minimum: "4.0.0", Hard: true},
		},
		{
			// [BepInDependency("com.fika.core")], which the compiler writes out in full.
			name:  "the default flags",
			value: dependencyBlob(serText("com.fika.core"), serFlags(1)),
			want:  Dependency{GUID: "com.fika.core", Hard: true},
		},
		{
			// [BepInDependency("com.fika.core", DependencyFlags.SoftDependency)]
			name:  "a soft dependency",
			value: dependencyBlob(serText("com.fika.core"), serFlags(2)),
			want:  Dependency{GUID: "com.fika.core", Hard: false},
		},
		{
			name:  "both flags at once",
			value: dependencyBlob(serText("com.fika.core"), serFlags(3)),
			want:  Dependency{GUID: "com.fika.core", Hard: true},
		},
		{
			name:  "a tail too short to hold the enum",
			value: dependencyBlob(serText("com.fika.core"), []byte{0x01}),
			want:  Dependency{GUID: "com.fika.core", Hard: true},
		},
	} {
		t.Run(held.name, func(t *testing.T) {
			found, ok := decodeDependency(held.value)
			if !ok {
				t.Fatalf("decodeDependency(%q) refused it", held.name)
			}

			if found != held.want {
				t.Errorf("got %+v, want %+v", found, held.want)
			}
		})
	}
}

func TestABlobThatIsNotADependencyIsPassedOver(t *testing.T) {
	for _, held := range []struct {
		name  string
		value []byte
	}{
		{"empty", nil},
		{"no prolog", []byte{0x09, 0x09, 0x04, 'a', 'b', 'c', 'd'}},
		{"no guid", dependencyBlob(serText(""))},
		{"a length running past the end", []byte{0x01, 0x00, 0x40, 'a'}},
	} {
		t.Run(held.name, func(t *testing.T) {
			if _, ok := decodeDependency(held.value); ok {
				t.Errorf("decodeDependency(%q) accepted it", held.name)
			}
		})
	}
}

// A version is told from flags by reading it, so a guid whose flags could pass for one would be
// misread. The enum's values put a NUL where a version's first digit would be.
func TestFlagsAreNotMistakenForAVersion(t *testing.T) {
	for _, value := range []uint32{1, 2, 3} {
		found, ok := decodeDependency(dependencyBlob(serText("com.fika.core"), serFlags(value)))
		if !ok {
			t.Fatalf("flags %d were refused", value)
		}

		if found.Minimum != "" {
			t.Errorf("flags %d read as version %q", value, found.Minimum)
		}
	}
}
