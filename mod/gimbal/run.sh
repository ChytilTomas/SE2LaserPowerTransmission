#!/bin/bash
# run.sh [kit options]: builds the TX gimbal in Blender. Without options: the detailed model as bin/asset/LaserPowerTX/LaserPowerTX-high.blend.
cd "$(dirname "$0")/../.."; "/c/Program Files/Blender Foundation/Blender 5.3/blender.exe" -b --factory-startup --python-exit-code 1 --python mod/gimbal/tx_gimbal.py "$@" 2>&1 | grep -v "^$\|Deprec\|HIP\|^Fra:\|Blender quit\|Info: Saved"; exit ${PIPESTATUS[0]}
