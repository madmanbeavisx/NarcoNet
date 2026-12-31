# Groups and First-Time Files Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** The server decides which group a player is in, sends group-only mods to that group alone, and can send files once and then leave them to the player.

**Architecture:** Profiles in `config.yaml` get members, `only` and `firstTime`. The server resolves each request from the SPT profile ID and withholds files in the one place that decides listings and downloads. Both clients change their two file listings before the existing comparison, so the comparison itself stays as it is.

**Tech Stack:** C# / .NET 10 (server mod, BepInEx IL2CPP plugin), xUnit, Go 1.27, OpenAPI with the repo's own generators.

**Spec:** `docs/superpowers/specs/2026-12-31-groups-and-settings-design.md`

**Scope:** Part 1 of 3. Settings, the patcher and the F12 menu are part 2. SPT Server Manager is part 3. Each gets its own plan. The F12 test is done.

## Global Constraints

- A config without the new keys works exactly as before. All existing tests pass unchanged, except those that pin the lowest client version.
- Other players must not be offered, told the name of, or able to download an `only` file.
- When the server does not know who is asking, nothing that came through a group is removed.
- A first-time file that the player has is never overwritten (except by a higher `round`) or removed.
- Version 2.1.0, `MinimumCompatibleClient` 2.1.0, in C# and in `NarcoNetGo/internal/runner/compat.go`.
- Branch `feature/groups` from `fix/fetch-exclusions`. Never push `spt5` to GitLab. No push without the user's word. Commits as MadManBeavis, without Claude attribution (the user's rule for public work).
- Known failures on this PC before any change: C# `Writing_The_Dump_Does_Not_Invalidate_The_Cache_It_Just_Filled`, `A_Pre_4_1_Path_Is_Still_Called_Out_On_An_Aliased_Server`. Go `TestASevenZipIsReadTheSameWayAZipIs`, `TestAnAppImageIsLocatedByTheFileNotItsMount`, `TestSafePathFoldsAbsolutePathsUnderTheRoot`. No others may appear.

Commands, from the repo root:

- C#: `GameDir='H:\SPT5\' dotnet test NarcoNet.Tests -c Release -p:DeployAfterBuild=false` (add `--filter <Class>` for one class)
- Go: `cd NarcoNetGo && go test ./internal/...`
- Server API: `dotnet run --project NarcoNet.ApiGen/NarcoNet.ApiGen.csproj -c Release -- openapi/narconet.yaml NarcoNet.Server/Generated/NarcoNetApi.g.cs NarcoNet.Server/Generated/narconet.openapi.json`
- Go API: `cd NarcoNetGo && go tool oapi-codegen -config internal/api/oapi-codegen.yaml ../openapi/narconet.yaml`

## Review Focus

1. Someone asks for the profile `admin` by name: must get the ordinary listing, also right after a real admin filled the hash cache (Task 3).
2. Fika's settings file is half written or broken while admins connect: they keep their mods (Tasks 2, 5, 7).
3. An `only` entry that is itself a sync path: a file named by the config is served whatever the exclusions say, so it must be dropped from the sync paths (Task 3).
4. The player declines the optional part of an update: a first-time file that was not fetched must not be noted as given (Task 5).
5. One game folder used with two servers: each server's notes are separate, and server B does not remove what server A gave through a group by that rule (Task 5).

## Files

| File | Responsibility |
|---|---|
| `NarcoNet.Server/Models/SyncProfile.cs`, `NarcoNetConfig.cs` | New fields |
| `NarcoNet.Server/Models/FirstTimeRule.cs` (new) | A pattern and its round |
| `NarcoNet.Server/Services/ConfigService.cs` | Reading and checking the new keys |
| `NarcoNet.Server/Services/FikaAdminList.cs` (new) | Reads Fika's `adminIds`, follows changes |
| `NarcoNet.Server/Services/PlayerGroups.cs` (new) | Session ID to group |
| `NarcoNet.Server/Services/ProfileResolver.cs` | Group or requested name to effective config |
| `NarcoNet.Server/Services/SyncService.cs`, `NarcoNetHttpListener.cs` | Withholding, marks and headers |
| `NarcoNet/Delivered.cs`, `NarcoNet/ListingRules.cs` (new) | Client records and changes to the listings |
| `NarcoNetGo/internal/installed/`, `internal/listing/` (new) | The same in Go |

---

### Task 1: Read the new keys

**Files:** Modify `Models/SyncProfile.cs`, `Models/NarcoNetConfig.cs`, `Services/ConfigService.cs`. Create `Models/FirstTimeRule.cs`. Test: `NarcoNet.Tests/Services/GroupConfigTests.cs`.

**Interfaces — Produces:**

```csharp
public sealed record FirstTimeRule(string Path, int Round = 1);

// ProfileOverride
public bool FikaAdmins { get; init; }
public List<string> Members { get; init; } = [];
public List<string> Only { get; init; } = [];
public List<FirstTimeRule> FirstTimeToAdd { get; init; } = [];
public List<string> FirstTimeToRemove { get; init; } = [];
public bool IsGroup => FikaAdmins || Members.Count > 0;

// NarcoNetConfig
public List<FirstTimeRule> FirstTime { get; init; } = [];
public IReadOnlyList<string> ProfileOrder { get; init; } = [];   // as written in the file
```

A `firstTime` entry is a path, or `{ path: ..., round: 2 }`. A profile uses `firstTime: { add: [], remove: [] }`, like its other lists. YAML only, as profiles already are.

- [ ] **Step 1:** `git switch -c feature/groups fix/fetch-exclusions`, commit the spec and this plan.
- [ ] **Step 2: Write the failing tests**, using the `LoadConfigAsync` setup of `ProfileConfigParsingTests`:
  - `Reads_A_Group`: `fikaAdmins: true`, one member, one `only` entry; assert the three values, `IsGroup`, and `ProfileOrder == ["headless", "admin"]`.
  - `Reads_First_Time_Files_In_Both_Forms`: assert `[new("BepInEx/plugins/SAIN/Presets/**", 1), new("a/b.json", 2)]`.
  - `A_Config_Without_The_New_Keys_Has_No_Groups`: assert `FirstTime` is empty and no profile `IsGroup`.
  - `Refuses` (theory), each an `InvalidOperationException` that names the profile and the value: a member that is not 24 hex characters; `only` in a profile that is not a group; `round: 0`; `only` that covers `BepInEx/plugins`, `BepInEx/patchers`, `BepInEx/plugins/Fika`, a path from `SptClientFiles`, or `BepInEx/plugins/MadManBeavis-NarcoNet`; `headless` as a group.
- [ ] **Step 3:** Run `--filter GroupConfigTests`. Expected: does not compile, the members are missing.
- [ ] **Step 4:** Implement in `ParseYamlProfiles`, `ParseYamlConfig` and `ValidateConfig`. "Covers" uses `Glob.CreateNoEnd`, as exclusions do. `ExcludeFikaServerSettings` and similar guards stay as they are.
- [ ] **Step 5:** Run the class, then all C# tests. Expected: only the two known failures.
- [ ] **Step 6:** Commit `read groups and first-time files from the config`.

### Task 2: Who is asking

**Files:** Create `Services/FikaAdminList.cs`, `Services/PlayerGroups.cs`. Test: `NarcoNet.Tests/Services/PlayerGroupsTests.cs`.

**Interfaces — Produces:**

```csharp
public class FikaAdminList(ILogger<FikaAdminList> logger, ServerPathService paths)
{
    /// Null when no list could ever be read.
    public virtual IReadOnlySet<string>? Current();
}

public interface IPlayerDirectory { bool Exists(string sessionId); }          // real one: SaveServer.GetProfiles().ContainsKey

/// Group is null for a player without one. Known is false when the server cannot say.
public readonly record struct PlayerIdentity(string? Group, bool Known);

public class PlayerGroups(IPlayerDirectory players, FikaAdminList admins)
{
    public PlayerIdentity Identify(string sessionId, NarcoNetConfig config);
}
```

`FikaAdminList` reads `NarcoNetConstants.FikaServerSettings + "/fika.jsonc"`, the value `server.adminIds`, with comments and trailing commas allowed. It reads again when the write time or size changes, keeps the last good list if that fails, and logs once per change.

- [ ] **Step 1: Write the failing tests:**
  - `Finds_A_Member`, `Finds_A_Fika_Admin`: `new("admin", true)`. IDs compare without regard to case.
  - `The_First_Group_In_The_File_Wins`: order from `ProfileOrder`.
  - `An_Ordinary_Player_Is_Known`: `new(null, true)`.
  - `No_Id_Or_One_Without_A_Profile_Is_Unknown`: `""` and an unused ID give `new(null, false)`, even if the unused ID is in `members`.
  - `Follows_A_Change_Of_Fikas_File`.
  - `A_Broken_File_Keeps_The_Last_List`: good, then `"{ server: "`, still an admin.
  - `Without_Any_Readable_List_Nobody_Is_Known_Except_Members`: a profile has `fikaAdmins`, the file is broken from the start; a member gives `new("admin", true)`, anyone else `new(null, false)`.
  - `Fika_Is_Not_Read_When_No_Profile_Asks_For_It`: missing file, no `fikaAdmins`, player is `new(null, true)`.
- [ ] **Step 2:** Run `--filter PlayerGroupsTests`. Expected: does not compile.
- [ ] **Step 3:** Implement, registered with `[Injectable(InjectionType.Singleton)]` in the way the other services are.
- [ ] **Step 4:** Run the class. Expected: PASS.
- [ ] **Step 5:** Commit `find out which group a player is in`.

### Task 3: Withhold what belongs to another group

**Files:** Modify `Services/ProfileResolver.cs`, `Models/SyncProfile.cs`, `Services/SyncService.cs`, `Services/NarcoNetHttpListener.cs`, `NarcoNet.ApiGen/CSharpEmitter.cs`, `NarcoNet.Tests/Services/TestListener.cs`. Test: `NarcoNet.Tests/Integration/GroupWithholdingTests.cs`, `Services/ProfileResolverTests.cs`.

**Interfaces**
- Consumes: Tasks 1 and 2.
- Produces:

```csharp
// The generated dispatcher passes the session on:
protected abstract ResolvedProfile ResolveRequestProfile(MongoId sessionId, HttpContext context);

// ProfileResolver: new overload. The old one stays for its tests and calls it.
public static ResolvedProfile Resolve(string? requestedName, PlayerIdentity player, NarcoNetConfig config);

// ResolvedProfile
public bool PlayerKnown { get; init; }
public List<string> Withheld { get; init; } = [];              // never sent to a client
public List<string> GroupOnly { get; init; } = [];             // this group's own `only`
public List<FirstTimeRule> FirstTime { get; init; } = [];
public bool IsWithheld(string canonicalPath);                  // in another group's `only` and not in GroupOnly
```

Which profile applies: `headless` when it is asked for; then the player's group; then a requested profile that is not a group; then the base. A requested group name that the player is not in gives the base config with outcome `UnknownFallback`, and the `narconet-profile-applied` header stays empty.

`CacheKey` is `(base)` unless the outcome is `Applied`. Today a refused name keeps its own key, which would now hand out the admins' cached listing.

- [ ] **Step 1: Write the failing resolver tests:** the order above, one test per rule; `Another_Groups_Files_Are_Withheld`; `A_File_In_Both_Groups_Is_Not_Withheld`; `A_Sync_Path_Inside_Another_Groups_Files_Is_Dropped`; `A_Refused_Name_Uses_The_Base_Cache`: `CacheKey == "(base)"`.
- [ ] **Step 2: Write the failing request tests** with `TestListener`, files `BepInEx/plugins/Common.dll` and `BepInEx/plugins/AdminTool/Tool.dll`, group `admin` with `only: [BepInEx/plugins/AdminTool]`:
  - `An_Admin_Gets_The_Mod`: in `/narconet/hashes`, and fetch gives 200.
  - `Others_Do_Not` (theory: ordinary player, no cookie, header `narconet-profile: admin`, headless): the text `AdminTool` appears in none of `/narconet/syncpaths`, `/exclusions`, `/hashes`, `/mods`, and fetch gives the same status as any file that is not shared.
  - `Others_Do_Not_After_An_Admin_Filled_The_Cache`: admin first, then the same theory.
  - `A_Mod_That_Is_A_Sync_Path_Is_Withheld_Too`: `syncPaths` also lists `BepInEx/plugins/AdminTool` and `BepInEx/plugins/AdminTool/Tool.dll`.
  - `Profiles_Lists_Only_What_A_Client_May_Ask_For`: `["headless"]`.
- [ ] **Step 3:** Run both classes. Expected: does not compile.
- [ ] **Step 4:** Change the emitter and generate the server API again. Implement. The walk (`GetFilesInDirectoryAsync`) and `IsListedUnder` ask `IsWithheld` with the canonical path, beside their exclusion check. `ComputeHashesAsync` gets the `ResolvedProfile` instead of its separate parts. If `/narconet/mods` does not go through this walk, it filters with `IsWithheld` as well.
- [ ] **Step 5:** Run both classes, then all C# tests. Expected: only the two known failures.
- [ ] **Step 6:** Commit `keep a group's mods from everyone else`.

### Task 4: Tell the client

**Files:** Modify `openapi/narconet.yaml`, `NarcoNet.Utilities/ModFile.cs`, `Services/SyncService.cs`, `Services/NarcoNetHttpListener.cs`. Create `Services/ServerIdentity.cs`. Generated: server and Go API. Test: `Integration/GroupContractTests.cs`.

**Interfaces — Produces** (used by Tasks 5 to 7):

```csharp
public record ModFile(string Hash, bool Directory = false, bool Group = false, int Once = 0);
```

- `Group`: this file is only for the client's group. `Once`: 0 means always match; 1 or more is the round of a first-time file. Both optional in the contract, left out when `false` or `0`.
- Response header `narconet-player`: `known` or `unknown`. It is `unknown` too for a client that is gated as too old, since its listing is not complete.
- Response header `narconet-server-id`: a GUID, made once in `data/server-id.txt` of the server mod.

- [ ] **Step 1: Write the failing tests:** `Marks_Group_Files`; `Marks_First_Time_Files_With_Their_Round`; `A_Profile_Changes_First_Time_Rules` (`add` and `remove`); `An_Ordinary_File_Has_No_Marks` (the JSON has neither name); `Says_Whether_It_Knows_The_Player`; `A_Client_That_Is_Too_Old_Is_Unknown`; `The_Server_Id_Survives_A_Restart`; `A_File_That_Changes_Rule_Is_Marked_Anew_For_Each_Profile` (same path, first-time for one profile, always for the other, both orders of asking).
- [ ] **Step 2:** Run `--filter GroupContractTests`. Expected: does not compile.
- [ ] **Step 3:** Edit the contract, including its sentence that every endpoint is anonymous. Generate both APIs. Implement. If two patterns match a file, the higher round counts.
- [ ] **Step 4:** Run all C# tests and `go build ./internal/...`. Expected: only the known failures, Go builds.
- [ ] **Step 5:** Commit `mark group and first-time files in the listing`.

### Task 5: Client rules, without the game

**Files:** Create `NarcoNet/Delivered.cs`, `NarcoNet/ListingRules.cs`. Test: `NarcoNet.Tests/Services/ListingRulesTests.cs`.

**Interfaces — Produces:**

```csharp
/// NarcoNet_Data/Delivered.json, shared with the Go client:
/// { "servers": { "<id>": { "once": { "<path>": <round> }, "group": [ "<path>" ] } } }
public sealed class Delivered
{
    public static Delivered Load(string path, Action<string> report, out bool readable);   // missing: empty and readable
    public static void Save(string path, Delivered record, Action<string> report);         // temporary file, then swapped
    public int RoundOf(string server, string file);
    public void SetRound(string server, string file, int round);
    public IReadOnlyList<string> GroupFiles(string server);
    public void SetGroupFiles(string server, IEnumerable<string> files);
}

public static class ListingRules
{
    public const string GroupPath = "NarcoNet: group files";

    /// Changes both listings before they are compared. Returns group files to remove, which exist on disk.
    public static List<string> Apply(SyncPathModFiles local, SyncPathModFiles remote, Delivered record,
        string server, bool playerKnown, bool recordReadable, Func<string, bool> existsOnDisk);

    /// Called when a sync has finished. fetched holds the files that were downloaded.
    public static void Note(SyncPathModFiles remote, IReadOnlySet<string> fetched, Delivered record,
        string server, bool playerKnown);
}
```

Rules, for one file and server:

- First-time, `Once` = r. The round the player has is the noted one, but at least 1 if the file is on disk. If r is higher, nothing changes, so it is fetched. Otherwise: on disk, the remote hash is set to the local one; not on disk, the remote entry is removed.
- A local file with a noted round that the server no longer lists is taken out of the local listing.
- A noted group file that the server does not list: known player, taken out of the local listing and returned for removal; unknown player, taken out of the local listing only.
- `Note` sets a round only for a file that was fetched or is on disk under this rule. For a known player it replaces the group list with what is listed now. For an unknown one it only adds.
- If the record cannot be read, first-time files that exist stay, missing ones are not fetched, and nothing is removed as a group file.

- [ ] **Step 1: Write the failing tests**, one per rule above and: `A_Changed_File_Is_Not_An_Update`, `A_Deleted_File_Does_Not_Come_Back`, `A_New_Player_Gets_It`, `A_Player_Who_Has_It_Keeps_Theirs`, `A_Higher_Round_Replaces_It_Once`, `A_Declined_File_Is_Offered_Again`, `Two_Servers_Do_Not_Share_Notes`, `A_Former_Admin_Loses_The_Mod`, `An_Admin_Keeps_It_When_The_Server_Does_Not_Know_Them`, `A_File_That_Became_Always_Match_Is_Updated`, `Paths_Compare_Without_Regard_To_Case`, `A_Damaged_Record_Changes_Nothing`. Each runs `Apply`, then `Sync.CompareModFiles`, and asserts added, updated and removed files.
- [ ] **Step 2:** Run `--filter ListingRulesTests`. Expected: does not compile.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run the class. Expected: PASS.
- [ ] **Step 5:** Commit `leave first-time files to the player`.

### Task 6: Use the rules in the plugin

**Files:** Modify `NarcoNet/ServerModule.cs`, `NarcoNet/NarcoPlugin.cs`, `NarcoNet/PendingUpdateManifest.cs`, `NarcoNet.Utilities/NarcoNetConstants.cs`, `Directory.Build.props`. Test: `NarcoNet.Tests/Services/ServerModuleTests.cs`, `Unit/ClientCompatibilityTests.cs`.

**Interfaces**
- Consumes: Tasks 4 and 5.
- Produces: `ServerModule(string pluginVersion, string? profile = null, string? playerId = null)`, `bool PlayerKnown`, `string ServerId`.

- [ ] **Step 1: Write the failing tests:** `Sends_The_Player_Id_As_SPT_Does`: header `Cookie: PHPSESSID=<id>` on JSON requests and on downloads; `Sends_No_Cookie_Without_An_Id`; `Reads_The_Player_And_Server_Headers`; `A_Server_Without_The_Headers_Does_Not_Know_The_Player`; 2.0.0 is too old, 2.1.0 is not.
- [ ] **Step 2:** Run both classes. Expected: does not compile.
- [ ] **Step 3: Implement.**
  - `HttpClientHandler.UseCookies = false`, otherwise .NET drops the header. The ID is `RequestHandler.SessionId`.
  - Call `ListingRules.Apply` after `FilterRemoteModFiles`. Files to remove go under `new SyncPath(ListingRules.GroupPath, Name: "Mods you no longer have access to", Enforced: true)`, added to `_uninstalling` with an owner check that accepts them. An enforced, uninstalled path is already removed whatever "Delete Removed Files" says, and is exempt from the full-wipe guard.
  - Call `ListingRules.Note` in `SaveInstalledRecord`, with the files that were really fetched. `SkipUpdatingMods` passes the enforced ones only.
  - Skip both for a server without `narconet-server-id`.
  - Set both versions to 2.1.0.
- [ ] **Step 4:** Run all C# tests. Expected: only the two known failures.
- [ ] **Step 5:** Commit `sync as the player who is signed in`.

### Task 7: The standalone client

**Files:** Create `NarcoNetGo/internal/listing/listing.go`, `internal/installed/delivered.go`. Modify `internal/client/client.go`, `internal/runner/options.go`, `run.go`, `compat.go`, `cmd/narconetgui/sync.go`. Test: `internal/listing/listing_test.go`, `internal/runner/groups_test.go`.

**Interfaces**
- Consumes: the file format of Task 5 and the headers of Task 4.
- Produces: `listing.Apply` and `listing.Note` with the rules of Task 5; option `--player`, env `NARCONET_PLAYER`, "SPT profile ID, to get the mods of your group."; `client.Options.PlayerID`, `Client.PlayerKnown() bool`, `Client.ServerID() string`.

- [ ] **Step 1: Write the failing tests:** the test cases of Task 5 in Go; `TestReadsWhatTheGameClientWrote`, with a `Delivered.json` as a literal string; `TestWithoutAPlayerNothingOfAGroupIsRemoved`, a whole run against `httptest`.
- [ ] **Step 2:** Run `go test ./internal/listing ./internal/runner`. Expected: does not compile.
- [ ] **Step 3:** Implement. Group files to remove become a `PathPlan` with an enforced sync path and `Uninstalling: true`. Set the lowest version to 2.1.0.
- [ ] **Step 4:** Run `go test ./internal/...` and `go vet ./internal/...`. Expected: only the three known failures.
- [ ] **Step 5:** Commit `groups and first-time files in the standalone client`.

### Task 8: Explain it and try it for real

**Files:** Modify `README.md`, `NarcoNet.Server/Config/header.yaml`, `Config/profiles.yaml`. Create `changes/groups.feature.md`, `changes/first-time-files.feature.md`. Test: `Services/SampleConfigTests.cs`.

- [ ] **Step 1:** Add commented examples of `firstTime` and an `admin` profile, with the difference between `only` and an exclusion, and the limit that a profile ID is not a password. Test `The_Examples_Work_When_Uncommented`: take the comment marks away, load, assert the group and the rule.
- [ ] **Step 2:** Run all C# and Go tests, at the same time. Expected: only the known failures.
- [ ] **Step 3: Test against a real SPT 5.0 server** in a copy, never in `H:\SPT5` or `D:\SPT5` themselves. With the standalone client and two game folders in the scratchpad: an admin gets the mod; an ordinary player does not; after the admin is taken out of `adminIds`, the mod is removed; a changed first-time file stays; `round: 2` replaces it once.
- [ ] **Step 4: In the game:** start once as an admin, and check in the server's log that the player was recognised. This shows that `RequestHandler.SessionId` is there when NarcoNet starts.
- [ ] **Step 5:** Commit `document groups and first-time files`. Show the user the result. Installing it on the real server, pushing and releasing are the user's decisions.
