SPT 4.1 renamed the server directory to `SPT_Runtime`, but the official Docker image (`ghcr.io/sp-tushonka/server-csharp`) installs to `/opt/spt`, so from the game root it is called `spt`. A sync path of `SPT_Runtime/user/mods` — what the shipped config template and every Windows install use — pointed at a directory that does not exist there and synced nothing. Client-side paths like `BepInEx/plugins` were unaffected, so the symptom was server mods specifically.

NarcoNet now works out where it is actually installed and translates for you. Your config file and everything the server sends to clients stay in the Windows spelling (`SPT_Runtime/...`), which is what clients need; only the server's own filesystem access uses the real name.

Exclusion patterns are translated the same way.
