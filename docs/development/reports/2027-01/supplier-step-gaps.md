# Gaps on supplier STEP files

2027-01-01. A review of a competing system found six things its users can do with a supplier's STEP file and ours could not.
Workplan 20.

## Closed

| Gap | Now |
| --- | --- |
| Shop drawings from any STEP | Model sheets: dimensions read from the faces and holes, between the complete planner and the reference views |
| One manufacturing check | `aetheris check` for machining, sheet metal, molding and additive, with the existing policy Concepts as the shop file |
| Revision compare | `aetheris diff`, and **Compare revisions** in Helios laid out as a code diff |
| CLI for agents | `aetheris mcp` over stdio |
| DXF, 3MF | Drawing sheets and sheet-metal blanks as DXF R12; 3MF from `mesh` and Helios export |
| Finish and weld symbols | `SurfaceFinish` and `Weld` records, as named text properties on faces in AP242 |

`BrepFeatureSurvey` reads hole stacks, slots, bosses, rounds and flats from the exact surfaces. Drawings, check and diff share
it, and `PartFeatureNames` gives all three the same names (`H3.2`, `FLAT Z 78.108`) and the same zero. `MoldMeshRays` moved to the
kernel as `BrepMeshRays` for the same reason.

The sheets are laid out for a reader that cannot follow crossing lines. Every fact is one table row that names its feature in
words, no witness line crosses the part, and the same tables are written as Markdown, which is what the MCP tool returns.

STEP text is now ASCII: characters outside it are written with the `\X2\` directive of ISO 10303-21. They were written as raw
UTF-8 before.

## Not closed

- Finishes and welds are text to another CAD system. The AP242 surface texture entities are not written, and not read from
  supplier files.
- Dense parts are slow to draw: CTC-02 took 52 s and FTC-10 67 s on two cores. Hidden-line removal is repeated for each view.
- Freeform faces are compared whole and not dimensioned.
- The DXF has plain lines and text, not associative dimensions.
- A plate top that a rib cuts in two loses its name, so PMI cannot target `face(stock.Top)` there.

## Face moves on imported STEP: review

Every outside face that the move offers was moved out and in on 25 supplier files, and the result measured and read back.

- On plates and simple machined parts all 38 offered ends moved correctly. The size changed by exactly the offset, the volume by
  area times offset, and the STEP read back. Each took 10 to 90 ms.
- On 16 NIST parts, 1 of 66 end faces was offered, and that one (FTC-06, +Z) was then refused: its trim lifts 0.0034 mm against a
  limit of 0.001 mm.

| Reason an end was refused | Ends |
| --- | --- |
| A neighbouring edge cannot extend straight | 22 |
| Sloped or rounded transition | 15 |
| Not square, or no parallel opposite face | 12 |
| Void boundary or stepped hole not proved | 11 |
| An opening with no proved depth | 10 |
| Other | 3 |

What it does is right. What it covers is narrow. Suggested, in order of use:

1. A general move of one planar face with constant topology: offset the plane, intersect it again with each neighbour's surface,
   rebuild those edges and vertices, and refuse if an edge vanishes or flips. That covers sloped walls, steps and pocket floors, and
   the interior flats (17 to 75 on a part) that are never offered now.
2. Read openings from `BrepFeatureSurvey` instead of the separate bore proof.
3. Do not offer a move that will fail on tolerance. Say which import tolerance would admit it.
4. Give a reason when an end level is split into several coplanar faces. It is dropped silently now.
5. The squareness test is 1e-10. Supplier files carry more noise than that; use the file's stated uncertainty.
6. Keep this census as a test on the NIST files, so that coverage is a number.
7. `ResizePocket` and `ResizeBoss` take only +Z features on rectangular decks.
