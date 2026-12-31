# Changelog

<!-- towncrier release notes start -->

## [2.2.1] - 2026-12-31

### Bug Fixes

- Removing a mod also removes the folders it leaves empty. They used to stay behind, so the update window came back at every start until it was accepted once more, and with the default config the log said "REFUSING TO DELETE" each time. This showed up most for players who had the Server Settings plugin before. Folders that 2.2.0 left from that plugin are cleaned up at the next start, without asking.

## [2.2.0] - 2026-12-31

### Features

- Files listed under `firstTime` in `config.yaml` are given to each player once, for starting settings. What the player changes afterwards stays, and a file they delete does not come back. Raise the entry's `round` to replace everyone's copy once. Clients older than 2.2.0 do not get these files, and keep the ones they have.
- Some mods and settings can now go to one group of players only. Make a profile with `fikaAdmins: true`, a list of `members`, or both, and name its files under `only`. Everyone else is not offered them and cannot download them, and a player who leaves the group loses them at their next start. Players have to update to 2.2.0 to get their group's files. Older clients update themselves only if your server shares the NarcoNet plugin, which the default config does not; otherwise update them by hand. The standalone client needs `--player <profile ID>` to get a group's files.
- The server can now decide about single settings of client mods, in a new `settings.yaml`. A `locked` setting has your value at every start and is put back when a player changes it. A `start` value is given once and is then the player's own. Everything else in the file stays as the player has it, and each group can have its own rules. `settings.yaml.sample` explains it. NarcoNet's client files now include a small patcher in `BepInEx/patchers/MadManBeavis-NarcoNet`, so install both folders.
- You choose what players see in the F12 menu: with `f12` in `settings.yaml`, a setting or a whole mod is `shown`, `greyed` or `hidden`, for everyone or for one group. Locked settings are greyed unless you write something else.
- NarcoNet now runs on SPT 5.0. This release needs SPT 5.0 on both the server and the clients; stay on 1.9.x for SPT 4.1. Update the server mod and every client's plugin by hand this once, since a 4.1 install cannot be synced up to 5.0.


### Bug Fixes

- The server refuses to hand out files that `config.yaml` excludes. Until now they were only left off the list, and anyone who could reach the server could still download one by asking for it by name, without signing in. That included the upload key, which allows installing mods on the server. If your server ever ran with `upload` enabled, delete `data/upload-key.txt` in NarcoNet's mod folder and restart to get a new key. NarcoNet's own `data` folder is now never shared, whatever the config says.
- Fika's server settings (`fika-server/assets/configs`), which hold its API key, are never shared, whatever `config.yaml` says. If your config lists `SPT_Runtime/user/mods`, even with `enabled: false`, anyone who could reach the server could download them, so change Fika's API key after updating.


### Improvements

- New configs no longer offer server mods (`SPT_Runtime/user/mods`) to players. Players joining a server do not run them, and their settings files can hold passwords. The entry is still in the config, commented out, for anyone who wants it. Existing configs are not changed: remove or comment out the entry yourself if you do not need it.
- SPT's own client files, which moved to `BepInEx/plugins/sptushonka` in 5.0, are never synced or deleted, whatever `config.yaml` says. A config carried over from SPT 4.1 only excludes the old folder.
- Uploading a mod warns when its client plugin was built for SPT 4.x, because 5.0 will not load it.


### Removals

- The config template no longer offers the DynamicMaps files under `EscapeFromTarkov_Data/Managed`, and they are no longer added to existing configs. SPT 5.0's game has no such folder. If your `config.yaml` still lists them, remove those entries.

## [1.9.5] - 2026-11-24

### Bug Fixes

- The Linux sync tool works when a synced folder, such as `SPT_Runtime/user/mods`, is a symbolic link to a folder elsewhere, instead of stopping with "hashing the install: read …: is a directory". Links are followed the way the in-game client already follows them, and a link to a folder is never deleted during a sync.

## [1.9.4] - 2026-11-23

### Bug Fixes

- The Linux AppImage opens on KDE Plasma Wayland again instead of crashing at startup with a segmentation fault (and doing nothing when started from the desktop). The GTK it bundles cannot open a native Wayland window on recent KWin, so the AppImage now runs through XWayland by default; a `GDK_BACKEND` you set yourself is still respected. It also no longer stops with "bwrap: Can't mkdir parents … Read-only file system" on systems with bubblewrap installed.

## [1.9.3] - 2026-11-22

### Bug Fixes

- The Linux AppImage finds the game install it sits in, instead of stopping with "could not find the game install above /tmp/.mount_…". A desktop shortcut made from it now points at the AppImage file rather than its temporary mount, which disappears once the window closes.
- The Linux AppImage no longer forces the X11 backend: on a Wayland desktop it opens as a native Wayland window, falling back to X11, and a `GDK_BACKEND` you set yourself is respected. Forcing X11 is the likely cause of the window crashing at startup on KDE Wayland.
- When every pending update is enforced, the update window now shows with a single Continue button. The game used to dim and stop taking mouse input instead, with no way past it.
- The F12 tooltip and the client config now say that unticking a sync path uninstalls the files NarcoNet installed there on the next launch (unless Delete Removed Files is off). They used to say those files were left in place.
- The F12 menu shows each sync path under its name from `config.yaml`, and a path the server pins is shown as such instead of with a checkbox. Unticking a pinned path used to stop it syncing and uninstall it; it is now always synced, including on installs that had already unticked one.

## [1.9.2] - 2026-10-11

### Bug Fixes

- An exclusion now covers the path it names and everything under it, not every name starting with it: `BepInEx/plugins/spt` no longer withholds `SPTHelloWorld`. Write `spt*` to cover those too.
- After NarcoNet shows its update window, the game keeps its in-raid notifications and their sound (looting and treatment experience, Boss Notifier, Fika revives...), and the post-raid statistics screen opens again instead of soft-locking until a restart. NarcoNet used to switch the game's own interface off behind its windows, which the game never recovered from in that session. It now dims it instead.

## [1.9.1] - 2026-09-15

### Bug Fixes

- Mod files with very long paths download and hash on Windows instead of failing with "Could not find a part of the path".

## [1.9.0] - 2026-09-07

### Bug Fixes

- Files a mod keeps open for writing, such as Raid Review's raid database, are hashed and served instead of failing the request for the mod list.
- A file the server cannot read is advertised without a hash and left alone by clients, rather than emptying the mod list for everyone.


### Improvements

- New configs exclude Raid Review's `data` folder, which holds the host's own raid history and changes on every raid.

## [1.8.0] - 2026-09-01

### Features

- The uploader warns when a mod needs a plugin nothing on the server provides, counting the rest of the drop as well as what is already installed.
- Reopen the window where it was. Keep geometry.


### Bug Fixes

- An out-of-date client no longer empties the served file list for every other client on its profile, which could make them delete their synced mods.
- The sync tab no longer says the game install is not found when only the server is unreachable.
- Uploading several archives at once now works.

## [1.7.0] - 2026-08-27

### Features

- A sync path can be `enabled: auto`, which syncs it when the server has the files behind it and leaves it alone when it does not — the shipped DynamicMaps entries now use it, so nothing has to be switched on by hand.


### Bug Fixes

- A sync path deleted from the config is no longer advertised as retired when the server never had files behind it, which had every client running an uninstall pass over nothing for 30 days.


### Improvements

- A config written before the DynamicMaps sync paths existed gets them added once, so a server that already runs stops shipping the mod half-installed without its admin reading a changelog.

## [1.6.0] - 2026-08-27

### Features

- A desktop window shows what a server has installed — mods with the versions the game itself reads — and lets an admin holding the upload key install more by dropping archives on it.
- The window can sync, asking the same question the in-game client asks, and takes `--server-name` so one shortcut per server works as it does for the console client.
- The Linux desktop window is published beside each release as its own download, so the mod zip stays small for the Windows players who do not need it.
- The window reads the versions installed on this machine and marks the mods whose copy differs from the server's.
- Mods can be installed from the NarcoNet client instead of scp: enable `upload` in the server config, and the server mints a key, checks each archive it is sent, and reports what it would write before anything is installed.
- The GUI refuses an archive laid out for somewhere the server will not write — an old `SPT/` folder, a path climbing out — before uploading it.
- New `strictPaths` config option refuses to sync while two files on the server differ only in case, instead of serving one and warning.
- The GUI checks an archive against the server's SPT before uploading it, so an incompatible mod is refused without spending the transfer.
- An upload reports any assembly this SPT would refuse to load, checked against what each dll declares before anything is installed.
- Hovering a mod's version or side says which file the number came from, and what "client" and "server" mean.


### Bug Fixes

- Two files on a Linux server whose paths differ only in case no longer make clients re-download one of them on roughly every other launch; the server serves the first by ordinal order and warns, naming both spellings and which one clients get.
- Server mods report the version they declare through `IModMetadata`, which is the one SPT reports, instead of the assembly version most mods never set.
- Transient to be deleted files will not be served by narconet server
- The Windows window carries its icon and version like the sync client does
- A sync that could not apply everything says so and shows the files, instead of reporting "In step with the server".
- Reading an archive to check compatibility is bounded, and a read that stops at its bounds is reported as unchecked rather than as nothing wrong.
- A download which hash does not match asks the server again, so a file edited since the listing installs instead of failing every retry.
- An upload whose folders are spelled differently from the game — `bepinex/plugins` — is refused on a case-sensitive server instead of landing where nothing reads it.


### Improvements

- The sync screen shows which install, server and settings a run is working against in a panel of its own, instead of as the first lines of a scrolling log.
- The sync screen fixes its buttons to the bottom and scrolls only the file list, so the window no longer has a scrollbar of its own.
- The sync confirm lists every file, and the sync log moves to a side panel opened from a rail on the right.
- The side panel is a system panel: syncpoints, last sync summary, and run log.
- GUI upload indicates the step it is on, and shows a progress bar while checking the archive locally and while sending it.


### Miscellaneous

- CI builds the release using mise tasks.
- The Windows window now ships in the release zip.

## [1.5.2] - 2026-08-23

### Bug Fixes

- `--chown` / `NARCONET_CHOWN` now covers `NarcoNet_Data/InstalledFiles.json` and the folder holding it. A syncer running as root left that one file root-owned and, because it is rewritten in place, it stayed that way — unmanageable from the host.


### Improvements

- A container that already runs as the user named in `PUID`/`PGID` no longer attempts to hand files over to itself, and one that runs as someone else without being root now says so once at startup instead of failing on every file.

## [1.5.1] - 2026-08-23

### Features

- The server writes `config.yaml.sample` next to your config on every start — the full documented defaults for the version you have installed. Your `config.yaml` is never overwritten, so this is how you see options added by a later release.
- The generated config now shows how to sync mod settings from `BepInEx/config`, commented out, with both the per-file and whole-folder forms. It was always possible; nothing said so.

## [1.5.0] - 2026-08-23

### Features

- A sync path with `enabled: false` is now offered to players as an unticked
  entry in the F12 menu instead of being withheld entirely, so an admin can make
  a mod available without imposing it.
  Its files stay attributed to it rather than being picked up by an enclosing
  path, so nobody receives them until they ask.
  Comment a path out to withhold it completely.

  New per-path `optional: true` for the opposite case: synced by default,
  but the player may untick it.

  Unticking a path stops it syncing; files already installed are left alone.
- Unticking a sync path now uninstalls it. Only files NarcoNet installed are
  removed — anything you put there yourself stays, and a path NarcoNet never
  synced is left untouched.

  A mod deleted from the server config and from disk is now uninstalled
  from clients as they connect, for 30 days after it was last served.
  Previously it stayed on every client that already had it.

  NarcoNet records what it installed in `NarcoNet_Data/InstalledFiles.json`.
  Deleting it means a later uninstall leaves those files in place; it never
  causes a deletion.
- A client older than 1.2.0 is served the NarcoNet plugin and nothing else, so it updates itself and restarts

  A server holding no copy of the plugin, or excluding it, keeps serving such clients normally and says why, rather than leaving them unable to sync or update.


### Bug Fixes

- An interrupted download no longer leaves a truncated file in the game folder — the in-game client now writes beside the destination and renames over it once the file is complete, as the standalone client already did.
- A file the server names in its hash listing is now refused if it resolves outside the game folder, instead of being written or deleted wherever it pointed.

  The standalone client now also refuses a sync path list that leaves the install, which the in-game client already did.
- Exclusion patterns naming a folder with punctuation in it now work.

  A pattern written with backslashes (`BepInEx\plugins`) is now rejected with a message saying so.
- Hashes are recomputed at least once a minute even if the file watcher never reports a change, so a server on a Docker bind mount no longer serves the same stale file list until it is restarted.

  An enforced sync path that is not enabled by default is now watched for changes like any other.
- A server syncing a path that covers `NarcoNet_Data` no longer deletes the client's own state there — its record of what it installed, staged updates, and the player's exclusion list. The folder is off-limits at both ends, and the server says so at startup if a sync path reaches it.
- Renaming a sync path in the server config no longer resets that toggle for every player — F12 choices are stored under the path now, and an existing choice is carried across on the next start.

  An enforced sync path is drawn in the F12 menu as a line of text with no checkbox (no choice).
- A downloaded file is now checked against the hash the server advertised before it is installed, and retried instead of applied if it does not match.

  The standalone client no longer produces a corrupt file when a download fails partway and is retried.


### Improvements

- Hashing reads a file in chunks instead of loading all of it into memory, so a mod bundle over 2 GB no longer fails outright and the server's memory use no longer scales with the size of the files it is hashing.

## [1.4.4] - 2026-08-22

### Features

- NarcoNetSync chowns the files it creates to the right user. A headless container runs the game as root. The Linux build now sets the owner of every file and directory it creates.

  Resolution order:
    1. --chown 1022:1022
    2. NARCONET_CHOWN=1022:1022
    3. PUID / PGID (the env vars https://github.com/zhliau/fika-headless-docker uses)
    4. nothing set - unchanged behaviour


### Bug Fixes

- An excluded folder is no longer recreated on every client.
- A file that appeared after the comparison is no longer deleted along with its folder.


### Improvements

- A generated config template now excludes `BepInEx/plugins/SAIN/EditorDefaults.json`

## [1.4.3] - 2026-08-21

### Bug Fixes

- Fika headless sync. Disable UI to make NarcoNet work with the headless.

## [1.4.2] - 2026-08-21

### Features

- **Exclusions can be written on the sync path they belong to**, instead of in the shared list at the bottom of the config:

  ```yaml
  syncPaths:
    - name: "(Optional) Server mods"
      path: SPT_Runtime/user/mods
      enabled: true
      exclusions:
        - fika-server/cache
        - "**/logs"
  ```

  Each entry gets the sync path put in front of it, and wildcards keep their usual meaning below that point. `**/logs` above matches a `logs` folder at any depth under `SPT_Runtime/user/mods` — `mod1/logs`, `mod1/src/logs`, and `logs` at the top of it — while a `logs` folder outside that path, say `BepInEx/plugins/mod1/logs`, is not matched. It is exactly the pattern `SPT_Runtime/user/mods/**/logs` in the shared list, only written where it belongs.

  Anything already spelled out in full (`SPT_Runtime/user/mods/fika-server/cache`) is left as it is, so entries can be moved between the two places without rewriting them. The shared `exclusions:` section is unchanged, and clients still receive one flat list.

  A profile's `syncPaths.add` accepts the same thing. Note that a profile removing an exclusion with `exclusions.remove` must name it the way it ends up — with the sync path in front.


### Bug Fixes

- **A server syncing `SPT_Runtime/user/mods` no longer pushes NarcoNet's own diagnostic dump to every client.** `data/NarcoNet_KnownFiles*.txt` is stamped with a generation time, so it changed on every hash computation and every client downloaded it again — in a path that can ask them to restart. It and the `config.*.bak` backups are now excluded automatically, under whatever name the mod folder actually has, so existing configs are covered without being edited. Excluding them yourself, in any spelling, still wins.

  The same dump also **kept the server's hash cache permanently cold**: it is written inside the watched mod folder, so each computation invalidated the cache it had just filled, and every client request re-hashed the whole tree. The file watcher now ignores NarcoNet's own diagnostics folder.


### Improvements

- **Built against SPT 4.1.3.** SPT 4.1.3 republished its NuGet packages as `SPTushonka.*` instead of `SPTarkov.*`; only the package names changed, so nothing in NarcoNet moved with them. Verified end to end against a real 4.1.3 server.

  Nothing 4.1.3 changed affects this mod. It uses a small corner of the server API — dependency injection, the mod metadata and the HTTP listener interface — and none of the reworked areas: custom items, extension data, payments, and the thirteen routes that now stream their response are all untouched by NarcoNet, which serves only its own `/narconet/*` endpoints. `HttpRouter.GetResponseAsync`, removed in 4.1.3, was never called.

  The build no longer uses the game's name for its own MSBuild properties: `TarkovManagedDir`, `TarkovDir` and friends are now `GameManagedDir`, `GameDir` and so on, and `TARKOV_DIR` is `GAME_DIR`. Only the game's real folder names and SPT's own namespaces keep it, since those are not ours to rename. If you override any of these when building, use the new names.

## [1.4.1] - 2026-08-19

### Bug Fixes

- A config could tell every client to delete its own NarcoNet. The client plugin installs into `BepInEx/plugins/MadManBeavis-NarcoNet`, which is inside the sync path almost every server uses.

  The shipped config excludes the folder, so a stock server was never affected.


### Improvements

- A Fika headless no longer syncs when the server has no profile for it.

  `NarcoNetSync` also works out on its own that it is running on a raid host, by looking for the Fika headless plugin, so it no longer needs `NARCONET_PROFILE=headless` to be set.

## [1.4.0] - 2026-08-19

### Bug Fixes

- SPT 4.1 renamed the server directory to `SPT_Runtime`, but the official Docker image (`ghcr.io/sp-tushonka/server-csharp`) installs to `/opt/spt`, so from the game root it is called `spt`. A sync path of `SPT_Runtime/user/mods` — what the shipped config template and every Windows install use — pointed at a directory that does not exist there and synced nothing. Client-side paths like `BepInEx/plugins` were unaffected, so the symptom was server mods specifically.

  NarcoNet now works out where it is actually installed and translates for you. Your config file and everything the server sends to clients stay in the Windows spelling (`SPT_Runtime/...`), which is what clients need; only the server's own filesystem access uses the real name.

  Exclusion patterns are translated the same way.


### Improvements

- `NarcoNetSync.exe` now carries the NarcoNet icon and proper file properties on Windows, so it is
  recognisable in Explorer, on the taskbar and on the desktop shortcut it offers to create — rather
  than showing the blank default executable icon.

## [1.3.0] - 2026-08-18

### Features

- **NarcoNetSync — sync before the game starts, and skip the restart.** The in-game client can only compare files once BepInEx has already loaded every plugin, so Windows holds them open and anything that changed server-side has to be staged and applied on a restart. `NarcoNetSync.exe` now ships beside the client plugin in `BepInEx/plugins/MadManBeavis-NarcoNet/`. Run it — double-click, or from a shortcut — before starting the launcher, and it syncs the install while nothing is locked: no staging, no restart prompt. The in-game client then finds nothing outstanding and comes up green.

  It reads the same settings you already have, so there is nothing new to configure: the server from your launcher's list, and your synced-path toggles and "Delete Removed Files" choice from the in-game plugin's own config. If you have several servers set up, it uses the one you last played on; if the launcher has not recorded that yet, it asks which, then offers to put a `NarcoNet Sync (Your Server)` shortcut on your desktop pointing at the same executable with `--server-name` already set. One executable, one shortcut per server, and the one you clicked says which it is. A Fika headless has no launcher at all, and there the address comes from the `SERVER_URL` and `SERVER_PORT` its container is already given — every option can equally be set as a `NARCONET_*` environment variable. Profiles work the same way, including `NARCONET_PROFILE`. It applies any update a previous session staged but never got to, clears `.narconet_old` leftovers, and refuses to empty a sync path the server lists as completely empty — the same guard the in-game client has. `--dry-run` reports what would change without touching anything; `--help` lists the rest. A Linux build ships alongside it for Proton and native installs.

  Under the hood the HTTP contract between client and server is now an OpenAPI document (`openapi/narconet.yaml`) that generates the server's request dispatcher and the Go client's types, and the server serves it at `/narconet/openapi.json` for anyone writing their own client. The exclusion-matching rules are pinned by a corpus both implementations run, and the whole thing is exercised end to end against a real SPT server in Docker.


### Bug Fixes

- The client and server halves declared plugin GUIDs suffixed with `.client` and `.server`, so neither matched `com.madmanbeavis.narconet` — the GUID the mod is registered under on the Forge — and the Forge's mod verification failed both its GUID and version checks. Both halves now declare the registered GUID exactly. Nothing changes in how the mod behaves; the client also moves your existing settings file to its new name on first run, so your synced-path toggles carry over.

## [1.2.1] - 2026-08-15

### Bug Fixes

- Files and directories NarcoNet creates on the server — `config.yaml`, its timestamped backups and the `data/` diagnostics folder — are now group-writable (0664/0775) instead of owner-only (0644/0755). In a container the server runs as its own user, so with the old defaults an administrator could not edit the generated config from outside, even when their account shared the server's group. Where the server runs as root and `PUID`/`PGID` are set, NarcoNet also hands the files it creates to that user rather than leaving them owned by root; if it is running as root with no `PUID`/`PGID` to go on, it now says so once at startup instead of leaving unusable files behind.
- Exclusion patterns are now matched without regard to case, and the shipped headless list has been updated for DynamicMaps' new folder name (`mpstark-dynamicmaps`). Both problems had the same symptom: a pattern naming a folder that no longer exists — or differing only in case, like the shipped `BepInEx/Plugins/NerfBotGrenades.dll` with a capital P — silently matched nothing, which is how a client-only plugin could end up synced to a headless machine. Every other path comparison in NarcoNet was already case-insensitive.
- The known-files diagnostic dump was written next to the server executable. In a container that directory belongs to the image and is not writable by the user the server runs as, so every hash computation produced an access-denied stack trace. It now goes in `data/` inside the mod's own folder, which is writable in every deployment, and a location that cannot be written is reported once rather than on every pass. Syncing itself was never affected.
- **The server served stale file hashes until it was restarted.** The hash cache is invalidated by the file watcher whenever something changes on disk, but the services were registered as transient, so the watcher held its own copy of the sync service and cleared a cache nobody read. Adding, updating or removing a mod on the server therefore never reached clients until the server restarted. If you have ever pushed an update and had clients not receive it, this was almost certainly why.

## [1.2.0] - 2026/08/15

  - ADD: sync profiles. A client can identify itself with the NARCONET_PROFILE
    environment variable — set it per container in docker-compose.yml — and the
    server serves that profile's sync paths and exclusions. A Fika headless with
    no variable set asks for a profile named "headless" automatically, so an
    existing deployment only needs the server config. Profiles are optional; a
    config without a "profiles:" section behaves exactly as before.
  - CHANGED: profiles INHERIT the base syncPaths/exclusions and state only their
    differences, as "add" and "remove" lists, so an exclusion added for everyone
    does not have to be repeated in each profile. Re-adding a path that already
    exists overrides its flags. "default" is reserved as the base configuration.
  - ADD: the config template now ships a "headless" profile, enabled. A Fika
    headless asks for that name automatically, so a brand new server protects a
    headless client without the admin knowing profiles exist. It only ADDS
    exclusions — which sync paths a headless uses stays the admin's decision.
    The list is split into a short required block and a larger set of examples
    to trim; it is the list that used to be compiled into the client plugin, so
    upgrading changes nothing about what a headless syncs.
  - ADD: a config written before profiles existed has the profiles section
    appended to it automatically on startup, so the headless protection reaches
    servers that already exist and not only new ones. The section is appended as
    text and nothing above it is touched — every comment and all your formatting
    survive. The previous file is kept as config.yaml.<timestamp>.bak, so no
    version of your config is ever overwritten. This only ever happens when the
    'profiles' key is completely absent: leaving an empty 'profiles:' key in the
    file is a permanent opt-out. JSON configs are never rewritten.
  - CHANGED: the headless exclusion list compiled into the client plugin is now
    only a fallback for servers that define no profiles. Where a server does
    supply a profile, an Exclusions.json still holding that untouched list is
    cleared so it cannot keep excluding mods the profile wants synced. A file
    with any edits of your own is never modified.
  - ADD: the server logs every configured profile and what it resolves to at
    startup, logs once per profile as clients connect, and warns — naming the
    known profiles — when a client asks for one that does not exist. A client
    that asked for a profile the server did not apply says so in its own log and
    in the diagnostic window. "curl /narconet/profiles" lists the known names.
  - FIX: hashes were cached per sync path with no regard for which client asked.
    Two clients whose exclusions differ would share one cached file list, so
    whichever hashed first decided what the other received.
  - FIX: the hash cache was built from the first request's sync paths and every
    later request was filtered against it, so a client asking for a path the
    first client had disabled received an empty list for it — which reads
    further down as "the server deleted everything here".

## [1.1.0] - 2026/08/14

  - CHANGED: ported to SPT 4.1 (SPTarkov.* packages 4.0.3 -> 4.1.2). This
    release is NOT compatible with SPT 4.0, use 1.0.16 for that.
  - CHANGED: SPT 4.1 renamed the server directory from "SPT" to "SPT_Runtime".
    The config template, its examples and its default exclusions now use
    "SPT_Runtime/user/mods", and the release archive ships the server mod under
    "SPT_Runtime/user/mods/NarcoNet-Server" so it can be extracted over the
    game root as before.
  - CHANGED: configs carried over from SPT 4.0 are NOT supported and not
    rewritten automatically.
    Update your "SPT/..." paths to "SPT_Runtime/..." by hand.
  - ADD: at startup the server now warns for every *enabled* sync path that does
    not exist under the game root, and names the SPT_Runtime rename explicitly
    when that is the cause (including for exclusions still rooted at "SPT/").
  - FIX: a sync path targeting a single file never synced anything. The server
    checked for a directory first and bailed out before it ever looked for a
    file, so the single-file branch was unreachable. The client, the file
    watcher and the download handler all supported single files already.
  - ADD: the config template now ships (disabled) sync paths for the two
    assemblies DynamicMaps installs into EscapeFromTarkov_Data/Managed. Mods
    with files outside BepInEx were previously delivered half-installed —
    plugin without its assemblies — which makes clients fail at startup in
    confusing ways. Enable them once the same files exist on the server.
  - FIX: an update the player accepted could be downloaded and then silently
    thrown away. Restart-required files are staged in PendingUpdates/ and were
    only applied when the player clicked "restart"; closing the game instead
    left them staged, and the next start DELETED them. The client stayed out of
    sync, was prompted again, and could end up stuck before the main menu. They
    are now applied on the next start instead of discarded, with the queued
    directory creations and deletions recorded alongside so nothing is lost.
  - FIX: NarcoNet no longer waits forever for the game UI. If another plugin
    fails during startup the UI may never appear; NarcoNet used to hang there
    silently, which players reported as the game freezing. It now gives up after
    five minutes and says what most likely went wrong.
  - FIX: the leftover-file cleanup scanned the ENTIRE game install recursively,
    on the main thread, before anything else ran. Renamed files only ever exist
    inside sync paths, so it now sweeps just those.
  - ADD: the client refuses to delete every file under a sync path when the
    server advertises no files for it at all — normally a misconfigured server
    rather than a real deletion. Override with "Allow Full Path Wipes".
  - ADD: wildcards in 'syncPaths' are now rejected with an explanation. They
    never worked (only 'exclusions' are patterns) and silently synced nothing.
  - ADD: syncing a whole game-owned directory is now refused outright.
    "EscapeFromTarkov_Data", any directory inside it, and the game root itself
    are rejected with an error naming the single-file alternative. Removals are
    computed as "local files the server does not have", so such a path told
    every client to delete its own game assemblies.
  - CHANGED: the server mod now targets .NET 10 (SPT 4.1 runtime), as do the
    net-core side of NarcoNet.Utilities and the test project
  - CHANGED: server mod metadata now implements IModMetadata (the
    AbstractModMetadata base record was removed in 4.1);
  - CHANGED: IHttpListener now exposes CanHandle(HttpContext) and
    HandleAsync(MongoId, HttpContext, CancellationToken); NarcoNet honors the
    new token by linking it with HttpContext.RequestAborted, so in-flight
    hashing and file downloads abort on a graceful server shutdown as well as
    on a client disconnect
  - CHANGED: client plugin rebuilt against the 4.1 game assemblies
  - REMOVED: the server mod's package.json. leftover from the SPT 3.x

## [1.0.16] - 2026/04/10

  - ADD: more exclusions for the headless client in the exclusion templates
  - ADD: more server exclusions to avoid removing client generated files (those
    are added in the template and will be create in the config file if you start
    your server without a config file)

## [1.0.15] - 2026/04/06

  - FIX: a potential leak when some hasing errors occur because we did not
    catch the errors
  - FIX: a potential issue with reactivating UI elements "blindly" (each frame)
    even it the game was trying to perform a transition and thus hiding our UI
    elements.
  - FIX: in case a hasing error occurs, report it to the game error system and
    signal the plugin as "finished loading".

## [1.0.14] - 2026/04/01

  - FIX: the template config was missing a node and failed to unserialize. Added
    a fix to the template and a migration path for the broken config.

## [1.0.13] - 2026/03/10

  - CHANGE: fix a subtle bug that could occur with overlapping sync paths and
    triggered a bad dedup bug on the client only, ending in removing the files
    because the server only had the files in the narrower sync path
  - CHANGED: use sha256 for file hashing dropping old custom algos: less tricky
    code to maintain and less possible collision. A tad smaller but way safer.

## [1.0.12] - 2026/03/10

  - CHANGED: handle leftover empty dir deletion in one pass without restart
  - CHANGED: added support for the rename strat for Win10 clients (not the
    same exception as windows 11)
  - CHANGED: added support on client to delete folders when needed
  - CHANGED: Added support for server sending empty folders to avoid clients
    deleting them (AmandsSense/sounds)
  - CHANGED: Now all paths start from gameroot, no more "../" and "user" is now
    reached as "SPT/user". A migration path updated the server config and for
    the client Exclusions.json file
  - CHANGED: addressed potential threading issues by using volatiles for safety
  - CHANGED: correct catch for potential exceptions to avoid letting download
    timeout slip through
  - CHANGED: normalize the path separator to / everywhere for easier cross
    plateform support
  - CHANGED: Use same regex/glob implementation on client and server (common lib)
  - CHANGED: Removed the file sampling for big files in favor or full size hash
    slower but more accurate. Reliability first...
  - CHANGE: remove file filtering in http listener (redundant)
  - CHANGED: use constants everywhere instead of hard coded strings
  - CHANGED: remove the migrator system (legacy) and its support file Version.txt
  - CHANGED: remove the old RemovedFiles.json mechanism, not needed anymore
    since we now have a rename then delete special extension files on startup
  - CHANGED: remove the client's previous-state tracking file, that was only
    used for conserving client side server-deleted files. This mechanism is
    possible using the Exclusion.jons file on the client. It will only work
    if the deleted file is not in an enforced path
    (which is the desired outcome).
    This change makes the code slimer and easier to maintain.

## [1.0.11] - 2026/03/09

  - Fixed a bug where client default exclusions for headless would be applied
    on any client thus making DynamicMaps (and some others) impossible to sync
    from server...
  - Removed incremental sync altogether, too brittle too little perf gains

## [1.0.10] - 2026/03/08

  - Long story short: dotnet9 exes don't run on wine headless docker
    so we removed the updater and replaced its use by a simpler strategy,
    when a file is locked (in use) we rename it and the put the new one
    in place with the correct name, then on each startup we remove old
    renamed files which are not used anymore... This strategy works
    on Windows AND in the docker headless. And it also removes the need
    for a specific exe + a manifest file: Simpler is better :p
  - FIXED: use gameroot for all file operations instead of GetCurrentDir
  - CHANGED: normalized all paths so Linux clients work

## [1.0.9] - 2026/03/07

  - FIXED: use a shared HttpClient to avoid the overhead between small files
  - ADDED: GZip compression
  - CHANGED: 64 KB FileStream buffer instead of 4 KB for less IO overhead on
    the server

  - FIXED: Normalized path management to avoid Linux clients (headless or other)
    to redownload all files because of "different path".

## [1.0.8] - 2026/03/07

  - ADDED: a file progress bar to see bytes flowing and make sure something
    is being transfered.

  - CHANGED: exclusion patterns to allow writing dir as "dir/" omitting the "**"
    at the end.

## [1.0.7] - 2026/03/07

  - FIXED: headless openend exclusion file and locked it while running.
  - FIXED: headless reformatted exclusion file when it should only read it.

  - FIXED: client had a fixed timeout even if data was flowing thus being unable
    to successfully download big files (hollywoodfx 1.2Gb)

## [1.0.6] - 2026/03/07

  - CHANGED: Added a FileSystemWatcher to pickup file changes while server is
    running. This allows admins to upload client-only plugins and just restart
    clients without a need to restart server.

  - FIXED: in incremental sync, clients now skip download if local file already has the correct hash
    this occurred when a file was present on client before server added it

  - CHANGED: server now always hashes the files without taking into account
    the size or timestamp. This is a tradeoff of some startup speed vs being
    certain we are 100% correct. I prefer 100% correct vs speed :p

  - FIXED: the client downloaded excluded files before discarding them,
    now it only downloads what it needs

  - FIXED: case sensitivity was not the same on server and client. Now both
    clients and servers will use case sensitive patterns.

## [1.0.5] - 2026/03/07

  - FIXED: a bug where the local exclusions (client side excludes) were not
    respected during the incremental sync (ie: exlusions only worked during the
    first run but never during subsequent runs)

  - Added a dialog to allow client to keep files the server wants to delete while still
    accepting the update

  - Skip-update nagging fix — added WriteNarcoNetData call in SkipUpdatingMods so PreviousSync.json stays current

  - VerifyLocalFiles expansion — renamed from VerifyLocalEnforcedFiles and extended to check ALL sync paths, not just enforced ones

  - Cleaned-up stale reference to non existing file: BepInEx/patchers/MadManBeavis-NarcoNet-Patcher.dll

  - VerifyLocalEnforcedFiles now compares hashes to make sure a local file is valid
    instead of relying on the sole name.

  - Sequence saved before downloads complete (NarcoPlugin.cs)
      - Added _pendingSequence field to defer saving until after SyncMods() completes successfully
      - Removed early SaveSyncState() calls from both incremental and full sync paths
      - Sequence is now saved inside SyncMods() only after all downloads succeed
      - When no downloads needed (UpdateCount == 0), sequence is saved immediately

  - Semaphore leak in download retries (ServerModule.cs)
      - Wrapped the entire retry loop in try/finally to guarantee limiter.Release() on all exit paths
      - Previously, if all 5 retries failed and throw was hit, the semaphore slot leaked permanently

  - Hash algorithm mismatch (SyncService.cs, deleted FileHasher.cs)
      - Server now uses ImoHash (MetroHash128) from NarcoNet.Utilities — same as client
      - Deleted FileHasher.cs (MD5-based, varint appended) which could never match client hashes
      - Full sync hash comparisons will now work correctly

  - Snapshot hashes never populated (SyncService.cs)
      - BuildSnapshotAsync now accepts computeHashes parameter
      - On first startup (no previous snapshot), all files are hashed during snapshot creation
      - On subsequent startups, unchanged file hashes are carried forward from the old snapshot
      - Prevents phantom "Modify" changelog entries

  - No concurrency protection in ChangeLogService (ChangeLogService.cs)
      - Added SemaphoreSlim(1,1) lock for all mutation operations
      - Made _changeLog and _lastSnapshot fields volatile for thread-safe reads
      - Double-checked locking pattern on LoadChangeLogAsync and LoadSnapshotAsync
      - Created LoadChangeLogUnlockedAsync to avoid deadlock when lock is already held

  - Incremental sync ignores local drift (NarcoPlugin.cs)
      - Added VerifyLocalEnforcedFiles() method that checks enforced remote files exist locally
      - Called after both incremental sync paths (new changes + no changes)
      - Missing files are added to _addedFiles for re-download

  - ImoHash doesn't use FileShare.Read (ImoHash.cs)
      - Added FileShare.Read to FileStream constructor to allow concurrent reads

  - Double-deletion of enforced files (ClientSyncService.cs)
      - Added !deleteRemovedFiles condition to the enforced deletion loop
      - Now only runs the enforced loop when deleteRemovedFiles is off (as intended)

  - Server re-hashes on every request (SyncService.cs)
      - Added _hashCache field with SemaphoreSlim for thread-safe computation
      - Only one hash computation runs at a time; concurrent requests share the result
      - Cache is invalidated on startup change detection

  - Dependencies:
      - switched to avalonia UI instead of Winforms, this allows building the binary
        from a Linux machine (and thus easier CI builds). This also may allow better
        Linux client support (I do not use a Linux client to play so can't say
        for sure)
