using System.Security.Cryptography;
using System.Text;

using Microsoft.Extensions.Logging;

using NarcoNet.Server.Utilities;
using NarcoNet.Utilities;

using SPTarkov.DI.Annotations;

namespace NarcoNet.Server.Services;

/// <summary>
///     An ID that tells this server from any other a player syncs with.
///
///     A client notes per server what it was given once. The address will not do as a name for
///     that: it changes with the network, and two servers can take turns on one address.
/// </summary>
[Injectable(InjectionType.Singleton)]
public class ServerIdentity
{
    public const string FileName = "server-id.txt";

    private readonly Lazy<string> _id;

    public ServerIdentity(ILogger<ServerIdentity> logger, ServerPathService paths)
    {
        _id = new Lazy<string>(() => ReadOrCreate(logger, paths.ModFolder));
    }

    public string Id => _id.Value;

    private static string ReadOrCreate(ILogger logger, string modFolder)
    {
        string file = Path.Combine(modFolder, NarcoNetConstants.ServerDataDirectoryName, FileName);

        try
        {
            if (File.Exists(file) && Guid.TryParse(File.ReadAllText(file).Trim(), out Guid stored))
            {
                return stored.ToString();
            }

            var created = Guid.NewGuid().ToString();
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, created);
            CreatedFileAccess.Apply(file, logger);

            return created;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // A new ID per start would make every start hand out the first-time files again, over
            // what players made of them. One derived from the folder stays the same.
            logger.LogWarning(
                "NarcoNet: could not store this server's ID in '{File}' ({Reason}). Using one made from the folder's "
                + "path, which changes if the server is moved.", file, e.Message);

            return new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(modFolder))[..16]).ToString();
        }
    }
}
