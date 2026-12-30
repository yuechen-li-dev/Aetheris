set -eo pipefail
# everything after the body fit: neck, reference pose, grafted hands and feet, their skin, then the page's data
P=${PY:-python3}
cd body; $P neck.py; $P rebind.py; $P graft.py; $P graftskin.py; $P patchrig.py; cd ..
$P export.py | tail -2
python3 - <<'X'
p='../web/data/face.bin';b=open(p,'rb').read()
if b[:4]!=b'MARA': open(p,'wb').write(b'MARA face v1'.ljust(16,b'\n')+b)
X
cd body; $P exportb.py; cd ..
PY=$P bash long.sh
