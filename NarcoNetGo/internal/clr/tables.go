package clr

// The metadata tables, as ECMA-335 II.22 defines them.
//
// All of them, not just the four this package reads. Rows are variable-width and stored back to
// back with no index, so the only way to find where one table starts is to add up the widths of
// every table before it — which needs every table's shape, including the ones nothing here cares
// about.

// Table numbers. Only the ones this package names are listed; the rest are addressed by index.
const (
	tableModule          = 0x00
	tableTypeRef         = 0x01
	tableTypeDef         = 0x02
	tableField           = 0x04
	tableMethodDef       = 0x06
	tableParam           = 0x08
	tableInterfaceImpl   = 0x09
	tableMemberRef       = 0x0A
	tableCustomAttribute = 0x0C
	tableDeclSecurity    = 0x0E
	tableEvent           = 0x14
	tableProperty        = 0x17
	tableModuleRef       = 0x1A
	tableTypeSpec        = 0x1B
	tableAssembly        = 0x20
	tableAssemblyRef     = 0x23
	tableFile            = 0x26
	tableExportedType    = 0x27
	tableGenericParam    = 0x2A

	tableCount = 0x2D
)

// column kinds. A row is a list of these, and each knows its own width.
type column int

const (
	colUint16 column = iota
	colUint32
	colByte
	colString // index into #Strings
	colGUID   // index into #GUID
	colBlob   // index into #Blob

	// colTable is a simple index into one table; the table number is carried alongside.
	colTable

	// colCoded is an index into one of several tables, tagged in its low bits.
	colCoded
)

// cell is one column: its kind, plus what it points at.
type cell struct {
	kind column

	// table is the target for colTable.
	table int

	// coded is the target set for colCoded.
	coded []int
}

func u16() cell           { return cell{kind: colUint16} }
func u32() cell           { return cell{kind: colUint32} }
func b() cell             { return cell{kind: colByte} }
func str() cell           { return cell{kind: colString} }
func guid() cell          { return cell{kind: colGUID} }
func blob() cell          { return cell{kind: colBlob} }
func idx(table int) cell  { return cell{kind: colTable, table: table} }
func coded(t ...int) cell { return cell{kind: colCoded, coded: t} }

// The coded-index target sets, in tag order. A -1 is a tag value the spec leaves unused; it still
// takes up a tag, so it must keep its place.
var (
	typeDefOrRef       = []int{tableTypeDef, tableTypeRef, tableTypeSpec}
	hasConstant        = []int{tableField, tableParam, tableProperty}
	hasCustomAttribute = []int{
		tableMethodDef, tableField, tableTypeRef, tableTypeDef, tableParam, tableInterfaceImpl,
		tableMemberRef, tableModule, tableDeclSecurity, tableProperty, tableEvent, 0x11,
		tableModuleRef, tableTypeSpec, tableAssembly, tableAssemblyRef, tableFile, tableExportedType,
		0x28, tableGenericParam, 0x2C, 0x2B,
	}
	hasFieldMarshal     = []int{tableField, tableParam}
	hasDeclSecurity     = []int{tableTypeDef, tableMethodDef, tableAssembly}
	memberRefParent     = []int{tableTypeDef, tableTypeRef, tableModuleRef, tableMethodDef, tableTypeSpec}
	hasSemantics        = []int{tableEvent, tableProperty}
	methodDefOrRef      = []int{tableMethodDef, tableMemberRef}
	memberForwarded     = []int{tableField, tableMethodDef}
	implementation      = []int{tableFile, tableAssemblyRef, tableExportedType}
	customAttributeType = []int{-1, -1, tableMethodDef, tableMemberRef, -1}
	resolutionScope     = []int{tableModule, tableModuleRef, tableAssemblyRef, tableTypeRef}
	typeOrMethodDef     = []int{tableTypeDef, tableMethodDef}
)

// schema is every table's row shape, indexed by table number.
var schema = [tableCount][]cell{
	tableModule:    {u16(), str(), guid(), guid(), guid()},
	tableTypeRef:   {coded(resolutionScope...), str(), str()},
	tableTypeDef:   {u32(), str(), str(), coded(typeDefOrRef...), idx(tableField), idx(tableMethodDef)},
	0x03:           {idx(tableField)}, // FieldPtr
	tableField:     {u16(), str(), blob()},
	0x05:           {idx(tableMethodDef)}, // MethodPtr
	tableMethodDef: {u32(), u16(), u16(), str(), blob(), idx(tableParam)},
	0x07:           {idx(tableParam)}, // ParamPtr
	tableParam:     {u16(), u16(), str()},

	tableInterfaceImpl:   {idx(tableTypeDef), coded(typeDefOrRef...)},
	tableMemberRef:       {coded(memberRefParent...), str(), blob()},
	0x0B:                 {b(), b(), coded(hasConstant...), blob()}, // Constant
	tableCustomAttribute: {coded(hasCustomAttribute...), coded(customAttributeType...), blob()},
	0x0D:                 {coded(hasFieldMarshal...), blob()}, // FieldMarshal
	tableDeclSecurity:    {u16(), coded(hasDeclSecurity...), blob()},
	0x0F:                 {u16(), u32(), idx(tableTypeDef)},    // ClassLayout
	0x10:                 {u32(), idx(tableField)},             // FieldLayout
	0x11:                 {blob()},                             // StandAloneSig
	0x12:                 {idx(tableTypeDef), idx(tableEvent)}, // EventMap
	0x13:                 {idx(tableEvent)},                    // EventPtr
	tableEvent:           {u16(), str(), coded(typeDefOrRef...)},
	0x15:                 {idx(tableTypeDef), idx(tableProperty)}, // PropertyMap
	0x16:                 {idx(tableProperty)},                    // PropertyPtr
	tableProperty:        {u16(), str(), blob()},
	0x18:                 {u16(), idx(tableMethodDef), coded(hasSemantics...)},                    // MethodSemantics
	0x19:                 {idx(tableTypeDef), coded(methodDefOrRef...), coded(methodDefOrRef...)}, // MethodImpl
	tableModuleRef:       {str()},
	tableTypeSpec:        {blob()},
	0x1C:                 {u16(), coded(memberForwarded...), str(), idx(tableModuleRef)}, // ImplMap
	0x1D:                 {u32(), idx(tableField)},                                       // FieldRVA
	0x1E:                 {u32(), u32()},                                                 // EncLog
	0x1F:                 {u32()},                                                        // EncMap

	tableAssembly:    {u32(), u16(), u16(), u16(), u16(), u32(), blob(), str(), str()},
	0x21:             {u32()},               // AssemblyProcessor
	0x22:             {u32(), u32(), u32()}, // AssemblyOS
	tableAssemblyRef: {u16(), u16(), u16(), u16(), u32(), blob(), str(), str(), blob()},
	0x24:             {u32(), idx(tableAssemblyRef)},               // AssemblyRefProcessor
	0x25:             {u32(), u32(), u32(), idx(tableAssemblyRef)}, // AssemblyRefOS

	tableFile:         {u32(), str(), blob()},
	tableExportedType: {u32(), u32(), str(), str(), coded(implementation...)},
	0x28:              {u32(), u32(), str(), coded(implementation...)}, // ManifestResource
	0x29:              {idx(tableTypeDef), idx(tableTypeDef)},          // NestedClass
	tableGenericParam: {u16(), u16(), coded(typeOrMethodDef...), str()},
	0x2B:              {coded(methodDefOrRef...), blob()},               // MethodSpec
	0x2C:              {idx(tableGenericParam), coded(typeDefOrRef...)}, // GenericParamConstraint
}
