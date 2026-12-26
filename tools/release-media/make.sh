#!/bin/bash
# Renders everything again, with the game closed. The older versions are taken from the project's history.
set -e; cd "$(dirname "$0")/../.."; R="bash tools/release-media/run.sh"; M=bin/media; n=0
for c in v1.0.0-rc1 v1.0.0; do n=$((n+1)); D=$M/evo/$n; [ -d $D ] || { mkdir -p $D; git archive $c mod/LaserPowerEndpoints/Assets | tar -x -C $D; }; $R evo --assets $D/mod/LaserPowerEndpoints/Assets --out $M/evo$n; done
$R evo --out $M/evo3; for j in stills link blocked; do $R $j; done
for j in link blocked; do node tools/release-media/beam.mjs $j; done
python tools/release-media/frames.py; python tools/release-media/preview.py
