"""Link a fixed-tolerance observer to the exact SCX libraries used by cargo test."""
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile

HERE = Path(__file__).resolve().parent
scx = Path(sys.argv[1]).resolve()
base = HERE.parents[1] / "artifacts/local/frictionlab/ssi"
base.mkdir(parents=True, exist_ok=True)
work = Path(tempfile.mkdtemp(dir=base))
toolchain = "+1.100.0"
built = subprocess.check_output(["cargo", toolchain, "test", "--release", "--locked", "-p", "scx-ssi",
                                 "--test", "corpus", "--no-run", "--message-format=json"], cwd=scx, text=True)
args = ["rustc", toolchain, "--edition=2024", "-O", "-A", "dead_code"]
for line in built.splitlines():
    artifact = json.loads(line)
    if artifact["reason"] != "compiler-artifact":
        continue
    for path in artifact["filenames"]:
        if path.endswith(".rlib"):
            args.extend(["-L", "dependency=" + str(Path(path).parent),
                         "--extern", f'{artifact["target"]["name"]}={path}'])
# The upstream test helpers are private. Extend a local copy without changing
# either the dependency tree or the intersection and scoring implementations.
helpers = scx / "crates/scx-ssi/tests/corpus"
for name in ("json.rs", "case.rs", "score.rs"):
    (work / name).write_bytes((helpers / name).read_bytes())
with (work / "score.rs").open("ab") as module:
    module.write(b"\n" + (HERE / "scx_probe.rs").read_bytes())
(work / "main.rs").write_text("""
mod case;
mod json;
mod score;
fn main() {
    let args = std::env::args_os().collect::<Vec<_>>();
    score::export(args[1].as_ref(), args[2].as_ref());
}
""", encoding="utf8")
exe = work / ("scx-probe.exe" if os.name == "nt" else "scx-probe")
subprocess.run([*args, "main.rs", "-o", str(exe)], cwd=work, check=True)
print(exe)
