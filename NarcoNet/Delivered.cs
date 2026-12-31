using System.Text.Json;
using System.Text.Json.Serialization;

namespace NarcoNet;

/// <summary>
///     What each server has given this player: which first-time files, in which round, and which
///     files came through a group.
///
///     Apart per server, because one game folder can be used with two servers, and what the one
///     gave says nothing about the other. Shared with the standalone client, which reads and writes
///     the same file.
/// </summary>
public sealed class Delivered
{
    [JsonPropertyName("servers")]
    public Dictionary<string, ServerRecord> Servers { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public sealed class ServerRecord
    {
        /// <summary>First-time file to the round the player was given.</summary>
        [JsonPropertyName("once")]
        public Dictionary<string, int> Once { get; set; } = new(StringComparer.OrdinalIgnoreCase);

        [JsonPropertyName("group")]
        public List<string> Group { get; set; } = [];

        /// <summary>
        ///     The server's exclusions when it last knew who was playing. Null if it never did.
        /// </summary>
        [JsonPropertyName("exclusions")]
        public List<string>? Exclusions { get; set; }
    }

    /// <summary>The round of a first-time file the player was given, or zero for none.</summary>
    public int RoundOf(string server, string file) =>
        Servers.TryGetValue(server, out ServerRecord? record) ? record.Once.GetValueOrDefault(file) : 0;

    public void SetRound(string server, string file, int round) => For(server).Once[file] = round;

    public IReadOnlyList<string> GroupFiles(string server) =>
        Servers.TryGetValue(server, out ServerRecord? record) ? record.Group : [];

    public void SetGroupFiles(string server, IEnumerable<string> files) =>
        For(server).Group =
            [.. files.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(file => file, StringComparer.OrdinalIgnoreCase)];

    /// <summary>Every file that any server gave the player once.</summary>
    public IEnumerable<string> OnceFilesOfAnyServer() => Servers.Values.SelectMany(record => record.Once.Keys);

    /// <summary>The server's exclusions when it last knew who was playing, or null if it never did.</summary>
    public IReadOnlyList<string>? ExclusionsOf(string server) =>
        Servers.TryGetValue(server, out ServerRecord? record) ? record.Exclusions : null;

    public void SetExclusions(string server, IEnumerable<string> exclusions) =>
        For(server).Exclusions = [.. exclusions];

    private ServerRecord For(string server)
    {
        if (!Servers.TryGetValue(server, out ServerRecord? record))
        {
            Servers[server] = record = new ServerRecord();
        }

        return record;
    }

    /// <summary>
    ///     Read the record. <paramref name="readable"/> is false only for a damaged one, which is
    ///     not the same as none: an empty record would hand out every first-time file again.
    /// </summary>
    public static Delivered Load(string path, Action<string> report, out bool readable)
    {
        readable = true;

        if (!File.Exists(path))
        {
            return new Delivered();
        }

        try
        {
            Delivered loaded = Json.Deserialize<Delivered>(File.ReadAllText(path));

            if (loaded.Servers is null || loaded.Servers.Values.Any(server => server?.Once is null || server.Group is null))
            {
                throw new JsonException("Parts of it are missing.");
            }

            // The deserialiser does not keep the comparers these are declared with. Copied one by one,
            // since a hand-edited file may hold two spellings of one path.
            var record = new Delivered();
            foreach ((string server, ServerRecord read) in loaded.Servers)
            {
                foreach ((string file, int round) in read.Once)
                {
                    record.SetRound(server, file, Math.Max(round, record.RoundOf(server, file)));
                }

                record.SetGroupFiles(server, [.. record.GroupFiles(server), .. read.Group]);

                if (read.Exclusions != null)
                {
                    record.SetExclusions(server, read.Exclusions);
                }
            }

            return record;
        }
        catch (Exception e)
        {
            report($"NarcoNet: could not read '{path}' ({e.Message}). Files you were given once are left as they are.");
            readable = false;

            return new Delivered();
        }
    }

    /// <summary>
    ///     Write the record beside the old one and swap them, so a game that is closed at the wrong
    ///     moment leaves one of the two and never half a file.
    /// </summary>
    public static void Save(string path, Delivered record, Action<string> report)
    {
        string temporary = path + ".tmp";

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            File.WriteAllText(temporary, Json.Serialize(record));
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception e)
        {
            report($"NarcoNet: could not record what the server gave you ({e.Message}). "
                   + "It may offer files again that you already had.");
        }
    }
}
