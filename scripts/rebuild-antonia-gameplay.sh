#!/bin/sh
# Rebuild the finished Anatolia gameplay body from the pinned original mesh.
#
#   scripts/rebuild-antonia-gameplay.sh <folder with Antonia-1.2.obj and README>
#
# Both files come from https://github.com/odf/Antonia.Polygon at the revision named in
# fixtures/Canonical/Humanoid/antonia-original.sidecar.json; the build checks their hashes.
# Needs the .NET SDK and Blender as a Python module (pip install bpy). Nothing is downloaded.
# The result is artifacts/local/humanoid-production/antonia.gameplay-body.json, which git ignores.
# Its bytes depend on the Blender version; its shape is checked against 53 poses by the last step.
set -e
test -f "$1/Antonia-1.2.obj" && test -f "$1/README" || { echo "usage: $0 <folder with Antonia-1.2.obj and README>"; exit 1; }
source_dir=$(cd "$1" && pwd)
cd "$(dirname "$0")/.."
local=artifacts/local
candidate=$local/humanoid-x1/antonia-adoption-candidate.json
rig=fixtures/Canonical/Humanoid/antonia-reference-skeleton-v1.json
golden=$local/humanoid-rerig-x1/golden-weights.json
mkdir -p $local/humanoid-x1/source $local/humanoid-production
cp "$source_dir/Antonia-1.2.obj" "$source_dir/README" $local/humanoid-x1/source/
dotnet build tools/Aetheris.Humanoid.X0 -c Release -v q -nologo
tool="dotnet run --no-build -c Release --project tools/Aetheris.Humanoid.X0 --"

$tool adopt-antonia --source $local/humanoid-x1/source/Antonia-1.2.obj --notice $local/humanoid-x1/source/README --out-dir $local/humanoid-x1
$tool reference-rig-antonia --input $candidate --rig $rig --out-dir $local/humanoid-x5
python3 scripts/humanoid-rerig-x0.py -- --weights-only
python3 scripts/humanoid-rerig-x1.py -- --phase build --no-render
$tool normalize-rest-antonia --input $candidate --rig $rig --weights $golden --out-dir $local/humanoid-rest-x1
python3 scripts/humanoid-rest-x2.py -- --no-render
python3 scripts/build-antonia-gameplay.py -- --phase inputs
$tool qualify-gameplay-body --input $candidate --rig $rig --source-weights $golden --bundle $local/humanoid-production --seed
cp fixtures/Canonical/Humanoid/antonia-original-LICENSE.txt $local/humanoid-production/ANTONIA-LICENSE.txt
echo "rebuilt $local/humanoid-production/antonia.gameplay-body.json"
