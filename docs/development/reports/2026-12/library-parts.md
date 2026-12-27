# Library parts, and what they needed

2026-12-27. Workplan 11d-3c and 11d-4. The library had pipe runs and structural sections and nothing to join them with.

## Added

- `Standard.Fasteners`: `HexScrew`, `SocketScrew`, `HexNut`, `Washer` in M5 to M24, and `BoltCircle`.
- `Standard.Flanges`: `WeldNeckFlange`, `BlindFlange`, `RingGasket`, `StudBolt`, `HeavyHexNut` in class 150 from NPS ½ to 2, with the
  Subassemblies `FlangePair` and `FlangeEnd` and the Interface `Flanged`.
- `Standard.Piping`: `Reducer` (9 sizes) and `Tee` (10 sizes).
- `fixtures/Canonical/Piping/flanged-spool.firmament`: 53 parts, 64 declared contacts, none undeclared.

All 81 kinds of part in all sizes were built in one assembly. Every volume is an exact boundary integral. Screws, nuts, washers, the 1 inch
flange and a reducer agree with their closed forms to 0.001 mm³. The 1 × ½ tee has 27,202.82 mm³, against 27,202.79 mm³ from a separate
numerical integral.

## What the kernel and the language needed

- **Holes and round bosses on a full Revolve.** `BrepBoreCut` raises a boss as well as it cuts a bore: the same opening in the host's wall,
  with the wall outward and a flat cap. A boss on a tube does not mind the tube's own smaller bore, nor its seam.
- **Names for revolved walls**, like those of an Extrude; `Body.face(-Z)` works on a face whose surface is reversed.
- **A Struct without parameters as a Part.** It is read as a Template without parameters.
- **Library Subassemblies and Interfaces.** What a library declares is now declared in the module that uses it. Before, a Subassembly of
  the author's own could not use the library either.
- **A part placed on a port of a Subassembly**, when that port belongs to a part inside it.

## Open items closed

| Item | Now |
| --- | --- |
| Clocking of two ports | `Turn(A, B, n)` in a `Require`, measured on the placed parts |
| Screws exposed one by one | `Region Screws = Bolts.Screw.Shaft;` publishes them together. The feed section uses it |
| Thread class is only text | 6g and 2A only on a shank, 6H and 2B only in a hole |
| A thread has no length | `length`, checked against the wall and against the `engagement` of a contact |
| No closed rings | A path that ends where it starts gets one more weld |
| Mass of pipes only | `aetheris asm parts`: every part, its volume and mass, and the centre |
| A corner called `Over` | A word before a body is a name |
| Material of a Subassembly | Goes to its parts that state none |

With six bolts instead of four, the feed section was wrong at the two tanks before and said only that no screw met a hole. It now says
`Require 'Clocked': 30° == 0°`, and closes with `up: [1, 0, 0]` there.

## Found by using it

- Ring gaskets to B16.21 fit inside the studs with no room at all. Rounded to whole millimetres, four of the six sizes cut into the studs.
  The overlap check found it. The library rounds down to the half millimetre.
- Placing a part on a port makes the two frames coincide, and mating faces look at each other. So a blind flange needs
  `rotateLocal: { axis: X; angle: 180deg }`. A placement that faces the port would be better.

## Still open

- Valves. Socket welds and screwed pipe on a path.
- The material library has no flange or bolt steel, and nothing for gaskets.
- Classes are matched to the wall, and their limits are not computed.
- Raised face diameters are from general knowledge of the standard and were not checked against a copy of it. The other numbers come
  from published tables.
- Space that two `Fused` parts share is counted twice in the parts list, which says so.
