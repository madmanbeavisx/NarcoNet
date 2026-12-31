using NarcoNet.Server.Models;

using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Servers;

namespace NarcoNet.Server.Services;

/// <summary>Whether this server has a player with a given SPT profile ID.</summary>
public interface IPlayerDirectory
{
    bool Exists(string sessionId);
}

/// <summary>SPT's own profiles.</summary>
[Injectable(InjectionType.Singleton)]
public class SptPlayerDirectory(SaveServer saves) : IPlayerDirectory
{
    public bool Exists(string sessionId) =>
        MongoId.IsValidMongoId(sessionId) && saves.ProfileExists(new MongoId(sessionId));
}

/// <param name="Group">The player's group, or null for a player without one.</param>
/// <param name="Known">
///     False when the server cannot say who is asking. Clients then keep what a group gave them,
///     because "no longer an admin" and "not signed in" would otherwise look the same.
/// </param>
public readonly record struct PlayerIdentity(string? Group, bool Known);

/// <summary>Decides which group a player is in.</summary>
[Injectable(InjectionType.Singleton)]
public class PlayerGroups(IPlayerDirectory players, FikaAdminList admins)
{
    public PlayerIdentity Identify(string sessionId, NarcoNetConfig config)
    {
        if (sessionId.Length == 0 || !players.Exists(sessionId))
        {
            return new PlayerIdentity(null, false);
        }

        var known = true;

        foreach (string name in config.ProfileOrder)
        {
            ProfileOverride profile = config.Profiles[name];

            // Not known if an earlier group could not be ruled out: the player may belong there, and
            // would otherwise be told to give up what it gave them.
            if (profile.Members.Contains(sessionId, StringComparer.OrdinalIgnoreCase))
            {
                return new PlayerIdentity(name, known);
            }

            if (!profile.FikaAdmins)
            {
                continue;
            }

            IReadOnlySet<string>? current = admins.Current();
            if (current is null)
            {
                known = false;
            }
            else if (current.Contains(sessionId))
            {
                return new PlayerIdentity(name, true);
            }
        }

        return new PlayerIdentity(null, known);
    }
}
