#!/usr/bin/env bash
# Push the newest game-references package to a GitLab NuGet registry.
#
# The registry is chosen by the environment, so the same script serves gitlab.com and any other
# GitLab that also builds this repository — see 'nuget-other' in mise.local.toml.example.
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
API_URL="${GITLAB_API_URL:-https://gitlab.com/api/v4}"

if [ -z "${GITLAB_SECRET_TOKEN:-}" ]; then
    echo "ERROR: Set GITLAB_SECRET_TOKEN to a GitLab personal access token with api scope" >&2
    exit 1
fi

if [ -z "${GITLAB_PROJECT_ID:-}" ]; then
    echo "ERROR: Set GITLAB_PROJECT_ID to your GitLab project ID" >&2
    exit 1
fi

NUPKG=$(ls -1t "$SCRIPT_DIR"/bin/*.nupkg 2>/dev/null | head -1)
if [ -z "$NUPKG" ]; then
    echo "ERROR: No .nupkg found in GameReferences/bin/ — run 'mise run gamerefs:pack' first" >&2
    exit 1
fi

PUSH_ARGS=(
    --source "${API_URL}/projects/${GITLAB_PROJECT_ID}/packages/nuget/index.json"
    --api-key "$GITLAB_SECRET_TOKEN"
)

# NuGet refuses a plain HTTP source unless told otherwise. A GitLab reached over http:// is
# typically one on a local network, where that is a choice rather than an oversight — so allow it
# for those addresses only, and an https instance keeps the protection.
case "$API_URL" in
    http://*)
        echo "  ${API_URL} is plain HTTP; allowing an insecure connection for this push"
        PUSH_ARGS+=(--allow-insecure-connections)
        ;;
esac

echo "Pushing $(basename "$NUPKG") to ${API_URL} (project ${GITLAB_PROJECT_ID})..."
dotnet nuget push "$NUPKG" "${PUSH_ARGS[@]}"
echo "Done!"
