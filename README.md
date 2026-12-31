# 🧠 NarcoNet

Server-Client sync Mod for SPT

  > "One Connection. Every Mod. Every Setting. More Reliable than your dealer."

## Description

NarcoNet is a synchronization framework for SPT that ensures that every client
has the same mod setup as the server, no mismatched configurations,
missing dependencies, or version chaos.

When a player connects, NarcoNet will check the servers Mod List and compare
it to the client's installation and pushes or removes files auto-magically
to keep everything clean and consistent.

## Features

  - Automatic mod/config sync between server and client.
  - Enforce paths the client cannot opt-out
  - Optional paths the client can choose to ignore (NarcoNet_Data/Exclusions.json)
  - Groups: mods and settings that only some players get, such as your admins
  - First-time files: starting settings that a player may change afterwards
  - Zero tolerance for desyncs.

## Groups and first-time files

Both are set in the server's `config.yaml`. `config.yaml.sample` beside it is
rewritten on every start and explains every option.

```yaml
firstTime:                      # given once, then the player's own
  - BepInEx/config/SAIN.cfg

profiles:
  admin:
    fikaAdmins: true            # everyone in adminIds in Fika's settings
    members:                    # and these SPT profile IDs
      - 66f0123456789abcdef01234
    only:                       # nobody else is offered these
      - BepInEx/plugins/AdminTool
```

The server recognises a player by their SPT profile, so there is nothing to set
on their side. Take someone out of the group and the mod is removed at their next
start. The standalone client runs outside the game and has to be told who plays:
`NarcoNetSync --player <profile ID>`, or `player = <profile ID>` in
`NarcoNet_Data/NarcoNetSync.ini`. Without it you get the files everyone gets, and
nothing you have through a group is removed.

Everyone has to use NarcoNet 2.1.0 or newer. An older client gets neither a
group's files nor first-time files.

A profile ID is not a password. Groups keep admin mods away from ordinary
players, not from somebody who knows an admin's ID and sets out to get them.

## Philosophy

  > You run your own operation. NarcoNet just keeps your crew supplied.

  Narconet allows you to enforce all clients to have the MANDATORY files they
  will need to be able to connect on your server and play (enforced paths)

  It also allows you to try and distribute optional files that SHOULD be present
  to fully enjoy the game, but the client can refuse if he chooses. (optional paths)

  What it does NOT do: We cannot control that a client does not install some
  certain mods/files that you consider cheating... The reason ? The client can
  always rename, recompile with a small difference to get another hash...

  If you don't trust your client, do not allow him to connect and play with you.

