// Package clr reads what a .NET assembly says about itself, without loading it.
//
// The server does this in C# to build its mod list. This is the same reader in Go, so the window can
// say what is installed on *this* machine — which the server cannot know, and which the sync hashes
// can only answer as same-or-different rather than as a version.
//
// Loading the assembly is not an option: these reference Unity and BepInEx, which are not present in
// any process that would want to ask, and loading a plugin would run its module initialiser. Reading
// the metadata directly needs neither.
//
// Nothing here fails loudly for a caller walking a directory. A file that is not a managed assembly,
// or is truncated, or was written by a compiler doing something unexpected, is simply a file with
// nothing to say.
package clr

import (
	"bytes"
	"debug/pe"
	"encoding/binary"
	"errors"
	"fmt"
	"os"
)

// ErrNotManaged is returned for a file with no .NET metadata: a native DLL, or not a PE at all.
var ErrNotManaged = errors.New("not a managed assembly")

// Identity is what a plugin declares through [BepInPlugin] — the name a player recognises, which
// need not match the file, the folder, or the assembly version.
type Identity struct {
	GUID    string
	Name    string
	Version string
}

// image is a parsed metadata section: the heaps, and where each table's rows start.
type image struct {
	strings []byte
	blobs   []byte

	// userStrings is the #US heap, where the literals a method loads with ldstr live.
	userStrings []byte

	// raw is the whole file, and sections maps a virtual address into it. A method body is found
	// by its RVA, which is not a file offset and differs per section.
	raw      []byte
	sections []sectionRange

	// rows is the row count per table, and starts the file offset of its first row.
	rows   [tableCount]uint32
	starts [tableCount]int64

	// widths is one row's size per table.
	widths [tableCount]int

	// data is the whole table stream.
	data []byte

	// index widths, decided by how much there is to point at.
	stringWide bool
	guidWide   bool
	blobWide   bool
}

// open reads a file's metadata into memory.
func open(path string) (*image, error) {
	file, err := pe.Open(path)
	if err != nil {
		return nil, fmt.Errorf("%w: %s", ErrNotManaged, path)
	}
	defer func() { _ = file.Close() }()

	directory, err := clrDirectory(file)
	if err != nil {
		return nil, err
	}

	raw, err := os.ReadFile(path) //nolint:gosec // reading a caller's path is what this package is for
	if err != nil {
		return nil, err
	}

	// The CLI header, whose fourth and fifth words locate the metadata root.
	header, err := at(raw, resolve(file, directory.VirtualAddress), 16)
	if err != nil {
		return nil, err
	}

	root := resolve(file, binary.LittleEndian.Uint32(header[8:]))
	size := binary.LittleEndian.Uint32(header[12:])

	metadata, err := at(raw, root, int(size))
	if err != nil {
		return nil, err
	}

	img, err := parse(metadata)
	if err != nil {
		return nil, err
	}

	img.raw = raw
	for _, section := range file.Sections {
		img.sections = append(img.sections, sectionRange{
			virtual: section.VirtualAddress,
			size:    section.VirtualSize,
			offset:  section.Offset,
		})
	}

	return img, nil
}

// read is open for bytes already in hand, as an archive's entry is.
func read(assembly []byte) (*image, error) {
	file, err := pe.NewFile(bytes.NewReader(assembly))
	if err != nil {
		return nil, fmt.Errorf("%w: %w", ErrNotManaged, err)
	}

	defer func() { _ = file.Close() }()

	directory, err := clrDirectory(file)
	if err != nil {
		return nil, err
	}

	header, err := at(assembly, resolve(file, directory.VirtualAddress), 16)
	if err != nil {
		return nil, err
	}

	root := resolve(file, binary.LittleEndian.Uint32(header[8:]))
	size := binary.LittleEndian.Uint32(header[12:])

	metadata, err := at(assembly, root, int(size))
	if err != nil {
		return nil, err
	}

	img, err := parse(metadata)
	if err != nil {
		return nil, err
	}

	img.raw = assembly
	for _, section := range file.Sections {
		img.sections = append(img.sections, sectionRange{
			virtual: section.VirtualAddress,
			size:    section.VirtualSize,
			offset:  section.Offset,
		})
	}

	return img, nil
}

// sectionRange maps one section's virtual addresses onto its bytes in the file.
type sectionRange struct {
	virtual uint32
	size    uint32
	offset  uint32
}

// atRVA is where a virtual address lands in the file, or -1.
func (i *image) atRVA(rva uint32) int64 {
	for _, section := range i.sections {
		if rva >= section.virtual && rva < section.virtual+section.size {
			return int64(section.offset + (rva - section.virtual))
		}
	}

	return -1
}

// clrDirectory finds the CLI header's data directory entry, which is the fifteenth.
func clrDirectory(file *pe.File) (pe.DataDirectory, error) {
	const clrEntry = 14

	switch header := file.OptionalHeader.(type) {
	case *pe.OptionalHeader32:
		if len(header.DataDirectory) > clrEntry && header.DataDirectory[clrEntry].VirtualAddress != 0 {
			return header.DataDirectory[clrEntry], nil
		}
	case *pe.OptionalHeader64:
		if len(header.DataDirectory) > clrEntry && header.DataDirectory[clrEntry].VirtualAddress != 0 {
			return header.DataDirectory[clrEntry], nil
		}
	}

	return pe.DataDirectory{}, ErrNotManaged
}

// resolve turns a virtual address into a file offset, which are not the same and differ per section.
func resolve(file *pe.File, rva uint32) int64 {
	for _, section := range file.Sections {
		if rva >= section.VirtualAddress && rva < section.VirtualAddress+section.VirtualSize {
			return int64(section.Offset + (rva - section.VirtualAddress))
		}
	}

	return -1
}

// at slices a region, refusing one that runs off the end rather than panicking.
func at(raw []byte, offset int64, size int) ([]byte, error) {
	if offset < 0 || size < 0 || offset+int64(size) > int64(len(raw)) {
		return nil, fmt.Errorf("%w: metadata runs past the end of the file", ErrNotManaged)
	}

	return raw[offset : offset+int64(size)], nil
}

// parse reads the metadata root, its streams, and the table directory.
func parse(metadata []byte) (*image, error) {
	const signature = 0x424A5342 // "BSJB"

	if len(metadata) < 20 || binary.LittleEndian.Uint32(metadata) != signature {
		return nil, fmt.Errorf("%w: no metadata signature", ErrNotManaged)
	}

	// A length-prefixed version string, padded to a four-byte boundary, then flags and a count.
	length := binary.LittleEndian.Uint32(metadata[12:])
	cursor := 16 + align4(int(length))

	if cursor+4 > len(metadata) {
		return nil, fmt.Errorf("%w: truncated metadata root", ErrNotManaged)
	}

	count := int(binary.LittleEndian.Uint16(metadata[cursor+2:]))
	cursor += 4

	streams := map[string][]byte{}

	for range count {
		if cursor+8 > len(metadata) {
			return nil, fmt.Errorf("%w: truncated stream header", ErrNotManaged)
		}

		offset := binary.LittleEndian.Uint32(metadata[cursor:])
		size := binary.LittleEndian.Uint32(metadata[cursor+4:])
		cursor += 8

		name, read, err := streamName(metadata[cursor:])
		if err != nil {
			return nil, err
		}

		cursor += read

		if int64(offset)+int64(size) > int64(len(metadata)) {
			return nil, fmt.Errorf("%w: stream %q runs past the end", ErrNotManaged, name)
		}

		streams[name] = metadata[offset : offset+size]
	}

	// "#-" is the uncompressed form, which a compiler emits only for edit-and-continue builds. It
	// holds the same tables, so it is read the same way.
	tables, ok := streams["#~"]
	if !ok {
		if tables, ok = streams["#-"]; !ok {
			return nil, fmt.Errorf("%w: no table stream", ErrNotManaged)
		}
	}

	img, err := directory(tables, streams["#Strings"], streams["#Blob"])
	if err != nil {
		return nil, err
	}

	img.userStrings = streams["#US"]

	return img, nil
}

// streamName reads a null-terminated name padded to a four-byte boundary.
func streamName(raw []byte) (string, int, error) {
	end := 0
	for end < len(raw) && raw[end] != 0 {
		end++
	}

	if end == len(raw) {
		return "", 0, fmt.Errorf("%w: unterminated stream name", ErrNotManaged)
	}

	return string(raw[:end]), align4(end + 1), nil
}

func align4(n int) int { return (n + 3) &^ 3 }

// directory reads the table header and works out where every table's rows begin.
func directory(tables, text, blobs []byte) (*image, error) {
	if len(tables) < 24 {
		return nil, fmt.Errorf("%w: truncated table header", ErrNotManaged)
	}

	heaps := tables[6]
	valid := binary.LittleEndian.Uint64(tables[8:])

	img := &image{
		strings:    text,
		blobs:      blobs,
		data:       tables,
		stringWide: heaps&0x01 != 0,
		guidWide:   heaps&0x02 != 0,
		blobWide:   heaps&0x04 != 0,
	}

	// A row count per present table, in table order.
	cursor := 24

	for table := range tableCount {
		if valid&(1<<uint(table)) == 0 {
			continue
		}

		if cursor+4 > len(tables) {
			return nil, fmt.Errorf("%w: truncated row counts", ErrNotManaged)
		}

		img.rows[table] = binary.LittleEndian.Uint32(tables[cursor:])
		cursor += 4
	}

	// Every table's width has to be known before any table's start can be, because rows are stored
	// back to back with nothing between them.
	for table := range tableCount {
		img.widths[table] = img.rowWidth(table)
	}

	for table := range tableCount {
		img.starts[table] = int64(cursor)
		cursor += int(img.rows[table]) * img.widths[table]
	}

	if cursor > len(tables) {
		return nil, fmt.Errorf("%w: tables run past the end of the stream", ErrNotManaged)
	}

	return img, nil
}

// rowWidth adds up one row's columns.
func (i *image) rowWidth(table int) int {
	width := 0
	for _, c := range schema[table] {
		width += i.cellWidth(c)
	}

	return width
}

func (i *image) cellWidth(c cell) int {
	switch c.kind {
	case colByte:
		return 1
	case colUint16:
		return 2
	case colUint32:
		return 4
	case colString:
		return wide(i.stringWide)
	case colGUID:
		return wide(i.guidWide)
	case colBlob:
		return wide(i.blobWide)
	case colTable:
		return i.simpleWidth(c.table)
	case colCoded:
		return i.codedWidth(c.coded)
	}

	return 2
}

func wide(is bool) int {
	if is {
		return 4
	}

	return 2
}

// simpleWidth is two bytes until a table outgrows what two bytes can address.
func (i *image) simpleWidth(table int) int {
	if i.rows[table] >= 1<<16 {
		return 4
	}

	return 2
}

// codedWidth is two bytes until the largest table it can point at outgrows the room left after the
// tag bits.
func (i *image) codedWidth(targets []int) int {
	bits := tagBits(len(targets))

	var largest uint32
	for _, table := range targets {
		if table >= 0 && i.rows[table] > largest {
			largest = i.rows[table]
		}
	}

	if largest >= 1<<(16-bits) {
		return 4
	}

	return 2
}

// tagBits is how many low bits a coded index spends naming which table it means.
func tagBits(targets int) uint {
	bits := uint(0)
	for 1<<bits < targets {
		bits++
	}

	return bits
}

// row returns one row of a table, one-based as tokens are.
func (i *image) row(table int, number uint32) ([]byte, bool) {
	if number == 0 || number > i.rows[table] {
		return nil, false
	}

	start := i.starts[table] + int64(number-1)*int64(i.widths[table])
	end := start + int64(i.widths[table])

	if end > int64(len(i.data)) {
		return nil, false
	}

	return i.data[start:end], true
}

// cellAt reads one column out of a row, returning its raw numeric value.
func (i *image) cellAt(table int, row []byte, column int) uint32 {
	offset := 0
	for _, c := range schema[table][:column] {
		offset += i.cellWidth(c)
	}

	c := schema[table][column]
	width := i.cellWidth(c)

	if offset+width > len(row) {
		return 0
	}

	switch width {
	case 1:
		return uint32(row[offset])
	case 2:
		return uint32(binary.LittleEndian.Uint16(row[offset:]))
	default:
		return binary.LittleEndian.Uint32(row[offset:])
	}
}

// text reads a #Strings entry.
func (i *image) text(offset uint32) string {
	if int64(offset) >= int64(len(i.strings)) {
		return ""
	}

	raw := i.strings[offset:]
	if end := indexZero(raw); end >= 0 {
		return string(raw[:end])
	}

	return string(raw)
}

func indexZero(raw []byte) int {
	for at, value := range raw {
		if value == 0 {
			return at
		}
	}

	return -1
}

// blobAt reads a #Blob entry, whose length is itself compressed.
func (i *image) blobAt(offset uint32) []byte {
	if int64(offset) >= int64(len(i.blobs)) {
		return nil
	}

	raw := i.blobs[offset:]

	length, read := uncompress(raw)
	if read == 0 || int64(read)+int64(length) > int64(len(raw)) {
		return nil
	}

	return raw[read : read+int(length)]
}

// uncompress reads the variable-width integer the metadata format uses for lengths. One byte for
// small values, two for middling, four for the rest, told apart by the top bits.
func uncompress(raw []byte) (uint32, int) {
	if len(raw) == 0 {
		return 0, 0
	}

	switch {
	case raw[0]&0x80 == 0:
		return uint32(raw[0]), 1
	case raw[0]&0xC0 == 0x80:
		if len(raw) < 2 {
			return 0, 0
		}

		return uint32(raw[0]&0x3F)<<8 | uint32(raw[1]), 2
	case raw[0]&0xE0 == 0xC0:
		if len(raw) < 4 {
			return 0, 0
		}

		return uint32(raw[0]&0x1F)<<24 | uint32(raw[1])<<16 | uint32(raw[2])<<8 | uint32(raw[3]), 4
	}

	return 0, 0
}

// decode splits a coded index into the table it names and the row within it.
func decode(targets []int, value uint32) (int, uint32) {
	bits := tagBits(len(targets))
	tag := int(value & (1<<bits - 1))

	if tag >= len(targets) || targets[tag] < 0 {
		return -1, 0
	}

	return targets[tag], value >> bits
}

// serString reads the length-prefixed string a custom attribute blob stores. A length of 0xFF means
// null, which is not the same as empty.
func serString(raw []byte) (string, []byte, bool) {
	if len(raw) == 0 {
		return "", nil, false
	}

	if raw[0] == 0xFF {
		return "", raw[1:], true
	}

	length, read := uncompress(raw)
	if read == 0 || int64(read)+int64(length) > int64(len(raw)) {
		return "", nil, false
	}

	return string(raw[read : read+int(length)]), raw[read+int(length):], true
}

// attributeName is the name of the type a custom attribute constructs.
func (i *image) attributeName(row []byte) string {
	table, number := decode(customAttributeType, i.cellAt(tableCustomAttribute, row, 1))

	var parent uint32

	switch table {
	case tableMemberRef:
		member, ok := i.row(tableMemberRef, number)
		if !ok {
			return ""
		}

		owner, index := decode(memberRefParent, i.cellAt(tableMemberRef, member, 0))
		if owner != tableTypeRef && owner != tableTypeDef {
			return ""
		}

		return i.typeName(owner, index)

	case tableMethodDef:
		// A constructor defined here rather than referenced, which happens when the attribute type
		// lives in the same assembly. Its declaring type is whichever TypeDef owns this method.
		parent = number

		return i.declaringType(parent)
	}

	return ""
}

// typeName is a type's own name, without its namespace.
func (i *image) typeName(table int, number uint32) string {
	row, ok := i.row(table, number)
	if !ok {
		return ""
	}

	switch table {
	case tableTypeRef:
		return i.text(i.cellAt(tableTypeRef, row, 1))
	case tableTypeDef:
		return i.text(i.cellAt(tableTypeDef, row, 1))
	}

	return ""
}

// declaringType walks the TypeDef table to find which type owns a method, since a method does not
// name its owner: each TypeDef says where its methods start, and the next one's start ends them.
func (i *image) declaringType(method uint32) string {
	for number := uint32(1); number <= i.rows[tableTypeDef]; number++ {
		row, ok := i.row(tableTypeDef, number)
		if !ok {
			break
		}

		first := i.cellAt(tableTypeDef, row, 5)

		last := i.rows[tableMethodDef] + 1
		if next, ok := i.row(tableTypeDef, number+1); ok {
			last = i.cellAt(tableTypeDef, next, 5)
		}

		if method >= first && method < last {
			return i.text(i.cellAt(tableTypeDef, row, 1))
		}
	}

	return ""
}

// attributes walks every custom attribute, calling back with its type name and value blob. The
// callback stops the walk by returning false.
func (i *image) attributes(visit func(name string, value []byte, parent uint32) bool) {
	for number := uint32(1); number <= i.rows[tableCustomAttribute]; number++ {
		row, ok := i.row(tableCustomAttribute, number)
		if !ok {
			return
		}

		name := i.attributeName(row)
		if name == "" {
			continue
		}

		value := i.blobAt(i.cellAt(tableCustomAttribute, row, 2))

		if !visit(name, value, i.cellAt(tableCustomAttribute, row, 0)) {
			return
		}
	}
}

// blobProlog is what every custom attribute value starts with.
const blobProlog = 0x0001

// Plugin reads the [BepInPlugin] a client plugin declares.
//
// Matched on the type name alone, as the server does: BepInEx's own assembly is not here to compare
// against, and nothing else is called this.
//
// Returns nil with no error for a managed assembly that is not a plugin, which most are.
func Plugin(path string) (*Identity, error) {
	img, err := open(path)
	if err != nil {
		return nil, err
	}

	return img.plugin(), nil
}

// PluginOf is the same for an assembly held in memory, as one inside an archive is.
func PluginOf(assembly []byte) (*Identity, error) {
	img, err := read(assembly)
	if err != nil {
		return nil, err
	}

	return img.plugin(), nil
}

func (i *image) plugin() *Identity {
	var found *Identity

	i.attributes(func(name string, value []byte, _ uint32) bool {
		if name != "BepInPlugin" || len(value) < 2 || binary.LittleEndian.Uint16(value) != blobProlog {
			return true
		}

		// Three strings after the prolog: guid, name, version. A blob holding fewer belongs to a
		// different constructor than the one this understands, so it is passed over, not guessed at.
		guid, rest, ok := serString(value[2:])
		if !ok {
			return true
		}

		label, rest, ok := serString(rest)
		if !ok {
			return true
		}

		version, _, ok := serString(rest)
		if !ok || version == "" {
			return true
		}

		if label == "" {
			label = guid
		}

		found = &Identity{GUID: guid, Name: label, Version: version}

		return false
	})

	return found
}

// release drops the build metadata a semantic version carries after a plus. "1.0.4+f27d58af…" is
// one version, not two, and the commit it came from makes every build look different.
