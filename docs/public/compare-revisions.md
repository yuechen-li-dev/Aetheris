# Compare two revisions of a part

`aetheris diff` says what changed between two files of one part in the terms the
part is made in: holes, slots, faces, rounds, datums, tolerances and notes.

```powershell
aetheris diff bracket-revA.step bracket-revB.step
```

```text
--- bracket-revA.step
+++ bracket-revB.step
@@ C1 hole H1 @@ diameter +1 mm
- Ø10 through at (65, 48, 10)
+ Ø11 through at (65, 48, 10)
@@ C2 tolerance H1 @@ tighter: 0.508 to 0.254 wide
- position Ø0.508 to A B C
+ position Ø0.254 to A B C
# 9 faces unchanged, 2 retrimmed by a neighbour, 3 requirements unchanged; tolerance 0.002 mm
```

Either side can be STEP or Firmament. Faces are paired by their exact surfaces, so a
file that another system rewrote with new entity numbers, face order or face splits
compares as the same part. A part that only moved in space is one change.

- **Retrimmed** faces kept their surface. Their edges moved because a neighbour
  changed.
- Four corners that all went from R4 to R3.5 are one change.
- `--tolerance <mm>` sets the smallest difference that counts.
- `--exit-code` exits with 2 when the parts differ.
- `--json` adds the face ids of each change on both sides.

Each side must be a single solid. Assemblies are not compared. Freeform faces
are compared whole: the report says that one changed, not how.

## In Helios

Run **Compare revisions** from the command palette, or open **Version Control**.
There you can compare any checkpoint with the current project, or two STEP files.

The list of changes reads like a code review, with the old value in red and the new
one in green. Choose a change to see it on both parts. The two views turn together.
**Overlay** puts the removed faces into the new part. `F7` and `Shift+F7` step
through the changes. When both sides are Firmament projects, the **Source** tab shows
the changed lines. **Copy as text** gives the report above.

Files are read in your browser and are not uploaded.
