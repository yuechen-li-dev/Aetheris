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

## Addendum: binder-level reuse

Measured on the same 30 cases (instructions, cold native runner). Every case runs these binders, each 2–8 times per
compile:

| Binder | Median per case |
|---|---|
| Canonical static authoring | 2.5M |
| Template expansion | 2.0M |
| Schema selection | 1.0M |
| Spelling normalization | 0.65M |

They mostly walk the syntax tree already: their cost is LINQ and allocation over it, not regex scans of text.

The question was whether the repeats are the same work. A trace of the per-compilation memo says no: every repeat
receives a different text.

- Schema selection runs on the authored text and then on its normalized form. In edit cases it runs again on each
  lowered variant (`ParseNativeRemoval`).
- Canonical static expansion runs once per compile. Its second appearance in the profile is the parser's own expansion,
  with separate compile-time state.

Memoizing schema selection by its normalized text, the one genuine duplicate, saved 1.1% of the front end (0.1% of a
case). It was not kept, and neither was the canonical-static memo, which never hit.

So the front end does not redo identical work after the lexer memo. It runs a chain of lowerings, each producing new
text that the next binder reads again. The remaining gain is structural: lower over one tree instead of rewriting text,
so each binder consumes the previous binder's tree rather than re-deriving one. By the measurements above that is worth
at most the front end's re-parsing (about 2–2.6M) plus whatever the binders save by not rebuilding scopes and catalogs.
That is roughly 5–10% of a cold case, and an RFC-sized change.
