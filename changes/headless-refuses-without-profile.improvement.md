A Fika headless no longer syncs when the server has no profile for it.

`NarcoNetSync` also works out on its own that it is running on a raid host, by looking for the Fika headless plugin, so it no longer needs `NARCONET_PROFILE=headless` to be set.
