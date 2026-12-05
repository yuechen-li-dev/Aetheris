# Compose top support and Selection finish trial

Two gaps Helios hit while wiring its action bar and keyed hole Selections.

## Holes placed by clicking a Compose plate

A pick on a Compose Base's top reports `face(Stock.Top)` (the Base's name). Before this change the face carried no
support frame, so `SupportForSelection` returned null and no click placement was offered; and a Compose hole written
`On: face(Stock.Top)` failed `compose-hole-support-invalid`, because `MechanicalFaceAxis` only knew `+Z`, `Top` and
`<Compose>.Top`.

- `PrismaticProfileComposition`: a hole's `On` binds through `HostFaceAxis`, which accepts the single Base's name
  (`face(Stock.Top)` → `+Z`) as well as the Compose's. The oriented-Compose admission uses the same binding.
- `ComposeFaces`: the single Base's `face(<base>.Top)` cap gets `SupportOrigin = [0, 0, z]` when the Compose has no
  placement frame or its frame is world XY at the origin. Compose hole centers are world XY on that frame, so the
  frame the pick reports is the frame the hole is written in. Placed or oriented Compose frames fail closed (no
  support), as before.
- `SupportForSelection`: a `.Top)` selector carrying a `SupportOrigin` builds its support (convex boundary, existing
  hole openings excluded) the same way extrusion sides do.

Tests: `ComposeTopSupportTests` (frame, excluded opening, Bottom still unsupported; `face(Stock.Top)` builds like
`+Z`).

## Selection finish admission

Single-edge finishes are offered only after a trial build (`SingleEdgeFinishTrial`). A finish on a named Selection's
edges (`EdgeFinish<Fillet> { target: leftBore.Entry }`) had no such check, so Helios offered "Round hole entry" blind.

- `SelectionFinishTrial` inserts `EdgeFinish<kind>` on the target in the body through `insertFeature`, compiles, and
  admits at the first edge-finish probe size that builds (0.05 mm, then 1 mm). A refusal carries the compiler's code
  and `SingleEdgeFinishTrial.Explain` text. `Range` reuses the edge-finish bisection (`SingleEdgeFinishTrial.Search`).
- Web runtime: `selectionFinishAdmission` / `selectionFinishRange` session operations (`finishKind`, `body`,
  `target`), cached per revision, kind, body and target. SDK: `ModelSession.selectionFinishAdmission(kind, body,
  target)` and `selectionFinishRange(...)`.

Tests: `SelectionFinishTrialTests` (keyed-mounts entry round admitted at the probe; unknown Selection and a malformed
target refused; range bounded below the 8 mm plate).

Cost: one admission is one or two full compiles of the document; a range is roughly 15–25 compiles at 0.01 mm
resolution. Both run only on demand for the picked hole.
