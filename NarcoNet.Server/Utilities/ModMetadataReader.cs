using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace NarcoNet.Server.Utilities;

/// <summary>What a server mod declares about itself, as SPT reads it.</summary>
internal sealed record DeclaredMod(string? Guid, string? Name, string? Version, string? SptVersion);

/// <summary>
///     Reads the <c>IModMetadata</c> a server mod declares.
///
///     This is the only version that matters: SPT loads the type and reads its properties, so it is
///     what the server logs, what a mod page advertises, and what a player quotes. The assembly's own
///     version is something else entirely and usually nobody's — a mod whose project file never sets
///     one builds as 0.0.1 while declaring 1.8.0 here.
///
///     The values are property initialisers, so they live in the constructor's IL rather than in an
///     attribute. Where the author wrote a literal or a const the compiler put a string in the
///     instruction stream and it can be read without loading anything. Where they wrote anything
///     else — a static field, a value computed at startup — there is nothing to read, and this says
///     so by returning nothing for it. It never falls back to the assembly version: a number that
///     disagrees with what SPT reports is worse than no number.
/// </summary>
internal static class ModMetadataReader
{
    /// <summary>The interface SPT looks for. Matched by name, as SPT's own loader does.</summary>
    private const string Interface = "IModMetadata";

    /// <summary>
    ///     The type the version is. <c>IModMetadata.Version</c> is a
    ///     <c>SemanticVersioning.Version</c>, and constructing one out of a literal is the whole of
    ///     what this is looking for — the same shape builds <c>SptVersion</c> out of a
    ///     <c>SemanticVersioning.Range</c>, which is a different question.
    /// </summary>
    private const string VersionType = "Version";

    private const string VersionNamespace = "SemanticVersioning";

    public static DeclaredMod? Read(string assemblyPath)
    {
        try
        {
            using FileStream file = new(assemblyPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

            return Read(new PEReader(file));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or BadImageFormatException
                                     or InvalidOperationException or ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    /// <summary>The same, for an assembly still inside an archive and never written to disk.</summary>
    public static DeclaredMod? Read(byte[] assembly)
    {
        try
        {
            return Read(new PEReader(System.Collections.Immutable.ImmutableArray.Create(assembly)));
        }
        catch (Exception e) when (e is BadImageFormatException or InvalidOperationException or ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    private static DeclaredMod? Read(PEReader pe)
    {
        try
        {
            using (pe)

            {
                if (!pe.HasMetadata)
                {
                    return null;
                }

                MetadataReader metadata = pe.GetMetadataReader();

                foreach (TypeDefinitionHandle handle in metadata.TypeDefinitions)
                {
                    TypeDefinition type = metadata.GetTypeDefinition(handle);
                    if (!Declares(metadata, type))
                    {
                        continue;
                    }

                    return ReadFrom(pe, metadata, type);
                }

                return null;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or BadImageFormatException
                                     or InvalidOperationException or ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    private static bool Declares(MetadataReader metadata, TypeDefinition type)
    {
        foreach (InterfaceImplementationHandle handle in type.GetInterfaceImplementations())
        {
            if (NameOf(metadata, metadata.GetInterfaceImplementation(handle).Interface) == Interface)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    ///     Every constructor, because a record has two: the one carrying the initialisers and a copy
    ///     constructor that only moves fields about. The second yields nothing and costs a pass.
    /// </summary>
    private static DeclaredMod? ReadFrom(PEReader pe, MetadataReader metadata, TypeDefinition type)
    {
        string? guid = null;
        string? name = null;
        string? version = null;
        string? sptVersion = null;

        foreach (MethodDefinitionHandle handle in type.GetMethods())
        {
            MethodDefinition method = metadata.GetMethodDefinition(handle);

            if (metadata.GetString(method.Name) != ".ctor" || method.RelativeVirtualAddress == 0)
            {
                continue;
            }

            foreach ((string property, string value) in Assignments(pe, metadata, method))
            {
                switch (property)
                {
                    case "ModGuid":
                        guid ??= value;
                        break;
                    case "Name":
                        name ??= value;
                        break;
                    case "Version":
                        version ??= value;
                        break;

                    // A SemanticVersioning.Range — "~4.1.0" — built from a literal in the same
                    // constructor. SPT refuses to load a mod whose range its own version does not
                    // satisfy, so this is what says whether an upload would even start.
                    case "SptVersion":
                        sptVersion ??= value;
                        break;
                }
            }
        }

        return guid == null && name == null && version == null && sptVersion == null
            ? null
            : new DeclaredMod(guid, name, version, sptVersion);
    }

    /// <summary>
    ///     The string literals a constructor stores into properties, as (property, value).
    ///
    ///     One literal is held at a time and spent on the next store. That covers the two shapes a
    ///     property initialiser takes — <c>ldstr</c> straight into the backing field, and
    ///     <c>ldstr</c> through a constructor as <c>Version</c> and <c>Range</c> both do. Anything
    ///     that reaches the store by another route leaves nothing pending and yields nothing, which
    ///     is the honest answer for a version this cannot see.
    /// </summary>
    private static IEnumerable<(string Property, string Value)> Assignments(
        PEReader pe, MetadataReader metadata, MethodDefinition method)
    {
        byte[] il;

        try
        {
            il = pe.GetMethodBody(method.RelativeVirtualAddress).GetILBytes() ?? [];
        }
        catch (Exception e) when (e is BadImageFormatException or ArgumentOutOfRangeException or InvalidOperationException)
        {
            yield break;
        }

        string? pending = null;
        var offset = 0;

        while (offset < il.Length)
        {
            (int size, bool wide) = InstructionLength(il, offset);
            if (size <= 0)
            {
                // An opcode this does not know the width of. Guessing would read operand bytes as
                // instructions, so stop rather than report something invented.
                yield break;
            }

            int code = wide ? -1 : il[offset];
            int operand = offset + (wide ? 2 : 1);

            switch (code)
            {
                case 0x72 when operand + 4 <= il.Length: // ldstr
                    pending = UserString(metadata, BitConverter.ToInt32(il, operand));
                    break;

                case 0x7D or 0x28 or 0x6F when operand + 4 <= il.Length: // stfld, call, callvirt
                    if (pending != null
                        && Target(metadata, BitConverter.ToInt32(il, operand)) is { } property)
                    {
                        yield return (property, pending);
                        pending = null;
                    }

                    break;

                case 0x73 when operand + 4 <= il.Length: // newobj
                    // Building a SemanticVersioning.Version out of the literal is the answer itself,
                    // whatever it is then stored into. A Range is built the same way and is not.
                    if (pending != null && IsSemanticVersion(metadata, BitConverter.ToInt32(il, operand)))
                    {
                        yield return ("Version", pending);
                        pending = null;
                    }

                    break;
            }

            offset += size;
        }
    }

    /// <summary>Whether a newobj builds the semantic version the interface asks for.</summary>
    private static bool IsSemanticVersion(MetadataReader metadata, int token)
    {
        try
        {
            EntityHandle handle = MetadataTokens.EntityHandle(token);
            if (handle.Kind != HandleKind.MemberReference)
            {
                return false;
            }

            MemberReference member = metadata.GetMemberReference((MemberReferenceHandle)handle);
            if (member.Parent.Kind != HandleKind.TypeReference)
            {
                return false;
            }

            TypeReference type = metadata.GetTypeReference((TypeReferenceHandle)member.Parent);

            return metadata.GetString(type.Name) == VersionType
                   && metadata.GetString(type.Namespace) == VersionNamespace;
        }
        catch (Exception e) when (e is BadImageFormatException or ArgumentOutOfRangeException or InvalidCastException)
        {
            return false;
        }
    }

    /// <summary>The property a store targets, from a backing field or a setter.</summary>
    private static string? Target(MetadataReader metadata, int token)
    {
        string? member = MemberName(metadata, token);

        if (member == null)
        {
            return null;
        }

        // "<Version>k__BackingField", which is what an auto-property initialiser writes to.
        if (member.StartsWith('<') && member.Contains(">k__BackingField", StringComparison.Ordinal))
        {
            return member[1..member.IndexOf('>', StringComparison.Ordinal)];
        }

        return member.StartsWith("set_", StringComparison.Ordinal) ? member[4..] : null;
    }

    private static string? MemberName(MetadataReader metadata, int token)
    {
        try
        {
            EntityHandle handle = MetadataTokens.EntityHandle(token);

            return handle.Kind switch
            {
                HandleKind.FieldDefinition =>
                    metadata.GetString(metadata.GetFieldDefinition((FieldDefinitionHandle)handle).Name),
                HandleKind.MethodDefinition =>
                    metadata.GetString(metadata.GetMethodDefinition((MethodDefinitionHandle)handle).Name),
                HandleKind.MemberReference =>
                    metadata.GetString(metadata.GetMemberReference((MemberReferenceHandle)handle).Name),
                _ => null,
            };
        }
        catch (Exception e) when (e is BadImageFormatException or ArgumentOutOfRangeException or InvalidCastException)
        {
            return null;
        }
    }

    private static string? UserString(MetadataReader metadata, int token)
    {
        try
        {
            return metadata.GetUserString(MetadataTokens.UserStringHandle(token & 0xFFFFFF));
        }
        catch (Exception e) when (e is BadImageFormatException or ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    private static string? NameOf(MetadataReader metadata, EntityHandle handle) => handle.Kind switch
    {
        HandleKind.TypeReference => metadata.GetString(metadata.GetTypeReference((TypeReferenceHandle)handle).Name),
        HandleKind.TypeDefinition => metadata.GetString(metadata.GetTypeDefinition((TypeDefinitionHandle)handle).Name),
        _ => null,
    };

    /// <summary>
    ///     How many bytes one instruction takes, opcode included.
    ///
    ///     A table rather than a step of one, because most of what a constructor contains is operand
    ///     bytes: walking those as if they were opcodes finds <c>ldstr</c> instructions that are not
    ///     there and reports a version out of the middle of a token.
    /// </summary>
    private static (int Size, bool Wide) InstructionLength(byte[] il, int offset)
    {
        byte code = il[offset];

        // The 0xFE prefix introduces the two-byte opcodes. None of them are stores or literals, and
        // all take either no operand or four bytes.
        if (code == 0xFE)
        {
            if (offset + 1 >= il.Length)
            {
                return (0, true);
            }

            byte second = il[offset + 1];

            // ldarg/ldloc/starg/stloc take a two-byte variable; the rest of the ones that carry
            // anything take four.
            return second switch
            {
                >= 0x09 and <= 0x0E => (4, true),
                0x06 or 0x15 or 0x1C => (6, true),
                _ => (2, true),
            };
        }

        return (1 + OperandSize(il, offset, code), false);
    }

    private static int OperandSize(byte[] il, int offset, byte code) => code switch
    {
        // switch: a count, then that many four-byte targets.
        0x45 => SwitchSize(il, offset),

        // int64 and float64.
        0x21 or 0x23 => 8,

        // Four-byte: tokens, branch targets, int32, float32.
        0x22 or 0x20 or 0x27 or 0x28 or 0x29 or 0x38 or 0x39 or 0x3A or 0x3B or 0x3C or 0x3D or 0x3E
            or 0x3F or 0x40 or 0x41 or 0x42 or 0x43 or 0x44 or 0x6F or 0x70 or 0x71 or 0x72 or 0x73
            or 0x74 or 0x75 or 0x79 or 0x7B or 0x7C or 0x7D or 0x7E or 0x7F or 0x80 or 0x81 or 0x8C
            or 0x8D or 0x8F or 0xA3 or 0xA4 or 0xA5 or 0xC2 or 0xC6 or 0xD0 => 4,

        // Two-byte: a variable index.
        0xFE => 0,
        0x0E or 0x10 => 1,

        // One-byte: short branches, short variable indexes, small constants.
        0x0F or 0x11 or 0x12 or 0x13 or 0x1F or 0x2B or 0x2C or 0x2D or 0x2E or 0x2F or 0x30 or 0x31
            or 0x32 or 0x33 or 0x34 or 0x35 or 0x36 or 0x37 => 1,

        _ => 0,
    };

    private static int SwitchSize(byte[] il, int offset)
    {
        if (offset + 5 > il.Length)
        {
            return 0;
        }

        uint count = BitConverter.ToUInt32(il, offset + 1);

        // A count that could not fit is a malformed body, not a very large switch.
        return count > (uint)il.Length / 4 ? 0 : 4 + ((int)count * 4);
    }
}
