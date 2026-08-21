NarcoNetSync chowns the files it creates to the right user. A headless container runs the game as root. The Linux build now sets the owner of every file and directory it creates.

Resolution order:
  1. --chown 1022:1022
  2. NARCONET_CHOWN=1022:1022
  3. PUID / PGID (the env vars https://github.com/zhliau/fika-headless-docker uses)
  4. nothing set - unchanged behaviour
