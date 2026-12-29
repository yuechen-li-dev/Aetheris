set -eo pipefail
${PY:-python3} longlocks.py show; dotnet hairloft/bin/Release/net10.0/hairloft.dll long_locks.json long_lofts.bin 4 3; ${PY:-python3} hairlong.py
