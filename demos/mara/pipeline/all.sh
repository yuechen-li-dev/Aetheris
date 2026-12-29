set -eo pipefail
P=${PY:-python3}
$P flow.py | tail -1; $P locks.py
$P l_bake.py | grep -vE "vis|^\[|^ \[|^\{"; $P l_lids.py; $P l_parts.py; $P rig.py; $P rig2.py | cut -c1-90; $P export.py | tail -3
python3 - <<'X'
for n in ('roots','guides','face'):
    p=f'../web/data/{n}.bin';b=open(p,'rb').read()
    if b[:4]!=b'MARA': open(p,'wb').write(f'MARA {n} v1'.ljust(16,'\n').encode()+b)
X
$P flow.py | tail -1; bash hair.sh
