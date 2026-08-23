Unticking a sync path now uninstalls it. Only files NarcoNet installed are
removed — anything you put there yourself stays, and a path NarcoNet never
synced is left untouched.

A mod deleted from the server config and from disk is now uninstalled
from clients as they connect, for 30 days after it was last served.
Previously it stayed on every client that already had it.

NarcoNet records what it installed in `NarcoNet_Data/InstalledFiles.json`.
Deleting it means a later uninstall leaves those files in place; it never
causes a deletion.
