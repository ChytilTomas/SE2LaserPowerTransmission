#!/bin/bash
# One scene of media.py, headless; prints only what matters. The graphics card must be free: not while the game runs.
B="/c/Program Files/Blender Foundation/Blender 5.3/blender.exe"
if tasklist | grep -qi SpaceEngineers2; then echo "Space Engineers 2 is running, not rendering"; exit 1; fi
"$B" -b --factory-startup --python-exit-code 1 --python "$(dirname "$0")/media.py" -- "$@" 2>&1 | grep -E "LAMPS|PIECES|FRAME|PLATE|Error:|line |no definition|Traceback" | grep -v HIP
exit "${PIPESTATUS[0]}"
