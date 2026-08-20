**Exclusions can be written on the sync path they belong to**, instead of in the shared list at the bottom of the config:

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
