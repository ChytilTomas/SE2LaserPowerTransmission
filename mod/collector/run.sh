#!/bin/bash
# run.sh [kit options]: builds the RX collector in Blender. Without options: the detailed model as bin/asset/LaserPowerRX/LaserPowerRX-high.blend.
cd "$(dirname "$0")/../.."; "/c/Program Files/Blender Foundation/Blender 5.3/blender.exe" -b --factory-startup --python-exit-code 1 --python mod/collector/rx_collector.py "$@" 2>&1 | grep -v "^$\|Deprec\|HIP\|^Fra:\|Blender quit\|Info: Saved"; exit ${PIPESTATUS[0]}
