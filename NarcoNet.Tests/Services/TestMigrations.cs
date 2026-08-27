using NarcoNet.Server.Services;
using NarcoNet.Utilities;

namespace NarcoNet.Tests.Services;

/// <summary>
///     A server that has already been through the one-shot config migrations, which is what every
///     server looks like from its second start onwards.
///
///     Tests about something else in the config say so, rather than also asserting on whichever
///     migrations happen to exist — that coupling is what made adding one break five of them.
/// </summary>
internal static class TestMigrations
{
    public static void AlreadyApplied(string modPath)
    {
        string dataDir = Path.Combine(modPath, NarcoNetConstants.ServerDataDirectoryName);
        Directory.CreateDirectory(dataDir);

        File.WriteAllText(
            Path.Combine(dataDir, ConfigService.AppliedMigrationsFileName),
            $"""["{ConfigService.ManagedAssembliesMigration}"]""");
    }
}
