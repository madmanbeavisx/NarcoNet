package clr

import (
	"encoding/binary"
	"unicode/utf16"
)

// Declared is what a server mod says about itself through IModMetadata.
//
// This is the version SPT reports: it loads the type and reads the properties. The assembly's own
// version is a different number that most project files never set — betterkeys declares 1.8.0 and
// builds as 0.0.1 — so it is not a fallback for this and nothing here treats it as one.
type Declared struct {
	GUID    string
	Name    string
	Version string

	// SptVersion is the range of SPT releases the mod says it works with — "~4.1.0". SPT refuses to
	// load a mod whose range its own version falls outside, so this is what says whether an upload
	// would even start.
	SptVersion string
}

const (
	// metadataInterface is what SPT looks for to decide a type describes a mod.
	metadataInterface = "IModMetadata"

	// The version is a SemanticVersioning.Version. Building one out of a literal is what this reads;
	// the SptVersion beside it is a Range built the same way and is a different question.
	versionType      = "Version"
	versionNamespace = "SemanticVersioning"
)

// ModMetadata reads what a server mod declares, or nil for an assembly that declares nothing.
//
// The values are property initialisers, so they are in the constructor's IL rather than in an
// attribute. Where the author wrote a literal or a const the compiler put a string there and it can
// be read without loading anything. Where they wrote anything else — a static field, a value worked
// out at startup — there is nothing to read, and that field comes back empty rather than guessed.
func ModMetadata(path string) (*Declared, error) {
	img, err := open(path)
	if err != nil {
		return nil, err
	}

	for number := uint32(1); number <= img.rows[tableTypeDef]; number++ {
		if !img.declaresMetadata(number) {
			continue
		}

		return img.readDeclared(number), nil
	}

	return nil, nil
}

// ModMetadataOf is ModMetadata for an assembly held in memory, as one inside an archive is.
func ModMetadataOf(assembly []byte) (*Declared, error) {
	img, err := read(assembly)
	if err != nil {
		return nil, err
	}

	for number := uint32(1); number <= img.rows[tableTypeDef]; number++ {
		if !img.declaresMetadata(number) {
			continue
		}

		return img.readDeclared(number), nil
	}

	return nil, nil
}

// declaresMetadata reports whether a type implements IModMetadata.
func (i *image) declaresMetadata(typeNumber uint32) bool {
	for number := uint32(1); number <= i.rows[tableInterfaceImpl]; number++ {
		row, ok := i.row(tableInterfaceImpl, number)
		if !ok {
			return false
		}

		if i.cellAt(tableInterfaceImpl, row, 0) != typeNumber {
			continue
		}

		table, index := decode(typeDefOrRef, i.cellAt(tableInterfaceImpl, row, 1))
		if i.typeName(table, index) == metadataInterface {
			return true
		}
	}

	return false
}

// readDeclared walks the type's constructors for the literals they store.
func (i *image) readDeclared(typeNumber uint32) *Declared {
	declared := &Declared{}

	for _, method := range i.methodsOf(typeNumber) {
		row, ok := i.row(tableMethodDef, method)
		if !ok {
			continue
		}

		// A record has two constructors: the one carrying the initialisers, and a copy constructor
		// that only moves fields about and yields nothing.
		if i.text(i.cellAt(tableMethodDef, row, 3)) != ".ctor" {
			continue
		}

		for _, stored := range i.assignments(i.cellAt(tableMethodDef, row, 0)) {
			switch stored.property {
			case "ModGuid":
				if declared.GUID == "" {
					declared.GUID = stored.value
				}
			case "Name":
				if declared.Name == "" {
					declared.Name = stored.value
				}
			case "Version":
				if declared.Version == "" {
					declared.Version = stored.value
				}
			case "SptVersion":
				if declared.SptVersion == "" {
					declared.SptVersion = stored.value
				}
			}
		}
	}

	if declared.GUID == "" && declared.Name == "" && declared.Version == "" && declared.SptVersion == "" {
		return nil
	}

	return declared
}

// methodsOf is the method rows a type owns.
//
// A type says where its methods start and the next one's start ends them, so the list is a range
// rather than anything stored per method.
func (i *image) methodsOf(typeNumber uint32) []uint32 {
	row, ok := i.row(tableTypeDef, typeNumber)
	if !ok {
		return nil
	}

	first := i.cellAt(tableTypeDef, row, 5)

	last := i.rows[tableMethodDef] + 1
	if next, ok := i.row(tableTypeDef, typeNumber+1); ok {
		last = i.cellAt(tableTypeDef, next, 5)
	}

	var methods []uint32
	for number := first; number < last && number <= i.rows[tableMethodDef]; number++ {
		methods = append(methods, number)
	}

	return methods
}

// assignment is one property a constructor stores a literal into.
type assignment struct {
	property string
	value    string
}

// assignments walks a method body for the string literals it stores into properties.
//
// One literal is held at a time and spent on the next store. That covers both shapes a property
// initialiser takes: ldstr straight into the backing field, and ldstr through a constructor, as
// Version and Range both are. Anything reaching a store by another route leaves nothing pending and
// yields nothing, which is the honest answer for a version this cannot see.
func (i *image) assignments(rva uint32) []assignment {
	il := i.methodBody(rva)
	if il == nil {
		return nil
	}

	var (
		found   []assignment
		pending string
		held    bool
		offset  int
	)

	for offset < len(il) {
		size := instructionLength(il, offset)
		if size <= 0 {
			// An opcode of unknown width. Walking on would read operand bytes as instructions and
			// find literals that are not there, so stop rather than report something invented.
			return found
		}

		code := il[offset]
		operand := offset + 1

		switch {
		case code == 0x72 && operand+4 <= len(il): // ldstr
			pending, held = i.userString(binary.LittleEndian.Uint32(il[operand:])), true

		case (code == 0x7D || code == 0x28 || code == 0x6F) && operand+4 <= len(il): // stfld, call, callvirt
			if held {
				if property := i.storeTarget(binary.LittleEndian.Uint32(il[operand:])); property != "" {
					found = append(found, assignment{property, pending})
					pending, held = "", false
				}
			}

		case code == 0x73 && operand+4 <= len(il): // newobj
			// Building a SemanticVersioning.Version out of the literal is the answer itself,
			// whatever it is then stored into. A Range is built the same way and is not.
			if held && i.isSemanticVersion(binary.LittleEndian.Uint32(il[operand:])) {
				found = append(found, assignment{"Version", pending})
				pending, held = "", false
			}
		}

		offset += size
	}

	return found
}

// methodBody is a method's IL, from its RVA.
func (i *image) methodBody(rva uint32) []byte {
	if rva == 0 {
		return nil
	}

	at := i.atRVA(rva)
	if at < 0 || at >= int64(len(i.raw)) {
		return nil
	}

	header := i.raw[at]

	// Two header shapes: a tiny one that is a single byte carrying the code size, and a fat one
	// whose size is counted in four-byte words.
	switch header & 0x03 {
	case 0x02:
		size := int64(header >> 2)
		start := at + 1

		if start+size > int64(len(i.raw)) {
			return nil
		}

		return i.raw[start : start+size]

	case 0x03:
		if at+12 > int64(len(i.raw)) {
			return nil
		}

		words := int64(i.raw[at+1]>>4) * 4
		size := int64(binary.LittleEndian.Uint32(i.raw[at+4:]))
		start := at + words

		if words < 12 || start+size > int64(len(i.raw)) || size < 0 {
			return nil
		}

		return i.raw[start : start+size]
	}

	return nil
}

// userString reads a #US entry, which is UTF-16 with a length that is itself compressed.
func (i *image) userString(token uint32) string {
	offset := token & 0xFFFFFF
	if int64(offset) >= int64(len(i.userStrings)) {
		return ""
	}

	raw := i.userStrings[offset:]

	length, read := uncompress(raw)
	if read == 0 || int64(read)+int64(length) > int64(len(raw)) {
		return ""
	}

	body := raw[read : read+int(length)]

	// A trailing byte says whether any character needs more than an ASCII round trip. It is not
	// part of the text.
	if len(body)%2 == 1 {
		body = body[:len(body)-1]
	}

	units := make([]uint16, 0, len(body)/2)
	for at := 0; at+1 < len(body); at += 2 {
		units = append(units, binary.LittleEndian.Uint16(body[at:]))
	}

	return string(utf16.Decode(units))
}

// storeTarget is the property a store writes to, from a backing field or a setter.
func (i *image) storeTarget(token uint32) string {
	member := i.memberName(token)
	if member == "" {
		return ""
	}

	// "<Version>k__BackingField", which is what an auto-property initialiser writes to.
	if len(member) > 1 && member[0] == '<' {
		if end := indexByte(member, '>'); end > 1 {
			return member[1:end]
		}
	}

	if len(member) > 4 && member[:4] == "set_" {
		return member[4:]
	}

	return ""
}

func indexByte(value string, want byte) int {
	for at := range len(value) {
		if value[at] == want {
			return at
		}
	}

	return -1
}

// memberName is the name a field or method token points at.
func (i *image) memberName(token uint32) string {
	table, number := tokenTarget(token)

	switch table {
	case tableField:
		if row, ok := i.row(tableField, number); ok {
			return i.text(i.cellAt(tableField, row, 1))
		}
	case tableMethodDef:
		if row, ok := i.row(tableMethodDef, number); ok {
			return i.text(i.cellAt(tableMethodDef, row, 3))
		}
	case tableMemberRef:
		if row, ok := i.row(tableMemberRef, number); ok {
			return i.text(i.cellAt(tableMemberRef, row, 1))
		}
	}

	return ""
}

// isSemanticVersion reports whether a newobj builds the version the interface asks for.
func (i *image) isSemanticVersion(token uint32) bool {
	table, number := tokenTarget(token)
	if table != tableMemberRef {
		return false
	}

	row, ok := i.row(tableMemberRef, number)
	if !ok {
		return false
	}

	owner, index := decode(memberRefParent, i.cellAt(tableMemberRef, row, 0))
	if owner != tableTypeRef {
		return false
	}

	typeRow, ok := i.row(tableTypeRef, index)
	if !ok {
		return false
	}

	return i.text(i.cellAt(tableTypeRef, typeRow, 1)) == versionType &&
		i.text(i.cellAt(tableTypeRef, typeRow, 2)) == versionNamespace
}

// tokenTarget splits a metadata token into its table and row.
func tokenTarget(token uint32) (int, uint32) {
	return int(token >> 24), token & 0xFFFFFF
}

// instructionLength is how many bytes one instruction takes, opcode included.
//
// A table rather than a step of one, because most of a constructor is operand bytes: walking those
// as if they were opcodes finds ldstr instructions that are not there and reports a version read out
// of the middle of a token.
func instructionLength(il []byte, offset int) int {
	code := il[offset]

	// The 0xFE prefix introduces the two-byte opcodes. None of them are stores or literals.
	if code == 0xFE {
		if offset+1 >= len(il) {
			return 0
		}

		switch second := il[offset+1]; {
		case second >= 0x09 && second <= 0x0E:
			return 4
		case second == 0x06 || second == 0x15 || second == 0x1C:
			return 6
		default:
			return 2
		}
	}

	return 1 + operandSize(il, offset, code)
}

func operandSize(il []byte, offset int, code byte) int {
	switch code {
	// switch: a count, then that many four-byte targets.
	case 0x45:
		return switchSize(il, offset)

	// int64 and float64.
	case 0x21, 0x23:
		return 8

	// Four-byte: tokens, branch targets, int32, float32.
	case 0x22, 0x20, 0x27, 0x28, 0x29, 0x38, 0x39, 0x3A, 0x3B, 0x3C, 0x3D, 0x3E, 0x3F, 0x40, 0x41,
		0x42, 0x43, 0x44, 0x6F, 0x70, 0x71, 0x72, 0x73, 0x74, 0x75, 0x79, 0x7B, 0x7C, 0x7D, 0x7E,
		0x7F, 0x80, 0x81, 0x8C, 0x8D, 0x8F, 0xA3, 0xA4, 0xA5, 0xC2, 0xC6, 0xD0:
		return 4

	// One-byte: short branches, short variable indexes, small constants.
	case 0x0E, 0x10, 0x0F, 0x11, 0x12, 0x13, 0x1F, 0x2B, 0x2C, 0x2D, 0x2E, 0x2F, 0x30, 0x31, 0x32,
		0x33, 0x34, 0x35, 0x36, 0x37:
		return 1

	default:
		return 0
	}
}

func switchSize(il []byte, offset int) int {
	if offset+5 > len(il) {
		return 0
	}

	count := int64(binary.LittleEndian.Uint32(il[offset+1:]))

	// A count that could not fit is a malformed body, not a very large switch.
	if count > int64(len(il))/4 {
		return 0
	}

	return 4 + (int(count) * 4)
}
