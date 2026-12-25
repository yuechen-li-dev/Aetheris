# AGENTS.md

- Use Aetheris.CLI to inspect and validate parts/assemblies during development as ground-truth inspection tool. If `aetheris` is not available on PATH, build/run it via dotnet (for example `dotnet run --project Aetheris.CLI -- --help` and corresponding subcommand help) before making assumptions about current capabilities.

- Update documentation opportunistically during development and surface any inconsistencies or friction immediately; do not defer doc fixes, as the system is evolving rapidly and drift must be corrected in-place.

- Follow the repository content-location policy before creating documentation, fixtures, samples, demos, or test-support assets. Current user documentation belongs only under `docs/public/`; Firmament-family test source belongs under `fixtures/`. Generated output must default to ignored `artifacts/local/` and follow `docs/development/GENERATED-ARTIFACT-POLICY.md`. Do not introduce a new top-level content bucket without an explicit architectural reason.

## Documentation rules

- **Read before writing Firmament.** `docs/public/learn/` and `docs/public/reference/language/` describe the language; the compiler (`aetheris validate --json`) is the final authority.
- **Public docs describe behavior, not milestones.** Do not put milestone codes (X0, M2, SURF-X1a), verdicts, test counts or links to development reports in `docs/public`. Say what works, what is rejected, and how to use it.
- **Public guide shape.** Title; one paragraph on what it is for; a complete, buildable example (prefer linking or quoting a file under `fixtures/`); fields and rules; limits ("rejects", "not supported"); links to related guides.
- **Lessons are fixture-backed.** Every example in `docs/public/learn/` is a file in `fixtures/Canonical/Learn/` listed in `PublicDocumentationQualificationTests.LearnLessonExamplesBuildThroughRealCli`. Change both together.
- **Work reports** go in `docs/development/reports/<yyyy-mm>/`, short: what changed, evidence, verdict. Not in `docs/release/`, which holds release notes and package readmes only.
- **History.** When an era of reports closes, summarize it in `docs/development/history/eras/`, add lasting decisions to `history/DECISIONS.md`, list the originals in `history/ORIGINALS.md`, and delete them (git keeps them). Before deleting any doc, `git grep` its file name outside Markdown: tests, scripts and module descriptors read some docs by path.
- **Experimental work** (humanoid, garments, reconstruction) is documented under `docs/public/experimental/` with an experimental banner, never presented as product.

- Aetheris introduce utility scoring as a first class concept within its JudgmentEngine to use when appropriate.
  - When a subsystem must select among multiple bounded strategies, prefer JudgmentEngine so admissibility, scoring, tie-breaking, and rejection reasons are explicit.
  - Do not use JudgmentEngine for simple deterministic transformations, ordinary enum dispatch, null checks, or reductions where no competing interpretation exists.

## Convergence rule

Every substantial task must end in exactly one of three states:

1. **Success**  
   The intended capability works in the real path and the real motivating case materially improves.

2. **Meaningful progression**  
   The capability is not complete, but one genuine blocker is removed and the next blocker is isolated with evidence.

3. **Honest stop**  
   Further work would require overbroad scope expansion, excessive debt, brittle patching, or tangled logic. Stop and report the reason with concrete evidence.

Do not continue producing patches once the work stops converging.

Do not confuse activity with progress.
A failed attempt is only acceptable if it leaves behind a narrower problem, stronger evidence, or a justified stop.

Any partial work must leave the codebase in a cleaner, more legible, and more diagnosable state than before.

## Test execution requirement

Do not skip .NET build/test validation just because `dotnet` is missing from the current environment.

If the required .NET SDK/runtime is not installed:
1. detect that explicitly,
2. install the required .NET version for this repo,
3. verify `dotnet` is available on PATH,
4. then run the full build/test commands.

Do not report .NET tests as “not run due to missing dotnet” unless installation is impossible in the current environment, and if so, explain exactly why.

## Test lanes

Three lanes, all through `scripts/test-lane.py` (it builds `Aetheris.slnx -c Release` first unless `--no-build`):

```
python3 scripts/test-lane.py affected                  # the commit check: what the change can reach
python3 scripts/test-lane.py affected --include-slow   # the same, with its corpus and end-to-end tests
python3 scripts/test-lane.py full                      # release gate: dotnet test Aetheris.slnx -c Release --no-build
```

- **Commit on `affected`.** The change is the working tree plus commits since the merge base with
  `origin/master` (`--base` overrides). A changed file selects its project and every test project that
  references it. Inside `Aetheris.Kernel.Firmament.Tests` it also selects suites: a change under a
  Firmament folder mapped in `scripts/test-suites.json` runs only those suites, any other Firmament change
  runs all of them. `--dry-run` prints the selection and why. Run it before every commit.
- **Add `--include-slow`** when the change can move geometry or interchange: tessellation, B-rep
  construction, STEP import or export, PMI, or a route that builds bodies. The `Slow` and `SlowCorpus`
  tests are the NIST/OCCT corpus and end-to-end checks; they catch what unit tests don't (gaps between
  faces, reimport, topology counts). A change to wording, diagnostics text, docs or an isolated feature
  can skip them.
- **`full` is the release gate**, not a per-commit step. CI runs it on every push to master and on every
  pull request, so a regression `affected` misses still shows up within the hour; when CI goes red, fixing
  it comes before new work. Run `full` locally before a release, after a large cross-cutting change
  (a route removal, a namespace move, a re-baseline), or when CI's failure needs reproducing.
  Release qualification runs the serial lane.
- **Say what ran.** A report names the lane (`affected`, `affected --include-slow`, `full`), never just
  "tests pass".
- **`Slow`** (`[Trait("Category", "Slow")]`) marks a test that takes over about 5 s; `SlowCorpus` marks a
  corpus-driven one. Tag a new test that crosses 5 s; do not split or weaken a test just to dodge the tag.
- **`Release`** marks the few tests that take over 20 s to say what a lighter test already nearly says (the
  CTC-05 mesh at the STL export setting, the CTC-04 drawing set). Only `full` runs them, so CI does on every
  push; `--include-slow` leaves them out. Give one a lighter partner in `Slow` before tagging it.
- **Keep a test as light as its claim.** Before adding a build, import, solve or mesh, look for one to share:
  `Step242Corpus`, `GuitarWitness`, `MoldFixtures`, or a `Lazy` in the class. A test of closure and volume
  meshes with `ClosureMesh.Policy`, not the STL export setting. Do not compute what nothing asserts on, and
  do not run the CLI end to end for each case of a rule the library decides.
- **Opt-in suites.** CNC and sculpting are side features with slow tests, so their classes carry
  `[Trait("Suite", "Cnc")]` or `"Sculpting"` in every test project. `affected` runs one only when the change
  touches its paths (`optInSuites` in `scripts/test-suites.json`) or its tests, and prints what it skipped.
  Add `--with-suite Cnc` when a kernel change could reach them; `full` and CI always run them.
- **Suites.** Every test class in `Aetheris.Kernel.Firmament.Tests` carries one
  `[Trait("Suite", "...")]` from `scripts/test-suites.json` (`TestSuiteAssignmentTests` enforces it).
  Run one directly with
  `python3 scripts/test-lane.py fast --project Aetheris.Kernel.Firmament.Tests --suite Drawing`
  (`fast` runs every project without `Slow`; add `--project`/`--suite` to aim it).
  When a new Firmament source folder has tests of its own, map it in `firmamentSourceSuites`.

The serial lane is an optional determinism check, not a daily gate. Run it when a change touches
shared static state (caches, memos, ambient context), test isolation, or ordering, or when a
full-lane failure looks order-dependent:

```
dotnet test Aetheris.slnx -c Release --no-build -m:1 -- RunConfiguration.MaxCpuCount=1
```

When a test needs a STEP corpus file, take it from `Step242Corpus` (`Body`, `Import` or `Text`)
rather than reading and importing it again. See CONTRIBUTING.md for when a test genuinely needs
its own import.
