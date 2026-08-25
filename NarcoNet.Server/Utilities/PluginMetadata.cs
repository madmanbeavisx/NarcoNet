using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace NarcoNet.Server.Utilities;

/// <summary>What a plugin says about itself, as the game will read it.</summary>
internal sealed record PluginIdentity(string Guid, string Name, string Version);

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
