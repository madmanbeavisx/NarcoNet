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
}

// dependencyAttribute is what a plugin says it needs loaded before it.
const dependencyAttribute = "BepInDependency"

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
		if name != dependencyAttribute || len(value) < 2 || binary.LittleEndian.Uint16(value) != blobProlog {
			return true
		}

		guid, rest, ok := serString(value[2:])
		if !ok || guid == "" {
			return true
		}

		minimum := ""
		if candidate, _, ok := serString(rest); ok && looksLikeVersion(candidate) {
			minimum = candidate
		}

		found = append(found, Dependency{GUID: guid, Minimum: minimum})

		return true
	})

	return found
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
