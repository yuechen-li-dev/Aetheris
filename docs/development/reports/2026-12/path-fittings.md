# Fittings on a path, and a rocket engine's feed plumbing to try them on

WORKPLAN 11d, first step. Use and rules: [fittings](../../../public/firmament/piping.md#fittings).

## What was built

- `Station` in a `Path3` names a place on a straight.
- `Placement { along: lines.Supply.Isolate }` puts a part or a Subassembly with `In` and `Out` there, or at `from` or `to`. The run is
  cut and welded to it.
- Paths are laid in passes. Each pass lays those whose ports belong to parts that have a place. When a pass places nothing, the
  rest wait for each other, which is an error.
- `asm route` keeps end fittings, and stations that are measured from an end. Before, a path with a station made it fail.
- `Clearance` and `asm route` leave out the ball round a fitting that two pipes share. A branch starts within a pipe's width of its
  main, so they could never meet a clearance there.

## The test

`fixtures/Canonical/Piping/feed-section.firmament`: a fuel line and an oxidiser line, from two tank outlets to an engine, with two
valves, a flanged joint, four flanged ends, and a bleed line with a valve from a block on the oxidiser line. The tanks and the engine
are boxes with ports. 58 solids, among them 12 pipes and 4 elbows; 22 welds, 32 declared contacts, 3 clearances. It checks and builds in 5 s.

What worked:

- The corners drawn by hand for the oxidiser line took four elbows. `asm route` found two, with the valve, the block and the bleed
  line in place.
- Moving a tank or an engine port moves everything on the line. There are no positions of valves or flanges in the file.
- A flanged joint is a Subassembly of flanges, gasket, bolts and nuts, and goes on a path like a valve does.

## What it showed is missing

In the order in which it got in the way.

1. **A hole that opens into another hole.** A side bore of 15.7 mm into a main of 26.6 mm in a block is refused
   (`cross-drill-junction`). This is every manifold, valve body and tee. *Done since: [crossing holes](crossing-holes.md).*
2. **Nothing compares what meets.** With the bore of a valve changed from 26.6 mm to 12 mm the assembly still builds without a
   word. So does the bleed line on a face without a hole. The welds are measured to touch, and they do.
   *Done since. A weld that a run makes measures the openings on both sides. A branch is now welded to its fitting, so it is measured
   too. For bolted faces, ports publish numbers and a contact names the Interface that compares them, with `by`. The welds here are now
   23, and the four joints to the machines compare bolt square, count and thread.*
3. **A joint is written bolt by bolt.** Four bolts, four nuts and four holes in two flanges, with the same numbers in three
   places. A bolt circle should be one statement that both the holes and the bolts come from.
4. **Threads are a text.** `Note Thread` on a bolt is not tied to its shank or its size, and nothing matches it with the hole that
   it goes into. With plain bolts as the default, this is the only place where the thread is.
5. **The seat of a bolt cannot be named.** A Region cannot be a shoulder between two operations of a Compose, so no contact can be
   declared under a bolt head. All 69 pairs that touch without a declared contact here are bolts and nuts; 20 are such heads.
6. **Blind holes in the side of a Box.** They work in the top of a Box and in the side of an Extrude. The message speaks of "a
   single primitive solid with no modify blocks". *Done since, with 1.*
7. **No closed path.** A ring manifold is refused as running into itself.
8. **Joints on a path are always butt welds.** A flared or threaded coupling has no way to say so.
9. **The mass of the assembly is not known**, only that of pipe and tube.
10. A corner cannot be called `Over`. The message is "Expected an expression".

Found and fixed on the way: Subassemblies on a path had a mangled name in the cut list.
