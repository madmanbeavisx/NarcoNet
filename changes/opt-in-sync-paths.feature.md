A sync path with `enabled: false` is now offered to players as an unticked
entry in the F12 menu instead of being withheld entirely, so an admin can make
a mod available without imposing it.
Its files stay attributed to it rather than being picked up by an enclosing
path, so nobody receives them until they ask.
Comment a path out to withhold it completely.

New per-path `optional: true` for the opposite case: synced by default,
but the player may untick it.

Unticking a path stops it syncing; files already installed are left alone.
