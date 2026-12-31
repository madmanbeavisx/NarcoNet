# Groups, first-time files and settings in NarcoNet

Date: 2026-12-31. Status: **approved by the user on 2026-12-31**.

Marks: **[user]** is what the user asked for or decided. **[call]** is a decision made while writing, which the user can change.

## Why

NarcoNet compares whole files, and gives every player the same ones. When a player changes a setting in a synced file, the file differs from the server's, so it is fetched again and the change is lost. Admins also cannot get mods or settings that other players do not get.

## Goals

- Mods, files and settings per group of players, for example admin mods and settings for admins [user].
- Some settings are strictly enforced. Others are starting values that the player can change later [user].
- Some files are sent only the first time, as initial settings [user].
- The server owner controls which mods and settings players see in the F12 menu, and which they can change there [user].
- A player's own changes never cause a sync or a restart [user].

## Not goals

- Stopping cheaters. A player can remove NarcoNet or change their own files.
- Switching a mod off through the F12 menu. A group that should not run a mod does not get it.
- Locking single values inside files that are not BepInEx `.cfg` files. Those are handled as whole files.

## It has failed if

- a player loses a setting or file that was theirs to change;
- a player who is not an admin is offered, or can download, an admin mod;
- an admin loses admin mods because the server could not tell who was asking;
- a mistake in NarcoNet keeps the game from starting;
- a config that works today behaves differently after the update.

## Approaches

1. **All of it in NarcoNet, with SPT Server Manager as the editor.** Mods and settings follow the same groups, and it works on servers without the manager. All players need the new NarcoNet. **Chosen**: the user asked for the change in NarcoNet, was told on 2026-12-31 that this is the plan, and did not object.
2. **Extend the manager's Server Settings plugin.** Less work, as it already locks settings and gives starting values. But mods would be grouped in NarcoNet and settings in the manager, and the two could disagree.
3. **Only add file lists to NarcoNet's profiles.** Least work, but whole files cannot lock one value and leave the rest to the player, which is the actual problem.

## What the server owner writes

Groups use the `profiles:` section that `config.yaml` already has:

```yaml
firstTime:                          # new: sent once, then the player's own
  - BepInEx/plugins/SAIN/Presets/**

profiles:
  headless:                         # as today
    exclusions: { add: [ ... ] }

  admin:
    fikaAdmins: true                # everyone in Fika's adminIds
    members: [ 0123456789abcdef01234567 ]   # and these SPT profile IDs
    only:                           # nobody else gets these
      - BepInEx/plugins/SomeAdminTool
```

Settings are in a new file beside it, `settings.yaml`:

```yaml
everyone:
  com.mpstark.dynamicmaps.cfg:
    "2. Dynamic Markers":
      Show Boss Markers: { value: false, rule: locked }
      Icon size:         { value: 1.2,   rule: start }
  some.mod.cfg: { f12: hidden }     # the whole mod

admin:                              # only the differences
  com.mpstark.dynamicmaps.cfg:
    "2. Dynamic Markers":
      Show Boss Markers: { value: true, rule: start }
  some.mod.cfg: { f12: shown }
```

A config without the new keys works exactly as before.

## Groups

- A profile with `fikaAdmins` or `members` is given by the **server**. A client that asks for it by name does not get it.
- A profile without them, such as `headless`, is still chosen by the client, as today.
- The client sends its SPT profile ID in the way SPT's own requests do (the `PHPSESSID` cookie). SPT passes it to NarcoNet's request handler, which ignores it today. An ID that has no profile on the server counts as unknown.
- A headless client gets `headless`, whatever else it is in. Otherwise a player gets the first matching profile in the file [call]. One player has one group, because merging several makes it hard to see why someone gets a file.
- Fika's list is read from its settings file and followed when it changes. Fika is not required. If the file is missing or damaged, the last list that could be read is used. Without one, nobody is an admin through it, every player that no other rule covers counts as unknown, and the log says so.
- **The limit:** an SPT profile ID is an identifier and not a password. This keeps admin mods away from ordinary players. It does not stop somebody who knows an admin's ID and forges requests. The readme says so.

### `only`

- For everyone outside the group the file is not listed, not named and not downloadable. The check is in the place that decides both lists and downloads.
- This is different from `exclusions`, which tell the client to leave its copy alone. With an exclusion, a former admin would keep the mod.
- The client notes which files it got through a group. If the server later knows the player and no longer lists them, they are removed, even if "Delete Removed Files" is off or the player's own exclusions cover them.
- If the server does **not** know who is asking, nothing that came through a group is removed.

## Files

| Rule | What the player gets |
|---|---|
| Always match (default) | The server's copy each time, as today |
| First time only | One copy, and then it is the player's |
| Player's own | Never sent, changed or deleted: an exclusion, as today |

For first-time files:

- If the player already has the file, theirs stays. This includes files that were synced before the rule was set.
- `NarcoNet_Data/Delivered.json` notes what was given, for each server. A changed or deleted file does not come back.
- They are never updated or removed, even if the server's copy goes. If a mod is removed, its first-time files stay behind.
- "Send again" raises a number (`round`) for that file in `config.yaml`. Each player's copy is then replaced once.
- The rule can differ per profile.

## Settings

| Rule | What the player gets |
|---|---|
| `locked` | The server's value at every start. A change during play is put back at once. |
| `start` | The value one time, also for players who already have the mod. Then it is theirs. |
| not listed | Nothing is sent or touched. |

- `/narconet/settings` returns only the rules for the player who asks. Values for admins are not visible to others.
- A `.cfg` with rules is not also compared as a whole file. If it is covered by a synced path, the rules win and the log says so once.
- A new **patcher** writes the values before any mod loads, because many mods read a setting only once. It uses the rules from the last sync, stored separately for each server and SPT profile. The launcher passes both to the game, so using another account on the same PC does not apply the wrong rules.
- After a sync, new rules are also applied to the running game. A restart is asked for only when the owner's change altered a value on this PC, never because of something the player changed.
- The code that reads `.cfg` files, applies values and puts them back already exists in the manager's Server Settings and is moved here with its tests.
- Every step catches its own errors, logs one clear line and goes on. Damaged rules mean that nothing is changed.

## The F12 menu

| `f12` | What the player sees |
|---|---|
| `shown` | As the mod made it |
| `greyed` | Visible with its value, but cannot be changed |
| `hidden` | Not in the menu |

- A `locked` setting is `greyed` unless something else is written [call].
- `hidden` works for one setting or for a whole mod.
- **Tested in the real game on 2026-12-31** with SPT's own F12 menu (Configuration Manager 19.0.0), see `2026-12-31-f12-test.png`:
  - Hiding works for one setting and for a whole mod, with the mark `"Hidden"`.
  - The mark "read only" alone changes nothing that the player can see. So a `greyed` setting is drawn by NarcoNet: its value as grey text with "(set by the server)", and no Reset button. This works too.
  - The marks are added after all mods have loaded, by giving the setting a new description object. Its old one must not be changed: settings without a description share one object, so a mark there would hit them all.
- IntegratedConfigurationManager, a second menu that some players have, contains the read-only mark. No "browsable" mark was found in it, so hidden settings may still show there. A locked value is put back in any menu.
- Hiding something in the menu does not protect the `.cfg` file. Only `locked` does.

## "Heuristic" suggestions

When a `.cfg` is opened in the manager, it suggests a rule for each setting: key bindings, window positions, colours and volumes as the player's own, and the rest without a suggestion [call]. A suggestion does nothing until the owner accepts it. NarcoNet never guesses by itself, since a wrong guess would overwrite someone's settings.

## The other parts

- **Standalone client (`NarcoNetGo`)**: it uses the same records and must know first-time files, group files and the new answers. It takes the SPT profile ID as an option. Without one it counts as unknown, so it does not remove an admin's mods. It stores the setting rules for the patcher and does not apply them itself.
- **Older clients**: the lowest accepted version is raised. Where the server is able to send the plugin, NarcoNet already gives older clients only its own update.
- **Self-update**: the patcher is in a second folder, `BepInEx/patchers/MadManBeavis-NarcoNet`. NarcoNet's own update and its protection against deleting itself must cover both folders.
- **SPT Server Manager** (second step, with its own plan):
  - The Client mods tab gets a choice of group, the file rules and the F12 choices, and writes NarcoNet's files.
  - Server Settings is still used on servers without the new NarcoNet. With it, the manager stops sending Server Settings, and NarcoNet removes it from players.
  - NarcoNet takes over `ServerSettings.received.json` once, and the manager hands over its server ID and counts, so nobody is given starting values a second time.
  - The player pack holds only what everyone gets, because anybody with the link can open it.

## Order of work

1. **Test in the game** of the F12 menu. Done on 2026-12-31, it works.
2. Groups and `only`, on the server and in both clients.
3. First-time files.
4. Settings, with the patcher.
5. F12 rules.
6. The manager, as its own project.

Steps 2 and 3 are useful without the later ones and can be released first.

## Testing

- Unit tests: who gets which profile (header against membership, unknown ID, headless, broken Fika file), the first-time rules, both kinds of removal, and settings per group.
- Request tests: a player cannot list, name or download an `only` file, also not by asking for the profile by name.
- The same cases for the C# and the Go client, and the existing tests with an unchanged config.
- In the game: an ordinary player, an admin, an admin who is then removed from the list, two accounts on one PC, a player with own settings, and a Fika headless.

## Practical

- A new branch from `fix/fetch-exclusions`, so that merge request 2 stays as it is. `spt5` is never pushed to GitLab.
- Whether this is offered to the original project is the user's decision, after it works.

## Left to the builder

Names of classes and records, the exact form of the new answers in `openapi/narconet.yaml`, and the wording of log lines.
