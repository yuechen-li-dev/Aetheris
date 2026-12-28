# Revit families

A Template becomes a Revit family and every named part of it a type. `aetheris exchange out revit JOB PART...` stages a STEP file and
the Template values for each part. The add-in in HeliosCAD (`src/revit`) builds `family.rfa`, opens it again and writes down what it
finds. The usual `exchange convert` or `qualify` compares that with the parts.

## Where things are

- `FamilyExchange` (Aetheris.Interop): the job, the receipt and the check. It knows Revit only through `IFamilyHost`, which has two
  operations: write a family, read one back.
- `RevitHost` (HeliosCAD): those two operations in the Revit API. It makes no judgement about the result.
- `PartFamily` (Aetheris.Kernel.Firmament): a file that names several parts of its Templates. Until now such a file failed with
  "Unknown statement 'Model'".

## Decisions

- **Fixed list of types.** Revit cannot run Firmament, so a parameter that looked editable but left the shape alone would mislead. The
  values are there for schedules, and their descriptions say so.
- **Points instead of centroid and area.** The document exchange with SOLIDWORKS and Fusion compares centroid to 0.001 mm. The Revit
  API documentation calls its centroid approximate and its area an underestimate on curved faces, so good parts would fail. Points on
  faces and edges are evaluated on the real surfaces.
- **Both directions.** A face of ours that nothing lies on is reported as missing. A filled hole keeps every remaining point in place,
  so only this direction sees it.
- **A shape for each type, switched by visibility**, because an imported solid has no parameters to drive.

## Tested without Revit

A stand-in for Revit runs the whole exchange. It also makes nine mistakes on purpose, and the check catches each: two types swapped, a type lost,
a hole filled, a part moved by 0.002 mm, mirrored, in inches instead of feet, too light, a receipt in millimetres, and a refusal by the host.
A second family holds a rounded cone, a rounded L, a ball on a post and the NIST CTC-05 stack.

## Not tested, because it needs Revit

- Whether `ShapeImporter` returns one solid for our STEP files, and how it treats fitted surfaces and short edges.
- Whether Revit moves points by more than 0.001 mm on import. If it does, the limit has to be measured, not guessed.
- That a hidden type stays hidden when the family is placed in a project.
- Loading: that Revit's separate add-in context finds the kernel's assemblies.
- The names of the family templates in other languages. The add-in asks when the English one is missing.

## Next

Revit to Aetheris. Revit exports STEP from a 3D view, not from an element, so the add-in has to isolate the element first.
