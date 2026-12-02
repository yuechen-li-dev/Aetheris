# Compose face provenance for Mold

The planar arrangement carries the authored operation and source-loop role into
each section. The section-stack plan records ownership when it creates a side
face or transition cap. A rib tip can be trimmed by its standoffs. A floor or
ceiling cut into multiple faces keeps the base owner and lists the interior
features along the resulting boundaries. Face-hole replacements retain their
old owner and record the cutting feature. The bore wall belongs to that hole.

Mold follows the exported face-entity map to the imported faces. It applies
draft and feature rules using plan ownership and reports discrepancies with the
footprint sample. Released tooling branches that split faces at the parting
plane carry the original owner through the split.

All 23 canonical Mold fixtures build with zero differences from the sampled
ownership; their STEP files match the retirement baseline byte for byte. Tests
check a rib changing the ceiling partition, a taller standoff retaining its
bore and tip groups, and a through shaft across a hollow wall at two draft
angles. Bounded planar support, opening clearance, and a clear cutting corridor
are still required for the shaft.

## Exact curve data in AP242

A thread-root edge can carry a standard `SURFACE_CURVE` with both its exchanged
3D B-spline and its original line `PCURVE` on the analytic cylinder. A straight
line in that cylinder's parameter space evaluates to the exact helix. Tests
read the original source pcurve after reimport and verify the authored radius
and pitch without fitting the spline. STEP edge inspection exposes the source
trace and the 3D curve type together.

The existing pcurve scheme covers edges with an exact trace on an analytic
support. Other spline-backed curves, including thread crests on spline faces,
need a separate qualified representation of the source curve. A candidate for
that work is an edge-associated property representation carrying the law, its
parameter domain and realization bound. Individual split-piece IDs and
standalone STEP construction history are separate from the face groups in
this pass.
