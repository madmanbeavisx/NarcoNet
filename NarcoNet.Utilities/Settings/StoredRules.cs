using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NarcoNet.Utilities.Settings;

/// <summary>
///     The rules of every server and player on this PC, and which address leads to which server. Written
///     after a sync and read before the mods load. The standalone client writes the same file.
/// </summary>
public sealed class StoredRules
{
    public const string FileName = "Settings.json";

    private const int CurrentFormat = 1;

    private readonly Dictionary<string, string> _addresses = [];
    private readonly Dictionary<string, Dictionary<string, SettingRules>> _servers = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="path">Path to the stored Settings.json file.</param>
    /// <param name="log">Receives warnings if the file cannot be read.</param>
    /// <param name="readable">False for a damaged file, or one that is in use. The rules are then empty.</param>
    public static StoredRules Load(string path, Action<string> log, out bool readable)
    {
        readable = true;
        var stored = new StoredRules();
        if (!File.Exists(path))
        {
            return stored;
        }

        try
        {
            JsonObject root = JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? throw new JsonException("It is no object.");
            if (root["format"] is not JsonValue format || !format.TryGetValue(out int number) || number != CurrentFormat)
            {
                throw new JsonException("It is made for another version.");
            }

            stored.Take(root);
            return stored;
        }
        catch (Exception e)
        {
            log($"NarcoNet: could not read the stored settings rules: {e.Message}");
            readable = false;
            return new StoredRules();
        }
    }

    public bool Save(string path, Action<string> log)
    {
        var servers = new JsonObject();
        foreach ((string server, Dictionary<string, SettingRules> players) in _servers)
        {
            var written = new JsonObject();
            foreach ((string player, SettingRules rules) in players)
            {
                written[player] = JsonNode.Parse(rules.Write());
            }

            servers[server] = written;
        }

        var addresses = new JsonObject();
        foreach ((string address, string server) in _addresses)
        {
            addresses[address] = server;
        }

        var root = new JsonObject { ["format"] = CurrentFormat, ["addresses"] = addresses, ["servers"] = servers };
        try
        {
            RuleApplier.Replace(path, Encoding.UTF8.GetBytes(root.ToJsonString()));
            return true;
        }
        catch (Exception e)
        {
            log($"NarcoNet: could not store the settings rules: {e.Message}");
            return false;
        }
    }

    public string? ServerAt(string address) => _addresses.GetValueOrDefault(LaunchArguments.Normalize(address));

    public void SetAddress(string address, string server) => _addresses[LaunchArguments.Normalize(address)] = server;

    public SettingRules? Of(string server, string player) => _servers.GetValueOrDefault(server)?.GetValueOrDefault(player);

    public void Set(string server, string player, SettingRules rules)
    {
        if (!_servers.TryGetValue(server, out Dictionary<string, SettingRules>? players))
        {
            _servers[server] = players = new Dictionary<string, SettingRules>(StringComparer.OrdinalIgnoreCase);
        }

        players[player] = rules;
    }

    /// <summary>Takes over what is whole. One damaged entry must not cost the others.</summary>
    private void Take(JsonObject root)
    {
        foreach ((string address, JsonNode? server) in root["addresses"] as JsonObject ?? [])
        {
            if (server is JsonValue value && value.TryGetValue(out string? id))
            {
                SetAddress(address, id);
            }
        }

        foreach ((string server, JsonNode? players) in root["servers"] as JsonObject ?? [])
        {
            foreach ((string player, JsonNode? rules) in players as JsonObject ?? [])
            {
                if (rules is not null && SettingRules.Read(rules.ToJsonString()) is { } read)
                {
                    Set(server, player, read);
                }
            }
        }
    }
}
