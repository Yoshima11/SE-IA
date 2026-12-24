#!/usr/bin/env bash
set -euo pipefail
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
PULSAR_BIN="/mnt/sdc2/SteamLibrary/steamapps/common/SpaceEngineers/Pulsar/Interim.bin"
exec "$PULSAR_BIN" "$@"
