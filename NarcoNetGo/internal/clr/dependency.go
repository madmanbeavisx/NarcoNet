package clr

import "encoding/binary"

// Dependency is what a plugin needs loaded before it, and the oldest version that will do.
//
// BepInEx reads Minimum as a floor rather than a target: the dependency must be present at that
// version or later. A plugin asking for com.SPT.core 4.0.0 runs happily on 4.1.3 — that is the rule
// working, not a mismatch.
type Dependency struct {
	GUID string

	// Minimum is empty when the attribute stated flags instead of a version.
	Minimum string

	// Hard is BepInEx skipping the plugin entirely when this is absent. A soft dependency only
	// orders the two when both are present.
	Hard bool
}

// dependencyAttribute is what a plugin says it needs loaded before it.
const dependencyAttribute = "BepInDependency"

// dependencyFlagHard is DependencyFlags.HardDependency.
const dependencyFlagHard = 1

// Dependencies reads every [BepInDependency] a plugin declares.
//
// The attribute has a second constructor taking flags rather than a version, and the blob does not
// say which was used. A second value that does not read as a version is therefore not one: it is the
// flags overload, and that dependency simply states no minimum.
func Dependencies(path string) ([]Dependency, error) {
	img, err := open(path)
	if err != nil {
		return nil, err
	}

	return img.dependencies(), nil
}

// DependenciesOf is the same for an assembly held in memory, as one inside an archive is.
func DependenciesOf(assembly []byte) ([]Dependency, error) {
	img, err := read(assembly)
	if err != nil {
		return nil, err
	}

	return img.dependencies(), nil
}

func (i *image) dependencies() []Dependency {
	var found []Dependency

	i.attributes(func(name string, value []byte, _ uint32) bool {
		if name != dependencyAttribute {
			return true
		}

		if dependency, ok := decodeDependency(value); ok {
			found = append(found, dependency)
		}

		return true
	})

	return found
}

// decodeDependency reads one [BepInDependency] blob.
func decodeDependency(value []byte) (Dependency, bool) {
	if len(value) < 2 || binary.LittleEndian.Uint16(value) != blobProlog {
		return Dependency{}, false
	}

	guid, rest, ok := serString(value[2:])
	if !ok || guid == "" {
		return Dependency{}, false
	}

	// The version overload, which BepInEx defines in terms of the hard one.
	if candidate, _, ok := serString(rest); ok && looksLikeVersion(candidate) {
		return Dependency{GUID: guid, Minimum: candidate, Hard: true}, true
	}

	return Dependency{GUID: guid, Hard: hard(rest)}, true
}

// hard reads the DependencyFlags the attribute stated.
//
// A tail too short to hold the enum is read as a hard dependency, which is the attribute's own
// default.
func hard(rest []byte) bool {
	if len(rest) < 4 {
		return true
	}

	return binary.LittleEndian.Uint32(rest)&dependencyFlagHard != 0
}

// looksLikeVersion is digits and dots. The flags overload's bytes do not read as one.
func looksLikeVersion(value string) bool {
	if value == "" || value[0] < '0' || value[0] > '9' {
		return false
	}

	for at := range len(value) {
		if (value[at] < '0' || value[at] > '9') && value[at] != '.' {
			return false
		}
	}

	return true
}
