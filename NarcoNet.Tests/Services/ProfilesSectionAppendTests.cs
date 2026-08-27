using Microsoft.Extensions.Logging.Abstractions;

using NarcoNet.Server.Models;
using NarcoNet.Server.Services;

namespace NarcoNet.Tests.Services;

/// <summary>
///     A config written before profiles existed gets the profiles section appended, so the headless
///     protection reaches servers that already exist rather than only brand new ones. Appended as
///     text, because a YAML round-trip would erase every comment in the file — and in this config the
///     comments are the documentation.
/// </summary>
public class ProfilesSectionAppendTests : IDisposable
{
    private readonly ConfigService _configService = new(NullLogger<ConfigService>.Instance, TestPaths.FromCurrentDirectory());
    private readonly string _dir = Directory.CreateTempSubdirectory("narconet-append").FullName;

    private string ConfigPath => Path.Combine(_dir, "config.yaml");

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { /* best effort */ }
        GC.SuppressFinalize(this);
    }

    private const string PreProfilesConfig = """
                                             # My carefully explained config
                                             syncPaths:
                                               - BepInEx/plugins   # inline note worth keeping
                                             exclusions:
                                               # this comment must survive
                                               - BepInEx/plugins/spt
                                             """;

    private async Task<NarcoNetConfig> LoadAsync(string content)
    {
        TestMigrations.AlreadyApplied(_dir);
        await File.WriteAllTextAsync(ConfigPath, content);
        return await _configService.LoadConfigAsync(_dir);
    }

    [Fact]
    public async Task A_Config_Without_Profiles_Gets_The_Section_Appended()
    {
        NarcoNetConfig config = await LoadAsync(PreProfilesConfig);

        Assert.True(config.Profiles.ContainsKey("headless"));
        Assert.Contains("profiles:", await File.ReadAllTextAsync(ConfigPath), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Existing_Content_And_Comments_Are_Preserved_Verbatim()
    {
        // The whole reason for appending text instead of rewriting a YAML tree.
        await LoadAsync(PreProfilesConfig);

        string after = await File.ReadAllTextAsync(ConfigPath);
        Assert.StartsWith(PreProfilesConfig, after, StringComparison.Ordinal);
        Assert.Contains("# My carefully explained config", after, StringComparison.Ordinal);
        Assert.Contains("# inline note worth keeping", after, StringComparison.Ordinal);
        Assert.Contains("# this comment must survive", after, StringComparison.Ordinal);
    }

    private string[] Backups() => Directory.GetFiles(_dir, "config.yaml.*.bak");

    [Fact]
    public async Task The_Previous_File_Is_Kept_As_A_Timestamped_Backup()
    {
        await LoadAsync(PreProfilesConfig);

        string backup = Assert.Single(Backups());
        Assert.Equal(PreProfilesConfig, await File.ReadAllTextAsync(backup));
    }

    [Fact]
    public async Task Every_Backup_Is_Kept_Rather_Than_Overwritten()
    {
        // An admin who removes the section again gets a second file, not a replaced one, so no
        // earlier version of their config is ever lost.
        await LoadAsync(PreProfilesConfig);
        string edited = PreProfilesConfig + "\n# a later edit\n";
        await LoadAsync(edited);

        string[] backups = Backups();
        Assert.Equal(2, backups.Length);

        var contents = new List<string>();
        foreach (string b in backups) contents.Add(await File.ReadAllTextAsync(b));
        Assert.Contains(PreProfilesConfig, contents);
        Assert.Contains(edited, contents);
    }

    [Fact]
    public async Task An_Empty_Profiles_Key_Is_A_Permanent_Opt_Out()
    {
        // The key exists, so there is nothing to add — and it stays that way on every later start.
        // This is about not rewriting a file the admin has already shaped; it is not a way to
        // configure anything. A Fika headless refuses to sync against a server in this state.
        string optedOut = PreProfilesConfig + "\nprofiles:\n";

        NarcoNetConfig config = await LoadAsync(optedOut);

        Assert.Empty(config.Profiles);
        Assert.Equal(optedOut, await File.ReadAllTextAsync(ConfigPath));
        Assert.Empty(Backups());
    }

    [Fact]
    public async Task A_Config_That_Already_Has_Profiles_Is_Untouched()
    {
        string withProfiles = PreProfilesConfig + """

                                                  profiles:
                                                    myown:
                                                      exclusions:
                                                        add:
                                                          - BepInEx/plugins/Whatever
                                                  """;

        NarcoNetConfig config = await LoadAsync(withProfiles);

        // The admin's profile survives, and no 'headless' is injected alongside it.
        Assert.True(config.Profiles.ContainsKey("myown"));
        Assert.False(config.Profiles.ContainsKey("headless"));
        Assert.Equal(withProfiles, await File.ReadAllTextAsync(ConfigPath));
    }

    [Fact]
    public async Task Appending_Happens_Only_Once()
    {
        await LoadAsync(PreProfilesConfig);
        string afterFirst = await File.ReadAllTextAsync(ConfigPath);

        await _configService.LoadConfigAsync(_dir);

        Assert.Equal(afterFirst, await File.ReadAllTextAsync(ConfigPath));
    }

    [Fact]
    public async Task The_Appended_Section_Parses_To_The_Same_Profile_As_The_Template()
    {
        NarcoNetConfig appended = await LoadAsync(PreProfilesConfig);

        (_, _, Dictionary<string, ProfileOverride> fromTemplate) =
            _configService.LoadYamlConfig(ConfigService.DefaultYamlConfig);

        Assert.Equal(fromTemplate["headless"].ExclusionsToAdd, appended.Profiles["headless"].ExclusionsToAdd);
    }

    [Fact]
    public async Task A_Json_Config_Is_Never_Rewritten()
    {
        // Profiles are YAML-only; a JSON config must not be touched.
        string jsonPath = Path.Combine(_dir, "config.json");
        const string json = """{"syncPaths":["BepInEx/plugins"],"exclusions":[]}""";
        await File.WriteAllTextAsync(jsonPath, json);

        await _configService.LoadConfigAsync(_dir);

        Assert.Equal(json, await File.ReadAllTextAsync(jsonPath));
        Assert.Empty(Directory.GetFiles(_dir, "*.bak"));
    }
}
