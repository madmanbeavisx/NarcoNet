Hashes are recomputed at least once a minute even if the file watcher never reports a change, so a server on a Docker bind mount no longer serves the same stale file list until it is restarted.

An enforced sync path that is not enabled by default is now watched for changes like any other.
