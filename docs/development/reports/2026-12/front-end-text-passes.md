# The front end's text passes: what one compile re-reads

Follow-up to `bench-cold-start-floor.md`. A cold bench compile spends about 9.4M instructions (median, 30 cases) in
the front end (`FirmamentV2Parser.ParseWithDirectives` and `FirmamentFrontendSchemas.Select`), about a fifth of the
case. That report put the parse at 20–40 µs. That figure was wrong: it came from a warm loop that hit the parser's text
cache.

## The map

A temporary trace on every uncached lex, syntax parse and spelling rewrite, over 40 sampled bench cases (median
source about 500 bytes).

Before this change, one compile of a 932-byte source (`tangent/small-cylinder-slid-a-fiftieth-united`) lexed 8
distinct texts 25 times:

- **The normalized source, 11 times.** Admission candidacy (×2), the import check (×3), `FirmamentCompileTimeValues`,
  the spelling rewrite, the syntax parser and `MaskCommentTrivia` (×2).
- **The comment-masked source, 6 times.**
- **The spelling normalizer, on text it had already produced.**

The syntax parser already caches its trees by text (256 entries), so identical text is parsed once. Lexing had no
cache.

The distinct texts are the rewrite chain:

1. The authored source.
2. Spelling-normalized (`FirmamentSourceSpelling.Normalize`).
3. Comment-masked (`ParseUncached`).
4. Template and data-expanded (`FirmamentDataBinding`, `FirmamentV2TemplateExpansion`).
5. Canonical selections (`ParseCanonicalSelections`).
6. Fragments re-parsed by binders: profile loops, `ReadPipeline`, `ValidatePipelineContexts`, `ParseConceptMembers`,
   `PrismaticProfileCompositionParser`.

Passes that parse a new text, by how many of 40 cases hit them:

| Cases | Pass |
|---|---|
| 40 | `FirmamentSourceSpelling.Normalize` / `Rewrite`, `FirmamentFrontendSchemas.Select` |
| 21–23 | `ProfileAuthoringParser.BindProfileLoops`, `ReadPipeline`, `ConceptIrResolver.ParseConceptMembers` |
| 15–18 | `FirmamentV2Parser.ParseCanonicalSelections`, `ProfileAuthoringParser.ValidatePipelineContexts`, `ParseUncached` |
| 8–12 | `FirmamentV2TemplateExpansion.DeclarationSpans`, `FirmamentDataBinding`, `PrismaticProfileCompositionParser` |

## Change

- `FirmamentLanguageAnalysisService.Lex` is memoized per compilation (`FirmamentSourceSpelling.Memoize`). Every caller
  gets its own list over shared, immutable `Lexeme`s. Outside a compilation nothing is kept.
- `FirmamentSourceSpelling.Normalize` records its result as its own normal form. Normalization is idempotent on all
  2,033 `.firmament` files in fixtures, docs and the bench, and a test checks the canonical fixtures.

## Evidence

Lexes per compile: 25 → 12 for the case above. Across the 40 cases, the median is now 11 lexes and 7 parses, of 8
distinct texts.

Instructions, 30 cases, cold native runner, matched builds:

| | Median before | Median after | Sum |
|---|---|---|---|
| Front end | 9.38M | 7.79M | −10.9% |
| Whole case | 48.63M | 47.84M | −1.7% |

STEP output is byte-identical on all 337 graded bench cases.

Lane: `affected --include-slow`, 13 projects, 0 failed.

## What a single parse would and would not buy

Of the remaining 7.8M median front end:

- **Syntax parsing, including its lexing:** about 2.0M.
- **Spelling rewrites:** about 0.6M.

Folding the chain into one parse and lowering over the syntax tree would remove most of that 2–2.6M, about 4% of a
cold case. The other ~5M is the binders' own work: regex scans and string surgery over the text in
`CanonicalStaticAuthoring`, `ProfileAuthoringParser`, `ClosedBoundary2Authoring` and template expansion. A fold does not
touch it unless those binders also move from text to the tree.

So the fold is worth doing for the language's sake, and for incremental Helios rebuilds, where spans and diagnostics
come from one tree. As a bench lever it is small. The larger front-end gain is moving the text-scanning binders onto the
syntax tree, one binder at a time, starting with the ones every case hits.

## Verdict

Meaningful progression. The redundant re-reading of identical text is gone (−11% front end). The remaining front-end
cost is mostly binder logic, not parsing. The single-parse fold is an architecture change with about a 4% bench ceiling.
