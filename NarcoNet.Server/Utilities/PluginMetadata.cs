using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace NarcoNet.Server.Utilities;

/// <summary>What a plugin says about itself, as the game will read it.</summary>
internal sealed record PluginIdentity(string Guid, string Name, string Version);

/// <summary>What an assembly says about itself, for the mods that declare no plugin attribute.</summary>
internal sealed record AssemblyIdentity(string Name, string Version);

/// <summary>
///     Reads the <c>[BepInPlugin]</c> a client plugin declares, which carries the name and version a
///     player recognises — "Enemy Shaders 1.4.0", not the file name and not AssemblyVersion, which is
///     a boilerplate 1.0.0.0 in most mods. It can also legitimately disagree with the folder name,
///     which is the whole reason for reading it.
///
///     Read from the file's metadata rather than by loading it. Loading a plugin would run its module
///     initialiser and hold the file open, and a reflection-only load would need every Unity and
///     BepInEx assembly it references, which a server does not have. Reading the attribute blob
///     needs neither.
///
///     Nothing here throws for a caller to handle: a file that is not a managed assembly, or is
///     truncated, or was written by a compiler doing something unexpected, is simply a plugin with no
///     version to report.
/// </summary>
internal static class PluginMetadata
{
    private const string AttributeName = "BepInPlugin";

    /// <summary>The interface SPT looks for to decide a folder holds a server mod.</summary>
    private const string ServerModInterface = "IModMetadata";

    /// <summary>The prolog every custom attribute blob starts with.</summary>
    private const ushort BlobProlog = 1;

    public static PluginIdentity? Read(string assemblyPath)
    {
        try
        {
            // Shared: another process may well have this file open, and on Windows the game does.
            using FileStream file = new(assemblyPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using PEReader pe = new(file);

            if (!pe.HasMetadata)
            {
                // A native DLL. BepInEx has those too, and they are not plugins.
                return null;
            }

            MetadataReader metadata = pe.GetMetadataReader();

            foreach (TypeDefinitionHandle handle in metadata.TypeDefinitions)
            {
                PluginIdentity? found = FindOn(metadata, metadata.GetTypeDefinition(handle).GetCustomAttributes());
                if (found != null)
                {
                    return found;
                }
            }

            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or BadImageFormatException
                                     or InvalidOperationException or ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    /// <summary>
    ///     What a server mod says about itself.
    ///
    ///     SPT server mods have been .NET assemblies since 4.0 — there is no package.json to read and
    ///     no attribute of their own to find, so what is left is what the compiler wrote down from the
    ///     project file. Every mod built by the normal route has it.
    /// </summary>
    public static AssemblyIdentity? ReadAssembly(string assemblyPath)
    {
        try
        {
            using FileStream file = new(assemblyPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using PEReader pe = new(file);

            if (!pe.HasMetadata)
            {
                return null;
            }

            MetadataReader metadata = pe.GetMetadataReader();
            AssemblyDefinition assembly = metadata.GetAssemblyDefinition();

            var attributes = new Dictionary<string, string>(StringComparer.Ordinal);

            foreach (CustomAttributeHandle handle in assembly.GetCustomAttributes())
            {
                CustomAttribute attribute = metadata.GetCustomAttribute(handle);
                string? name = AttributeNameOf(metadata, attribute);

                if (name != null && !attributes.ContainsKey(name) && SingleString(metadata, attribute) is { } value)
                {
                    attributes[name] = value;
                }
            }

            // The informational version is the one an author writes and a player quotes; the file
            // version is the same number padded to four parts. The assembly version is the last
            // resort, being the one most often left at a default.
            string? version = First(attributes, "AssemblyInformationalVersionAttribute", "AssemblyFileVersionAttribute")
                              ?? assembly.Version.ToString();

            string name2 = First(attributes, "AssemblyProductAttribute", "AssemblyTitleAttribute")
                           ?? metadata.GetString(assembly.Name);

            return new AssemblyIdentity(name2, Release(version));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or BadImageFormatException
                                     or InvalidOperationException or ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    /// <summary>
    ///     Whether this assembly is a server mod rather than something a server mod ships beside
    ///     itself.
    ///
    ///     A mod folder holds the mod and every library it vendors, all as top-level DLLs, and nothing
    ///     in the layout separates the two — NarcoNet's own folder holds YamlDotNet and SharpCompress,
    ///     which would otherwise be as good an answer as NarcoNet. SPT tells them apart by the type
    ///     implementing <c>IModMetadata</c>, and so does this. The values on that type are set in the
    ///     constructor rather than in an attribute, so they cannot be read this way — but which
    ///     assembly declares it can, and that is the one worth asking.
    /// </summary>
    public static bool DeclaresModMetadata(string assemblyPath)
    {
        try
        {
            using FileStream file = new(assemblyPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using PEReader pe = new(file);

            if (!pe.HasMetadata)
            {
                return false;
            }

            MetadataReader metadata = pe.GetMetadataReader();

            foreach (TypeDefinitionHandle handle in metadata.TypeDefinitions)
            {
                foreach (InterfaceImplementationHandle implemented in metadata.GetTypeDefinition(handle).GetInterfaceImplementations())
                {
                    EntityHandle face = metadata.GetInterfaceImplementation(implemented).Interface;

                    // By name, as with the plugin attribute: SPT's own assembly is not here to
                    // compare against, and nothing else is called this.
                    if (TypeNameOf(metadata, face) == ServerModInterface)
                    {
                        return true;
                    }
                }
            }

            return false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or BadImageFormatException
                                     or InvalidOperationException or ArgumentOutOfRangeException)
        {
            return false;
        }
    }

    private static string? TypeNameOf(MetadataReader metadata, EntityHandle handle) => handle.Kind switch
    {
        HandleKind.TypeReference => metadata.GetString(metadata.GetTypeReference((TypeReferenceHandle)handle).Name),
        HandleKind.TypeDefinition => metadata.GetString(metadata.GetTypeDefinition((TypeDefinitionHandle)handle).Name),
        _ => null,
    };

    private static string? First(Dictionary<string, string> attributes, params string[] names)
    {
        foreach (string name in names)
        {
            if (attributes.TryGetValue(name, out string? value) && !string.IsNullOrWhiteSpace(value))
            {
                return value;
            }
        }

        return null;
    }

    /// <summary>
    ///     "1.0.4+f27d58af…" is one version, not two. The build metadata after the plus is the commit
    ///     it came from, which nobody compares and which makes every version look different.
    /// </summary>
    private static string Release(string version)
    {
        int plus = version.IndexOf('+');

        return plus < 0 ? version : version[..plus];
    }

    /// <summary>The value of an attribute taking exactly one string, or nothing.</summary>
    private static string? SingleString(MetadataReader metadata, CustomAttribute attribute)
    {
        try
        {
            BlobReader blob = metadata.GetBlobReader(attribute.Value);

            if (blob.Length < sizeof(ushort) || blob.ReadUInt16() != BlobProlog)
            {
                return null;
            }

            return blob.ReadSerializedString();
        }
        catch (Exception e) when (e is BadImageFormatException or ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    private static PluginIdentity? FindOn(MetadataReader metadata, CustomAttributeHandleCollection attributes)
    {
        foreach (CustomAttributeHandle handle in attributes)
        {
            CustomAttribute attribute = metadata.GetCustomAttribute(handle);

            // Matched on the type name alone. The attribute's assembly is BepInEx's, which is not
            // here to compare against, and no other attribute is called this.
            if (AttributeNameOf(metadata, attribute) != AttributeName)
            {
                continue;
            }

            PluginIdentity? identity = Decode(metadata, attribute);
            if (identity != null)
            {
                return identity;
            }
        }

        return null;
    }

    /// <summary>
    ///     Three strings after the prolog: guid, name, version. A blob shorter than that belongs to a
    ///     different constructor than the one this understands, so it is passed over rather than
    ///     guessed at.
    /// </summary>
    private static PluginIdentity? Decode(MetadataReader metadata, CustomAttribute attribute)
    {
        try
        {
            BlobReader blob = metadata.GetBlobReader(attribute.Value);

            if (blob.Length < sizeof(ushort) || blob.ReadUInt16() != BlobProlog)
            {
                return null;
            }

            string? guid = blob.ReadSerializedString();
            string? name = blob.ReadSerializedString();
            string? version = blob.ReadSerializedString();

            if (string.IsNullOrEmpty(version))
            {
                return null;
            }

            return new PluginIdentity(
                guid ?? string.Empty,
                string.IsNullOrEmpty(name) ? guid ?? string.Empty : name,
                version);
        }
        catch (Exception e) when (e is BadImageFormatException or ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    private static string? AttributeNameOf(MetadataReader metadata, CustomAttribute attribute)
    {
        switch (attribute.Constructor.Kind)
        {
            case HandleKind.MemberReference:
                MemberReference reference = metadata.GetMemberReference((MemberReferenceHandle)attribute.Constructor);

                return reference.Parent.Kind == HandleKind.TypeReference
                    ? metadata.GetString(metadata.GetTypeReference((TypeReferenceHandle)reference.Parent).Name)
                    : null;

            case HandleKind.MethodDefinition:
                MethodDefinition method = metadata.GetMethodDefinition((MethodDefinitionHandle)attribute.Constructor);

                return metadata.GetString(metadata.GetTypeDefinition(method.GetDeclaringType()).Name);

            default:
                return null;
        }
    }
}
