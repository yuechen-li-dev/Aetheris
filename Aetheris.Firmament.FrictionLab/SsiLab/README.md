# Surface intersection research

This opt-in lab measures the surface intersector directly. It bypasses the Firmament compiler, solid assembly and STEP export. A failure here describes the selected intersector on one surface pair. It does not measure Helios import success.

## Aetheris alone

From the Aetheris root, place a trusted copy of [ssi-corpus at b04c8a6](https://github.com/jyviko/ssi-corpus/tree/b04c8a6093a8b3505d865d1dd874ec3879ccb1f9) under `artifacts/local/k8/ssi-corpus`. The runner imports its Python grader. Keep the corpus and all external sources out of Git.

```powershell
$k = 'artifacts/local/k8'
$f = 'Aetheris.Firmament.FrictionLab'
$j = "$k/ssi-corpus"
python -m pip install --target "$k/python" numpy==2.2.6 scipy==1.15.3
$env:PYTHONPATH = (Resolve-Path "$k/python").Path
$env:OPENBLAS_NUM_THREADS = "1"
dotnet build $f -c Release
python -B "$f/SsiLab/compare.py" --corpus $j
```

To inspect a single answer without Python, run the following after building the lab.

```powershell
dotnet "$f/bin/Release/net10.0/Aetheris.Firmament.FrictionLab.dll" ssi-case "$j/cases/data/c1_plane_cyl_ellipse.json" "$k/ellipse.json"
```

The case adapter reads only `surfaces`. It passes planes, cylinders and spline patches to `BoundedSurfaceIntersector`. It preserves polynomial patches by dropping unit weights. The corpus uses degrees for cylinder angles and Cartesian spline controls in v-fastest order. The lab samples each branch at 4,001 parameters including the endpoints and evaluates both pcurves on their own supports.

## External controls

Use source snapshots of [SolidCraft at 0e4d6e36](https://github.com/tangency-labs/solidcraft/tree/0e4d6e365f5921bdde01d1ca19bf20f742f20333/solidcore) and [SCX at ea04dffb](https://github.com/tangency-labs/scx/tree/ea04dffbf4098c6c3d5120d498f8e00e39a3b930). Only the `solidcore` subtree of SolidCraft is needed. Builds can take several minutes. Use separate build directories for the two workspaces and the default Cargo target location. These commands assume PowerShell on Windows. On Unix omit the executable suffix.

```powershell
$s = "$k/solidcraft/solidcore"
$x = "$k/scx"
$env:RUSTUP_HOME = "$(Resolve-Path $k)/rustup"
rustup toolchain install 1.100.1 --profile minimal --no-self-update
rustup toolchain install 1.100.0 --profile minimal --no-self-update
cargo +1.100.1 build --manifest-path "$s/Cargo.toml" --release --locked -p goldens
$env:SCX_SSI_CORPUS = (Resolve-Path "$j/cases/data").Path
Remove-Item Env:SCX_SSI_CASES, Env:SCX_SSI_SAMPLED -ErrorAction SilentlyContinue
$env:SCX_SSI_OUT = "$(Resolve-Path $k)/strict.txt"
cargo +1.100.0 test --manifest-path "$x/Cargo.toml" --release --locked -p scx-ssi --test corpus -- --ignored --nocapture score_corpus
$env:SCX_SSI_SAMPLED = "1"
$env:SCX_SSI_OUT = "$(Resolve-Path $k)/sampled.txt"
cargo +1.100.0 test --manifest-path "$x/Cargo.toml" --release --locked -p scx-ssi --test corpus -- --ignored --nocapture score_corpus
Remove-Item Env:SCX_SSI_SAMPLED
$probe = python -B "$f/SsiLab/build_scx.py" $x
python -B "$f/SsiLab/compare.py" --corpus $j --goldens "$s/target/release/goldens.exe" --scx-probe $probe --scx "$k/strict.txt" --sampled "$k/sampled.txt"
```

The native SCX test expects the directory **containing the individual JSON cases**. Passing the repository root picks up two index files instead. A green Cargo test means that the inputs loaded. Read the actual table for geometry outcomes. Keep the tables from the same input snapshot and build as the probe.

For a second grade using SolidCore's own scorer and its additional Rust port, use a fresh SolidCore snapshot with no existing corpus. The native grader can take several minutes after writing the raw answers.

```powershell
New-Item -ItemType Directory -Path "$s/corpus/ssi/cases/data" -ErrorAction Stop
Copy-Item "$j/cases/data/*.json" -Destination "$s/corpus/ssi/cases/data"
$reports = (Resolve-Path $k).Path
Push-Location $s
try {
    ./target/release/goldens.exe --ssi-corpus --jobs 4 --tol 1e-6 --report-dir $reports
} finally { Pop-Location }
```

## Reading a run

The first output line gives a fresh directory in `artifacts/local/frictionlab/ssi`. Open `cases.csv` for a case-by-case comparison, `summary.json` for aggregate counts and file digests, and each engine's JSON for diagnostics. Each engine has a separate folder of raw answers. Missing observations, mismatched case lists, crashes, timeouts and setup errors fail the run. Geometry verdicts are research data.

- `aetheris`, `ssi` (SolidCore marched points), `solidcore-ssi` (fitted curves) and `scx-fixed` use the same Python scorer, a requested tolerance of 1e-6 and accuracy check of 1e-5. The scorer applies its own per-case coverage and conditioning rules. SolidCore's `goldens --ssi-case` selects the two engines separately. Neither uses the SMLib fallback.
- `scx-fixed` links the native test build's libraries. The helper compiles a private copy of its case loader and sampling utilities under the ignored output directory. It uses the strict entry point, native work budget and 4,001 samples per section. Region boundaries follow the upstream sampler. Only traced branches supply UV samples. A missing lift measurement is unmeasured.
- `scx` and `scx-sampled` preserve SCX's own verdicts. Its native scorer tightens tolerances for small features, checks certificates and uses different sampling. The second mode retries eligible refusals. The six published Yang data cases excluded upstream stay excluded from every SCX mode. The common slice contains 113 cases.
- `CLASSIFICATION-ONLY` identifies a contact or coincidence without returning its geometry. Neither a label nor a refusal earns a pass, even on empty truth. An affirmative empty answer is graded normally. The extra `max_lift` diagnostic compares 3D and lifted UV samples at matching indices. Aetheris uses the same parameter. SolidCore samples each curve over its own interval, so a gap can reflect a difference in parameterization.
- When point-only sets trigger integer overflow in the scorer's spatial index, the runner repeats the grade with direct point distances. A disagreement stops the run. Per-case warnings and the second verdict stay visible.

The score cannot establish mathematical completeness between samples. Build times, process startup, sampling and native timing scopes differ across engines. Do not rank runtime from these reports.

## K8d discovery and fitting

Use the environment and the pinned corpus above. These Python experiments are opt-in. They never load a third-party kernel. See the [research report](../../docs/development/reports/2026-12/kernel-k8d.md) for the decision and known counterexamples.

```powershell
python -m pip install --target "$k/python" sympy==1.14.0
$l = "$f/SsiLab"
python -B "$l/compare.py" --corpus $j --jobs 4
python -B "$l/experiment.py" --methods grid8 grid32 grid128 cell3 cell6 cell12 wind3 wind6 wind12 turn hybrid dispatch
python -B "$l/experiment.py" --challenge --methods grid32 cell6 cell12 wind6 turn hybrid dispatch
python -B "$l/experiment.py" --corpus $j --methods grid32 cell6 wind6 turn hybrid dispatch
python -B "$l/experiment.py" --methods dispatch --memory
python -B "$l/experiment.py" --precision --methods dispatch zoom
python -B "$l/fit_lab.py" --corpus $j
python -B "$l/contacts.py" --corpus $j
```

The first line from each batch names a fresh ignored output directory. Read `progress.jsonl` during a run and `cases.csv` and `summary.json` afterward. The external run also saves each returned grade. Check the input digest against the baseline. Use `fit.csv` for the independent fit probes. The last command separately compares two declined binary inputs with their analytic designs. It never supplies the solver with a repaired case.

Each row is a complete attempt. A refusal discards partial curves. The phase records where work stopped. An assembled result still needs an independent grade. A wrong answer on the generated designs is named for the failed check. In the summary, the `inf` column includes every attempt. Other columns count a solve that took longer than the indicated milliseconds as over budget. They do not interrupt algebraic operations. Memory profiling repeats each solve separately, checking disposition and counts.

The loop cases carry the nominal vertical separation at the circle center. The precision experiment deliberately tests designs whose topology is sensitive to perturbations within that band. A pass describes the nominal geometry only. Do not infer safe cutting clearance from this table.

## K8e STEP sections

Run the 119-case comparison above to measure the C# intersector. For the separate end-to-end check, use FreeCAD's Python with the built Release CLI from the repository root. This check needs no external corpus.

```powershell
dotnet build Aetheris.CLI -c Release
& 'C:/Program Files/FreeCAD 1.0/bin/python.exe' -B Aetheris.Firmament.FrictionLab/SsiLab/step_sections.py
```

The first line names the run folder. Inspect `sections.csv`, the CLI JSON and selected SVGs. The script reimports the same files in FreeCAD, compares the plane section and slice, samples 13 points per segment and checks the three roof models independently against their analytic design. The acceptance threshold for length differences and point distances is 0.001 mm.

`agree` requires both FreeCAD paths. A disagreement is recorded separately when the analytic checks and one FreeCAD path agree. The plateau requires both paths because it has no analytic oracle here. `declined` requires the expected singularity diagnostic at the roof apex. A failed check exits nonzero. See the [measured results](../../docs/development/reports/2026-12/kernel-k8e.md).

## K8f trim contacts

Use the same Release CLI and FreeCAD environment as K8e.

```powershell
& 'C:/Program Files/FreeCAD 1.0/bin/python.exe' -B Aetheris.Firmament.FrictionLab/SsiLab/contact_sections.py
```

The script checks six contact levels and two offsets on each side. `contacts.csv` lists expected and actual wire roles (`I` for inner, `O` for outer), contact counts, lengths and sampled residuals. JSON and SVG files preserve the individual cuts. The gate uses the analytic roof, window and bore geometry. FreeCAD section lengths, slice lengths and wire counts are independent observations. At point contact one kernel can join touching outlines into one wire while another emits two. See the [results and limits](../../docs/development/reports/2026-12/kernel-k8f.md).
