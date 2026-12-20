#!/usr/bin/env bash
unset LD_PRELOAD
unset VK_ICD_FILENAMES
unset VK_DRIVER_FILES
unset VK_LAYER_PATH
export DISABLE_VK_LAYER_VALVE_steam_overlay_1=1
export DISABLE_VK_LAYER_VALVE_steam_fossilize_1=1
export LD_LIBRARY_PATH="/usr/local/lib/llama-vulkan:/usr/lib"
exec "/mnt/sdc2/SteamLibrary/steamapps/common/SpaceEngineers/Pulsar/Interim.bin" "$@"
