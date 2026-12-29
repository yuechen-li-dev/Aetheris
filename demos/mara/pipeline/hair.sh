set -eo pipefail
${PY:-python3} locks.py; dotnet hairloft/bin/Release/net10.0/hairloft.dll locks.json lofts.bin; ${PY:-python3} hairlofts.py
