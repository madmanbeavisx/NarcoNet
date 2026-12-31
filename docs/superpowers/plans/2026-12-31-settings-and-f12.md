# Settings and F12 Control Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** The server owner locks single mod settings, gives others as starting values, and decides what each group sees in the F12 menu.

**Architecture:** The server reads `settings.yaml`, works out the rules for the player who asks, and answers on `/narconet/settings`. Both clients store the answer in `NarcoNet_Data`. A new BepInEx patcher writes the values into the `.cfg` files before any mod loads. The plugin applies new rules to the running game, puts locked values back, and marks settings for the F12 menu.

**Tech Stack:** C# / .NET 10 (server mod, BepInEx 6 IL2CPP plugin and patcher), YamlDotNet 16.2.1, xUnit, Go 1.27, OpenAPI with the repo's own generators.

**Spec:** `docs/superpowers/specs/2026-12-31-groups-and-settings-design.md`

**Scope:** Part 2 of 3, on top of part 1 (branch `feature/groups`, 8468458). SPT Server Manager is part 3.

## Global Constraints

- Without a `settings.yaml` everything works exactly as before. All existing tests pass unchanged, except those that pin the lowest client version or the single self-update path.
- A setting that has no rule is never sent, written or marked.
- A player's own change never causes a sync or a restart.
- `/narconet/settings` returns only the rules of the player who asks. No answer, listing or exclusion names a file or value that only another group has.
- Nothing here may keep the game from starting. Each step catches its own errors, logs one line and goes on. Damaged rules change nothing.
- The patcher uses BepInEx only: no game types, no UnityEngine, and no other DLL of NarcoNet, since those load later.
- Version 2.2.0 and `MinimumCompatibleClient` 2.2.0, in C# and in `NarcoNetGo/internal/runner/compat.go`.
- Branch `feature/settings` from `feature/groups`. Never push `spt5` to GitLab. No push without the user's word. Commits as MadManBeavis, without Claude attribution (the user's rule for public work).
- Never test in `H:\SPT5` or `D:\SPT5` themselves. In a copied server, first turn off Fika's Discord webhook and bind it to 127.0.0.1.
- Known failures on this PC before any change: C# `Writing_The_Dump_Does_Not_Invalidate_The_Cache_It_Just_Filled`, `A_Pre_4_1_Path_Is_Still_Called_Out_On_An_Aliased_Server`. Go `TestASevenZipIsReadTheSameWayAZipIs`, `TestAnAppImageIsLocatedByTheFileNotItsMount`, `TestSafePathFoldsAbsolutePathsUnderTheRoot`. No others may appear.

Commands, from the repo root:

- C#: `GameDir='H:\SPT5\' dotnet test NarcoNet.Tests -c Release -p:DeployAfterBuild=false` (add `--filter <Class>` for one class)
- Go: `cd NarcoNetGo && go test ./internal/...`
- Server API: `dotnet run --project NarcoNet.ApiGen/NarcoNet.ApiGen.csproj -c Release -- openapi/narconet.yaml NarcoNet.Server/Generated/NarcoNetApi.g.cs NarcoNet.Server/Generated/narconet.openapi.json`
- Go API: `cd NarcoNetGo && go tool oapi-codegen -config internal/api/oapi-codegen.yaml ../openapi/narconet.yaml`

## Decisions made here

The design left these open. The user can change them.

1. **`rule: own`** is allowed besides `locked` and `start`. Without it a group could not be freed from a rule that everyone else has.
2. **A group's entry replaces `value`, `rule` and `round` together, and `f12` separately.** So `{ f12: shown }` for admins does not remove the lock.
3. **`round: 2`** on a starting value gives it to everyone once more, as for first-time files.
4. **`settings.yaml` is read again when it changes**, without a server restart. If it has a mistake, the last good rules stay in use and the log names the mistake. `config.yaml` still needs a restart.
5. **Starting values are noted per server, not per account**, because all accounts on a PC share one `.cfg` file. Rules are stored per server and account.
6. **A group that `config.yaml` does not have is left out and named in the log.** The rest of the file still counts. A new group needs a server restart, and until then the other rules must keep working.
7. **`takesOver`** is a reserved name at the top of `settings.yaml`. It holds the ID of the manager's Server Settings, whose job NarcoNet then takes over.

## Review Focus

1. `settings.yaml` is saved half-written, or with a mistake, while players connect: everyone keeps their rules, nobody loses a value (Tasks 3, 4, 6).
2. A `.cfg` that was synced as a whole file gets its first rule: it leaves the listing, and must not be deleted at the players for that reason (Task 4).
3. The mod writes a value differently (`1` as `1.0`) or limits it to its range: no endless putting back, and no restart request at each start (Tasks 6, 7).
4. The game is started without the launcher's arguments, or with an address that was never synced: nothing is applied and the game starts (Tasks 2, 5).
5. A mod adds its settings minutes after the start: they are locked and marked too (Tasks 7, 8).

## Files

| File | Responsibility |
|---|---|
| `NarcoNet.Utilities/Settings/CfgText.cs`, `SettingRules.cs`, `RuleApplier.cs` (new) | Reading and changing `.cfg` files, the rules, writing the values |
| `NarcoNet.Utilities/Settings/StoredRules.cs`, `ReceivedValues.cs`, `LaunchArguments.cs` (new) | What is kept on the player's PC, and who is playing on which server |
| `NarcoNet.Utilities/Settings/StartupSettings.cs`, `ServerSettingsTakeover.cs` (new) | What the patcher does, and the one-time hand-over from the manager's plugin |
| `NarcoNet.Server/Services/SettingsReader.cs`, `SettingsFile.cs` (new), `Models/SettingsConfig.cs` (new) | `settings.yaml`: reading and checking, following changes, rules for one player |
| `NarcoNet.Patcher/` (new project) | The patcher. Compiles the files in `NarcoNet.Utilities/Settings/` into itself |
| `NarcoNet/Settings/SettingsKeeper.cs`, `SettingGuard.cs`, `MenuMarks.cs` (new) | Running game: apply, put back, F12 |
| `NarcoNetGo/internal/settings/` (new) | Stores the rules for the patcher |

---

### Task 1: Move the settings engine here

**Files:** Create `NarcoNet.Utilities/Settings/CfgText.cs`, `SettingRules.cs`, `RuleApplier.cs`. Test: `NarcoNet.Tests/Settings/CfgTextTests.cs`, `RuleApplierTests.cs`, `NarcoNet.Tests/Fixtures/dynamicmaps.cfg`, `fika.cfg`, `sain.cfg`.

Source: `G:\spt-development\SPT-Server-Manager\.superpowers\worktrees\client-mod-settings` (v1.6.0), `src/ServerSettings/Shared/` and `tests/Manager.Tests/`. Both projects belong to the user.

**Interfaces — Produces**, namespace `NarcoNet.Utilities.Settings`:

```csharp
public enum SettingRuleKind { Own, Start, Locked }
public enum MenuChoice { Shown, Greyed, Hidden }

/// File is in BepInEx/config, with forward slashes. Value is null when Rule is Own.
public sealed record SettingRule(string File, string Section, string Key, string? Value,
    SettingRuleKind Rule, int Round, MenuChoice Menu);
/// The choice for a file's settings that have no entry of their own.
public sealed record FileMenuRule(string File, MenuChoice Menu);

public sealed record SettingRules(int Format, IReadOnlyList<SettingRule> Settings,
    IReadOnlyList<FileMenuRule> Files, string? TakesOver = null)
{
    public const int CurrentFormat = 1;
    public static SettingRules Empty { get; }
    public static SettingRules? Read(string json);     // null if damaged or another format
    public string Write();                             // camelCase names, enums as lower-case words
}

/// CfgText and CfgEntry as in the manager, unchanged.

public sealed record AppliedChange(SettingRule Rule);  // its value was different before

public sealed class RuleApplier(string configFolder, Action<string> log)
{
    /// Writes locked values and due starting values. roundOf: the round the player already has.
    /// Returns the rules that were carried out, and which of them changed something.
    public (IReadOnlyList<SettingRule> Done, IReadOnlyList<AppliedChange> Changed) Apply(
        IReadOnlyList<SettingRule> rules, Func<SettingRule, int> roundOf);
}
```

Differences from the manager's version: whole files (`FileRule`) are gone, as NarcoNet sends those itself. The list of received values moves to Task 2. The temporary file is called `.narconet.tmp`.

- [ ] **Step 1:** `git switch -c feature/settings feature/groups`, commit this plan as `plan settings and the F12 menu`.
- [ ] **Step 2:** Copy the two test classes and the three fixtures. Adjust them to the signatures above. Tests about whole files and about the received list are left out here; the latter return in Task 2. Add to `RuleApplierTests`:
  - `Tells_What_Changed`: the file has `A = 1`, `B = 2`; rules `A = 1` and `B = 3`, both locked; `Changed` has only `B`, `Done` has both.
  - `A_Rule_Without_A_Value_Writes_Nothing`: `Rule = Own`, `Menu = Hidden`; no file is made.
  - `Refuses_To_Leave_The_Folder` (theory): `../x.cfg`, `C:/x.cfg`, `/x.cfg`, `a/../../x.cfg`; nothing is written and the log names the file.
- [ ] **Step 3:** Run `--filter "CfgTextTests|RuleApplierTests"`. Expected: does not compile.
- [ ] **Step 4:** Move the code.
- [ ] **Step 5:** Run both classes. Expected: PASS.
- [ ] **Step 6:** Commit `bring in the settings engine`.

### Task 2: What is kept on the player's PC

**Files:** Create `NarcoNet.Utilities/Settings/StoredRules.cs`, `ReceivedValues.cs`, `LaunchArguments.cs`. Test: `NarcoNet.Tests/Settings/StoredRulesTests.cs`, `ReceivedValuesTests.cs`, `LaunchArgumentsTests.cs`.

**Interfaces — Produces:**

```csharp
/// NarcoNet_Data/Settings.json. Written by both clients after a sync, read by the patcher:
/// { "format": 1, "addresses": { "https://1.2.3.4:6969": "<server id>" },
///   "servers": { "<server id>": { "<profile id>": { ...SettingRules... } } } }
public sealed class StoredRules
{
    public const string FileName = "Settings.json";
    public static StoredRules Load(string path, Action<string> log, out bool readable);  // missing: empty and readable
    public bool Save(string path, Action<string> log);                                   // temporary file, then swapped
    public string? ServerAt(string address);
    public void SetAddress(string address, string server);
    public SettingRules? Of(string server, string player);
    public void Set(string server, string player, SettingRules rules);
}

/// NarcoNet_Data/SettingsReceived.json: { "format": 1, "servers": { "<server id>":
///   [ { "file", "section", "key", "round" } ] }, "takenOver": [ "<manager's id>" ] }
public sealed class ReceivedValues
{
    public const string FileName = "SettingsReceived.json";
    public static ReceivedValues? Load(string path, Action<string> log);                 // null: cannot be read or written now
    public bool Save(string path, Action<string> log);
    public int RoundOf(string server, SettingRule rule);
    public void Note(string server, IEnumerable<SettingRule> done);                      // only Rule == Start
}

public sealed record LaunchArguments(string? Address, string? Player)
{
    public static LaunchArguments Read(IReadOnlyList<string> arguments);
    public static string Normalize(string address);   // scheme, host and port in lower case; the default port is written out
}
```

The launcher starts the game with `-token=<profile ID>` and `-config={'BackendUrl':'https://<ip>', ...}`. Quotes may be single, double or missing, as Windows takes double ones out of arguments.

When `ReceivedValues.Load` returns null, starting values are left out this time and locked ones are still applied. A file that is damaged for good counts as empty, as in the manager.

- [ ] **Step 1: Write the failing tests:**
  - Stored rules: `Keeps_Rules_Apart_By_Server_And_Player`; `A_Second_Address_Leads_To_The_Same_Server`; `Ids_Compare_Without_Regard_To_Case`; `A_Damaged_File_Is_Not_Readable_And_Empty`; `One_Damaged_Entry_Does_Not_Take_The_Others_Along`.
  - Received values: `A_Value_Is_Given_Once`, `A_Higher_Round_Gives_It_Again`, `Two_Servers_Do_Not_Share_Notes`, `Another_Account_Does_Not_Get_It_Again`, `A_Locked_File_Gives_Null` (held open by another stream), and the manager's tests that were left out in Task 1.
  - Launch arguments (theory): single, double and no quotes; `Address` and `Player` are found. `Without_Arguments_Nothing_Is_Known`: both null. `Normalize`: `HTTPS://Host/` and `https://host:443` are equal, `https://host:6969` is not.
- [ ] **Step 2:** Run `--filter "StoredRulesTests|ReceivedValuesTests|LaunchArgumentsTests"`. Expected: does not compile.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run the classes. Expected: PASS.
- [ ] **Step 5:** Commit `remember rules and starting values on the player's PC`.

### Task 3: Read `settings.yaml`

**Files:** Create `NarcoNet.Server/Models/SettingsConfig.cs`, `Services/SettingsReader.cs`, `Services/SettingsFile.cs`. Modify `Services/SyncService.cs` (`_privateFolders`), `Services/ConfigService.cs` (`ExcludeOwnGeneratedFiles`). Test: `NarcoNet.Tests/Services/SettingsReaderTests.cs`, `SettingsFileTests.cs`, `ConfigServiceOwnFilesTests.cs`.

**Interfaces**
- Consumes: Task 1.
- Produces:

```csharp
/// What one place in the file says. Null means: not written there.
public sealed record SettingEntry(string? Value, SettingRuleKind? Rule, int? Round, MenuChoice? Menu);
public sealed record FileEntry(MenuChoice? Menu, IReadOnlyDictionary<(string Section, string Key), SettingEntry> Settings);

public sealed class SettingsConfig
{
    public string? TakesOver { get; init; }
    public IReadOnlyList<string> UnknownGroups { get; init; } = [];   // logged once for each change of the file
    /// By "everyone" or the profile's name, then by file.
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, FileEntry>> Parts { get; init; }
    public string Version { get; init; }               // changes with the content of the file
    public SettingRules For(string? profile);          // the rules of one player
}

public static class SettingsReader
{
    public static SettingsConfig Read(string yaml, IReadOnlyCollection<string> profiles);  // InvalidOperationException with the place and the value
}

public class SettingsFile(ILogger<SettingsFile> logger, ServerPathService paths)
{
    public const string FileName = "settings.yaml";
    /// Follows changes by write time and size, like FikaAdminList. Without the file: an empty config.
    /// Null only when the file is there and has never been readable.
    public virtual SettingsConfig? Current(IReadOnlyCollection<string> profiles);
}
```

How the parts are merged for a player, for each setting:

- `value`, `rule` and `round` come together from the group if it has a `rule`, otherwise from `everyone`. `round` is 1 if it is not written.
- The menu choice is the first of these that exists: the group's for the setting, the group's for the file, everyone's for the setting, everyone's for the file. Without one, a locked setting is `Greyed` and any other `Shown`.
- `f12: shown` for a whole file takes back `hidden` or `greyed` for that file. A locked setting in it is still `Greyed`, unless the setting itself says `shown`.
- A setting whose result is `Own` and `Shown` is left out, unless its file has a menu choice.

`f12` beside the sections of a file is the choice for the whole file if it is a word, and a section with that name if it has settings below it.

- [ ] **Step 1: Write the failing reader tests:**
  - `Reads_The_Example_Of_The_Design`: the YAML from the spec. For `null`: `Show Boss Markers` = `false`, `Locked`, `Greyed`; `Icon size` = `1.2`, `Start`, round 1, `Shown`; `some.mod.cfg` is `Hidden`. For `admin`: `true`, `Start`, `Shown`; `Icon size` as for everyone; `some.mod.cfg` is `Shown`.
  - One test per merge rule above, and `A_Group_Can_Free_A_Setting`: `rule: own` for `admin` gives no rule at all.
  - `Keeps_Values_As_Written` (theory): `1.20`, `true`, `"on"`, `""`, `F5 + LeftShift`, `ü=#`.
  - `A_File_With_Only_TakesOver_Is_Fine`: no rules, and `TakesOver` is set. The manager writes this when the last choice is gone.
  - `An_Unknown_Group_Is_Left_Out_And_Named`: the other parts count, `UnknownGroups` has the name.
  - `Refuses` (theory), each message names the group, file, setting and value: `rule: lock`; `f12: hide`; `value` without `rule`; `locked` or `start` without `value`; `round: 0`; `round` with `locked`; an unknown key; the same setting twice; a file that does not end in `.cfg`, has `..`, a drive letter or a backslash; `BepInEx.cfg` and the two names in `NarcoNetConstants.PluginSettingsFiles`; a section or key that `CfgText.IsName` refuses; a value with a line break; `takesOver` that is not 32 hex characters.
- [ ] **Step 2: Write the failing file tests:** `Without_The_File_There_Are_No_Rules`; `Follows_A_Change`; `A_Mistake_Keeps_The_Last_Good_Rules` and logs once for each change of the file; `Never_Readable_Gives_Null`; `Settings_Yaml_Is_Never_Served`: a sync path covers the mod folder, a profile takes the exclusion away, and the file is still neither listed nor fetched.
- [ ] **Step 3:** Run `--filter "SettingsReaderTests|SettingsFileTests|ConfigServiceOwnFilesTests"`. Expected: does not compile.
- [ ] **Step 4:** Implement. Use YamlDotNet with `WithDuplicateKeyChecking()`. The two private lists get `SettingsFile.FileName` beside `ConfigFileNames`.
- [ ] **Step 5:** Run the classes. Expected: PASS.
- [ ] **Step 6:** Commit `read settings.yaml`.

### Task 4: Give each player their rules

**Files:** Modify `openapi/narconet.yaml`, `Models/SyncProfile.cs`, `Services/ProfileResolver.cs`, `Services/NarcoNetHttpListener.cs`, `NarcoNet.Tests/Services/TestListener.cs`. Generated: server and Go API. Test: `NarcoNet.Tests/Integration/SettingsContractTests.cs`.

**Interfaces**
- Consumes: Task 3.
- Produces: `GET /narconet/settings`, operation `getSettings`, with the same parameters and headers as `getExclusions`. The body is `SettingRules` as Task 1 writes it:

```json
{ "format": 1, "takesOver": null,
  "settings": [ { "file": "a.cfg", "section": "S", "key": "K", "value": "1.2", "rule": "start", "round": 1, "menu": "shown" } ],
  "files": [ { "file": "some.mod.cfg", "menu": "hidden" } ] }
```

- `ResolvedProfile` gets `SettingRules? Settings`, null when the server cannot say.
- New response header `narconet-settings`: `known`, or `unknown` when the client must keep what it has. It is `unknown` for a player the server does not know, for a client that is gated as too old, and when `Settings` is null. The body is then `SettingRules.Empty`.

A `.cfg` with at least one `start` or `locked` rule for this player is not compared as a whole file: `BepInEx/config/<file>` is added to this player's exclusions, and sync paths that are this file are dropped. So the file is neither sent nor deleted. The log says once per file that the rules win. `CacheKey` gets `SettingsConfig.Version` added when there are rules, otherwise the listing would be from before the change.

- [ ] **Step 1: Write the failing tests** with `TestListener` and the group `admin`:
  - `Each_Player_Gets_Their_Own_Rules`: admin and ordinary player.
  - `Nobody_Else_Sees_An_Admins_Values` (theory: ordinary player, no cookie, header `narconet-profile: admin`, headless): the admin's file, setting and value appear in none of `/narconet/settings`, `/syncpaths`, `/exclusions`, `/hashes`, `/mods`.
  - `An_Unknown_Player_Is_Told_To_Keep_What_They_Have`, `A_Client_That_Is_Too_Old_Too`, `So_Is_Everyone_While_The_File_Was_Never_Readable`.
  - `A_Headless_Gets_The_Rules_Of_Headless`: `everyone` and the differences under `headless`.
  - `A_File_With_Rules_Is_Not_Compared`: `BepInEx/config` is a sync path; the file is not in `/hashes`, is in `/exclusions`, and another `.cfg` is still listed. The same when the sync path names the file itself.
  - `A_File_That_Only_Has_A_Menu_Choice_Is_Still_Compared`.
  - `A_Change_Counts_Without_A_Restart`: ask for hashes, write a rule, ask again.
- [ ] **Step 2:** Run `--filter SettingsContractTests`. Expected: does not compile.
- [ ] **Step 3:** Edit the contract, generate both APIs, implement.
- [ ] **Step 4:** Run all C# tests and `go build ./internal/...`. Expected: only the known failures, Go builds.
- [ ] **Step 5:** Commit `give each player their settings`.

### Task 5: The patcher

**Files:** Create `NarcoNet.Patcher/NarcoNet.Patcher.csproj`, `NarcoNet.Patcher/SettingsPatcher.cs`, `NarcoNet.Utilities/Settings/StartupSettings.cs`. Modify `UrGrannyOnFent.NarcoNet.slnx`, `GameReferences/pack.sh` if it leaves out `BepInEx.Preloader.Core.dll`. Test: `NarcoNet.Tests/Settings/StartupSettingsTests.cs`.

**Interfaces**
- Consumes: Tasks 1 and 2.
- Produces:

```csharp
/// Everything the patcher does, so that it can be tested without BepInEx. Never throws.
public static class StartupSettings
{
    public static void Apply(string gameRoot, IReadOnlyList<string> arguments, Action<string> log);
}

[PatcherPluginInfo("com.madmanbeavis.narconet.patcher", "NarcoNet Patcher", NarcoNetVersion.Version)]
public sealed class SettingsPatcher : BasePatcher { public override void Initialize(); }
```

Output: `NarcoNet.Patcher.dll`, for `BepInEx/patchers/MadManBeavis-NarcoNet`. The project compiles `../NarcoNet.Utilities/Settings/*.cs` and gets the version from the same target as Utilities. It has no project reference. BepInEx comes from `$(GameBepInExCoreDir)` by `HintPath`, as in the plugin.

`Apply`: read the arguments, find the server ID by address, take the rules for the player, run `RuleApplier`, note the starting values. No address, no known server or no rules for this player: do nothing and log nothing.

- [ ] **Step 1: Write the failing tests** in a temporary game folder: `Writes_Values_Before_The_Mods_Load`; `Uses_The_Rules_Of_The_Account_That_Plays`; `An_Unknown_Address_Changes_Nothing`; `Without_Arguments_Nothing_Happens`; `A_Starting_Value_Is_Written_Once` (the player changes it, the second start leaves it); `A_Read_Only_Cfg_Does_Not_Stop_The_Others`; `Damaged_Rules_Change_Nothing`; `Makes_A_Cfg_That_Is_Not_There_Yet`.
- [ ] **Step 2:** Run `--filter StartupSettingsTests`. Expected: does not compile.
- [ ] **Step 3:** Implement both, add the project to the solution.
- [ ] **Step 4:** Run the class and build the solution in Release. Expected: PASS, and `NarcoNet.Patcher.dll` references only `BepInEx.*` and `System.*` (check with `System.Reflection.Metadata` in the test `The_Patcher_Needs_No_Other_Dll_Of_Ours`).
- [ ] **Step 5: Prove in the game that it runs.** Take the approach of `tests/game/game-check.ps1` from the manager's worktree: an own BepInEx folder in the scratchpad, the game started with `--doorstop-target-assembly`, the install unchanged. Create `tests/game/settings-check.ps1` from it. With a stored rule for Dynamic Maps `Show Boss Markers = false` and a `.cfg` that says `true`, the mod itself must load `false`. Expected: `PASS`. **If the patcher does not load, stop and tell the user**, as Tasks 6 to 8 build on it.
- [ ] **Step 6:** Commit `write settings before the mods load`.

### Task 6: Apply new rules after a sync

**Files:** Create `NarcoNet/Settings/SettingsKeeper.cs`, `SettingGuard.cs`. Modify `NarcoNet/ServerModule.cs`, `NarcoNet/NarcoPlugin.cs`, `Directory.Build.props`, `NarcoNet.Utilities/NarcoNetConstants.cs`. Test: `NarcoNet.Tests/Settings/SettingsKeeperTests.cs`, `NarcoNet.Tests/Services/ServerModuleTests.cs`.

**Interfaces**
- Consumes: Tasks 1, 2 and 4.
- Produces:

```csharp
// ServerModule. Null: the server said "unknown", has no such endpoint, or the answer is damaged.
public Task<SettingRules?> GetSettings();

/// One loaded mod's settings.
public sealed record ModSettings(string Mod, string File, ConfigFile Config);

public sealed class SettingsKeeper(string gameRoot, Func<IReadOnlyList<ModSettings>> mods, Action<string> log)
{
    /// At the start, after all mods loaded: guards the locked values of the stored rules.
    public void Begin(string server, string player);
    /// After a sync: stores the rules and applies them. True if the owner's change altered a value here.
    public bool Take(string server, string address, string player, SettingRules rules);
    /// Looks for settings that mods added since the last call.
    public void LookAgain();
}

/// As in the manager, but for one ConfigFile and with rules that can be replaced.
internal sealed class SettingGuard(ModSettings mod, Action<string> log)
{
    public void Use(IReadOnlyList<SettingRule> locked);
}
```

How `Take` works:

1. Compare with the rules stored before. A rule is **new** if it was not there, or its value, kind or round is different.
2. Store the new rules and the address. The address is `RequestHandler.Host`; if `LaunchArguments` has one, it is stored as well, so that the patcher finds it.
3. For each locked and each due starting value: if a loaded mod has the setting, set it with `SetSerializedValue`; otherwise write it with `RuleApplier`.
4. The answer is true if a **new** rule changed a value. The value is compared as the mod writes it, before and after. A locked value that was only put back does not count.

A rule that is no longer there leaves the value as it is and frees it.

- [ ] **Step 1: Write the failing tests** with real `ConfigFile` objects on temporary files:
  - `A_New_Locked_Value_Is_Set_And_Asks_For_A_Restart`; `The_Same_Rules_Again_Ask_For_Nothing`.
  - `A_Players_Change_Is_Put_Back_At_Once_And_Asks_For_Nothing`.
  - `A_Starting_Value_Is_Set_Once_And_Stays_Changeable`; `A_Higher_Round_Sets_It_Again`.
  - `A_Value_The_Mod_Writes_Differently_Is_Not_New_Each_Time`: rule `1`, `ConfigEntry<float>`; and rule `9` for a range of 0 to 3. Two `Take` calls, the second gives false.
  - `A_Mod_That_Answers_With_Its_Own_Change_Does_Not_Loop`: a `SettingChanged` handler sets another value; the test ends and the server's value stays.
  - `A_Setting_Of_A_Mod_That_Is_Not_Loaded_Goes_Into_Its_File`.
  - `A_Rule_That_Is_Gone_Frees_The_Setting`; `A_Menu_Change_Asks_For_Nothing`.
  - `A_Setting_Added_Later_Is_Locked`: `Bind` after `Take`, then `LookAgain`, then a change is put back.
  - `ServerModule`: `Reads_The_Settings`; `Unknown_Gives_Null`; `A_Server_Without_The_Endpoint_Gives_Null` (404).
- [ ] **Step 2:** Run `--filter "SettingsKeeperTests|ServerModuleTests"`. Expected: does not compile.
- [ ] **Step 3: Implement**, and wire it up in `NarcoPlugin`:
  - `Load()` subscribes to `IL2CPPChainloader.Instance.Finished` and calls `Begin` with the stored rules, found as the patcher finds them.
  - `StartPlugin()` asks for the settings after `/exclusions`. Null changes nothing. A request that fails is logged and never stops the sync of files.
  - Rules are stored even if the player skips the optional part of an update.
  - If `Take` gives true and no other restart is coming, `ShowRestartWindow` is shown with "The server changed some of your mod settings.". A headless restarts in the way it does after an update.
  - `Update()` calls `LookAgain` every 5 seconds, which first compares the number of settings of each `ConfigFile`.
  - Rules exist but `BepInEx/patchers/MadManBeavis-NarcoNet/NarcoNet.Patcher.dll` does not: one warning in the log.
  - Both versions become 2.2.0.
- [ ] **Step 4:** Run all C# tests. Expected: only the two known failures.
- [ ] **Step 5:** Commit `keep the server's settings in the running game`.

### Task 7: Update and protect both folders

**Files:** Modify `NarcoNet.Utilities/NarcoNetConstants.cs`, `Models/NarcoNetConfig.cs`, `Models/SyncProfile.cs`, `Services/ConfigService.cs`, `Services/GroupConfigReader.cs`, `Services/NarcoNetHttpListener.cs`, `Config/exclusions.yaml`, `mise.toml`, `.gitlab-ci.yml`, `NarcoNetGo/internal/gameroot/gameroot.go`, `NarcoNetGo/internal/compat/declared.go`. Test: `Services/SelfUpdatePathTests.cs`, `ConfigServiceSelfDeleteGuardTests.cs`, `Integration/GroupContractTests.cs`.

**Interfaces — Produces:**

```csharp
// NarcoNetConstants
public const string PluginPath = "BepInEx/plugins/" + PluginDirectoryName;
public const string PatcherPath = "BepInEx/patchers/" + PluginDirectoryName;
public static readonly string[] OwnClientFolders = [PluginPath, PatcherPath];

// NarcoNetConfig: replaces SelfUpdatePath. Empty when the server does not share its plugin.
public IReadOnlyList<SyncPath> SelfUpdatePaths { get; init; } = [];
```

- The plugin folder decides. If it is excluded, the patcher folder is excluded too, whatever the config says about it. An old config without the second line then behaves as before.
- If the server shares the plugin but has no patcher, only the patcher folder is excluded, and the log says that the patcher is missing on the server.
- A client that is too old gets both folders and nothing else.
- Every place that names the plugin folder uses `OwnClientFolders`: the guard against self-deletion, `OwnPluginFolder` in `RoundOf`, and `NeededByEveryone` in `GroupConfigReader`.

- [ ] **Step 1: Write the failing tests:** `Offers_Both_Folders_To_An_Old_Client`; `Excluding_The_Plugin_Excludes_The_Patcher`; `A_Config_From_Before_The_Patcher_Never_Deletes_It`: `BepInEx/patchers` is synced, only the plugin line is in the exclusions, and `/exclusions` covers `NarcoNet.Patcher.dll`; `A_Server_With_The_Plugin_But_No_Patcher_Leaves_The_Players_Patcher`; `A_Group_Cannot_Take_The_Patcher`; `Own_Files_Are_Never_First_Time_Files` for both folders.
- [ ] **Step 2:** Run the three classes. Expected: does not compile.
- [ ] **Step 3:** Implement. `package:zip` puts the patcher into `BepInEx/patchers/MadManBeavis-NarcoNet`; the CI job builds and collects it.
- [ ] **Step 4:** Run all C# tests, `go test ./internal/...`, and `mise run package:zip`, or its script in Git Bash if mise is missing. Expected: only the known failures, and the zip holds both folders.
- [ ] **Step 5:** Commit `update the plugin and the patcher together`.

### Task 8: The F12 menu

**Files:** Create `NarcoNet/Settings/MenuMarks.cs`. Modify `NarcoNet/Settings/SettingsKeeper.cs`. Test: `NarcoNet.Tests/Settings/MenuMarksTests.cs`.

**Interfaces**
- Consumes: Task 6, `ConfigurationManagerAttributes`.
- Produces:

```csharp
/// Marks settings for the Configuration Manager, and takes the marks away again.
internal sealed class MenuMarks(Action<ConfigEntryBase> drawGreyed)
{
    /// Settings without a rule get the file's choice, or lose their mark.
    public void Use(ModSettings mod, IReadOnlyList<SettingRule> rules, MenuChoice forTheFile);
}
```

- A mark is a **new** `ConfigDescription` with the old text, the old `AcceptableValues` and the old tags plus one, set through the field `<Description>k__BackingField` of `ConfigEntryBase`. The old object is kept and put back when the choice is `Shown`. It is never changed, since settings without a description share `ConfigDescription.Empty`.
- `Hidden` adds the tag `"Hidden"`.
- `Greyed` adds `ConfigurationManagerAttributes` with `CustomDrawer = drawGreyed`, `HideDefaultButton = true` and `ReadOnly = true`. It stands last, so it wins over the mod's own. The drawer shows `<value>  (set by the server)` in grey.
- NarcoNet's own settings are never marked.

- [ ] **Step 1: Write the failing tests:** `Hides_One_Setting`; `Hides_A_Whole_Mod`; `Greys_A_Locked_Setting`; `Keeps_The_Mods_Text_Limits_And_Tags`; `Does_Not_Touch_Settings_That_Share_The_Empty_Description`: two settings without a description, one hidden, the other has no tags; `Shown_Puts_The_Old_Description_Back`: the same object; `Marking_Twice_Adds_One_Mark`; `A_Setting_Added_Later_Is_Marked`.
- [ ] **Step 2:** Run `--filter MenuMarksTests`. Expected: does not compile.
- [ ] **Step 3:** Implement. `SettingsKeeper` calls it in `Begin`, `Take` and `LookAgain`. If the field is missing in a later BepInEx, log once that the F12 menu cannot be changed; values still work.
- [ ] **Step 4:** Run all C# tests. Expected: only the two known failures.
- [ ] **Step 5: Look at it in the game** with `tests/game/settings-check.ps1`: one setting locked, one hidden, one mod hidden. Take a screenshot of the F12 menu. Expected: grey text without a Reset button, and the hidden ones are missing.
- [ ] **Step 6:** Commit `let the server decide what F12 shows`.

### Task 9: The standalone client

**Files:** Create `NarcoNetGo/internal/settings/settings.go`. Modify `internal/client/client.go`, `internal/runner/run.go`, `compat.go`, `compat_test.go`. Test: `internal/settings/settings_test.go`, `internal/runner/settings_test.go`.

**Interfaces**
- Consumes: the file format of Task 2, the answer and header of Task 4.
- Produces: `settings.Store(path, address, server, player string, rules api.SettingRules) error`; `Client.Settings(ctx) (rules api.SettingRules, known bool, err error)`.

It stores and applies nothing. Without `--player` it does not ask. An answer `unknown`, a 404 or an error leaves the file as it is, and does not make the run fail. A damaged file is replaced.

- [ ] **Step 1: Write the failing tests:** `TestStoresTheRulesForThePatcher`; `TestKeepsOtherServersAndPlayers`; `TestReadsWhatTheGameClientWrote`, with a literal `Settings.json`; `TestUnknownKeepsTheOldRules`; `TestAnOlderServerIsNoError`; `TestWithoutAPlayerNothingIsAsked`. In C#, `StoredRulesTests.Reads_What_The_Standalone_Client_Wrote` uses the file that the Go test writes, kept as a fixture.
- [ ] **Step 2:** Run `go test ./internal/settings ./internal/runner`. Expected: does not compile.
- [ ] **Step 3:** Implement. The address is written like `LaunchArguments.Normalize` does. Lowest version 2.2.0.
- [ ] **Step 4:** Run `go test ./internal/...` and `go vet ./internal/...`. Expected: only the three known failures.
- [ ] **Step 5:** Commit `store settings with the standalone client`.

### Task 10: Take over from the manager's Server Settings

**Files:** Create `NarcoNet.Utilities/Settings/ServerSettingsTakeover.cs`. Modify `StartupSettings.cs`, `NarcoNet/Settings/SettingsKeeper.cs`, `NarcoNet/NarcoPlugin.cs`. Test: `NarcoNet.Tests/Settings/TakeoverTests.cs`.

**Interfaces**
- Consumes: Task 2, `SettingRules.TakesOver`.
- Produces:

```csharp
public static class ServerSettingsTakeover
{
    /// Copies the notes of that manager once. False if the old list cannot be read now, so try again next time.
    public static bool CopyNotes(string configFolder, string managerId, string server, ReceivedValues received, Action<string> log);
    /// Our old plugin's files that can go. Empty if they belong to another server or are still being sent.
    public static IReadOnlyList<string> FilesToRemove(string gameRoot, string managerId, Func<string, bool> isListed);
}
```

- The old list is `BepInEx/config/ServerSettings.received.json`, a JSON list of `{ File, Section, Key, Round, Server }`. Entries with `Server == managerId` are taken, the higher round counts. The file is left there, as other servers may still use it.
- The notes are copied **before** any starting value is given, in the patcher and in `Take`. If that fails, starting values are left out this time.
- The files are `BepInEx/plugins/ServerSettings` and `BepInEx/patchers/ServerSettings`. They go only if `rules.json` in the plugin folder is missing or names `managerId`, and the server no longer lists them. They are removed the way a group's files are, under the name "Server Settings (now part of NarcoNet)".
- While that plugin (`com.madmanbeavis.sptservermanager`) is loaded and its `rules.json` names `managerId`, NarcoNet stores the rules but neither sets nor guards values, so that the two do not work against each other. The removal brings a restart anyway.

- [ ] **Step 1: Write the failing tests:** `Nobody_Gets_A_Starting_Value_Twice`: old list with round 3, new rule with round 3, the player's own value stays; `A_Higher_Round_Still_Counts`; `Notes_Of_Another_Server_Are_Left_Out`; `It_Happens_Once`; `A_List_That_Is_In_Use_Is_Tried_Again_And_Gives_Nothing_Away`; `Removes_The_Old_Plugin`; `Leaves_It_If_It_Belongs_To_Another_Server`; `Leaves_It_While_It_Is_Still_Sent`; `Does_Not_Work_Against_The_Old_Plugin`.
- [ ] **Step 2:** Run `--filter TakeoverTests`. Expected: does not compile.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run all C# tests. Expected: only the two known failures.
- [ ] **Step 5:** Commit `take over from Server Settings`.

### Task 11: Explain it and try it for real

**Files:** Modify `README.md`, `NarcoNet.Server/Config/header.yaml`. Create `NarcoNet.Server/Config/settings.sample.yaml`, `changes/settings.feature.md`, `changes/f12-menu.feature.md`. Test: `NarcoNet.Tests/Services/SampleConfigTests.cs`.

- [ ] **Step 1:** The server writes the sample beside its config at each start, as it does with the config's own sample. It never makes a `settings.yaml` itself. The readme says: what the three rules do, that hiding does not protect the `.cfg`, that IntegratedConfigurationManager may still show hidden settings, and that this does not stop cheaters. Test `The_Settings_Example_Works_When_Uncommented`.
- [ ] **Step 2:** Run all C# and Go tests at the same time. Expected: only the known failures.
- [ ] **Step 3: With a real SPT 5.0 server** in a copy, and the standalone client: an admin and an ordinary player get different rules; a mistake in `settings.yaml` keeps the old ones; a change counts without a restart.
- [ ] **Step 4: In the game**, with copies of the profiles and an own BepInEx folder:
  - an ordinary player: a locked value is put back, and a restart brings no window;
  - an admin sees more in F12;
  - an admin who is taken off the list gets the ordinary rules at the next start;
  - two accounts on one PC: the second does not get the first one's rules;
  - a player with own settings keeps them;
  - a change by the owner asks for one restart, not two;
  - a Fika headless: the log shows which arguments it is started with, and its rules are applied;
  - PvE: the ID after choosing the character is the same as in `-token`. If it is not, **stop and tell the user**, since the patcher would then look up the wrong account.
- [ ] **Step 5:** Commit `document settings and the F12 menu`. Show the user the result. Installing it, pushing and releasing are the user's decisions.
