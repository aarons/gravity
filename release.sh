#!/usr/bin/env bash
set -euo pipefail
project_dir="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
if [[ "${1:-}" == "--help" || "${1:-}" == "-h" ]]; then
    echo "Usage: ./release.sh [--dry-run] [--no-watch] [--language STEAM_CODE | --previews-only]"
    echo "       ./release.sh --status | --watch"
    echo "Full releases monitor moderation every 30s unless you pass --no-watch."
    echo "--status checks once and --watch monitors without publishing."
    echo "Create or update the Workshop item from the reviewed snapshot; first release is private."
    echo "--language updates only that listing language; it never uploads shared content."
    echo "--previews-only reuploads all shared gallery images in filename order."
    echo "--dry-run checks and describes the snapshot offline, without Steam."
    echo "Never builds, prepares, or translates. Steam must be running for live publication."
    exit 0
fi
if [[ "${1:-}" == "--status" || "${1:-}" == "--watch" ]]; then
    command="${1#--}"
    shift
    exec python3 "$project_dir/scripts/workshop_release.py" "$command" "$@"
fi
exec python3 "$project_dir/scripts/workshop_release.py" release "$@"
