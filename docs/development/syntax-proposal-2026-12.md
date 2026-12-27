# Syntax worth borrowing from Partdown

The four recommended ideas were approved and built on 2026-12-25: see [the report](reports/2026-12/source-lowering.md). "Today" below
means `5ceb006e`, before that. Source: the published Partdown 3 guide.

The test for each idea: does it state a constraint or a value more plainly, without letting anything be inferred or solved?

## Recommended, in this order

### 1. Length units, converted exactly

Today `size: [1.5in, 30mm]` fails with `rect2-invalid-size`. So do `3/4in` and `2cm`. `mm` is the only length unit.

```firmament
Rect2 plate { center: [0mm, 0mm]; size: [1.5in, 30mm] }
```

- `in`, `cm` and `m` as suffixes, converted when read (`1in` = 25.4 mm). The kernel, STEP and PMI stay in mm.
- No fractions at first: `3/4in` already looks like a division. `0.75in` is enough.
- Partdown spells its range with `in` as well, so `1 in in 0.5..2` is legal there. Idea 3 avoids that.

### 2. Unit errors that show the fix

Today `40mm + 0.4` is refused, but the message is `firmament-v2-expression-invalid-operator` at line 1, column 1. A size without a unit gives `rect2-invalid-size`. Partdown prints the line with its guess filled in: `within: 1 mm?`.

```text
plate.firmament(3,34): error firmament-unit-missing: `40mm + 0.4` adds a Length and a bare number. Write `0.4mm`?
```

No new syntax, and the best value for an LLM author, which reads this message and tries again.

### 3. A parameter's range in its declaration

Today `<w: Length = 40mm in 20mm..80mm>` is a syntax error. The same rule is a separate `Require`, away from the parameter.

```firmament
Template<width: Length = 40mm within 20mm..80mm, bolts: Int = 4 within 2..8> Model Plate { ... }
```

- It means exactly `Require width => width >= 20mm && width <= 80mm`, with the same diagnostic. It is a predicate, not a hint to a solver.
- Helios can draw a slider from it, and a family sweep knows where to stop.
- `Declare` could read a Partdown part's own ranges the same way.

### 4. A point measured from a named corner

Today `Point2 mount { position: layout.BottomLeft + [10mm, 5mm] }` is refused (`expected-two-finite-lengths`), so authors work out the coordinates by hand. Partdown has `from(block.left, 20 mm, block.front, 10 mm)`.

```firmament
Concept Struct layout on XY {
    Rect2 plate { center: [0mm, 0mm]; size: [80mm, 50mm] }
    Point2 mount { position: plate.BottomLeft + [10mm, 5mm] }
}
```

- It reads a value from a landmark that is already defined, in one direction. No constraint is solved.
- It is how a drawing dimensions a hole. The baseline could later become the PMI's datum reference.

## Smaller, take or leave

- **`// why:` comments.** A convention, not syntax: the reason a line must not be undone. Helios could show it on the graph card, and AI Author would read it before editing.
- **A tapped hole by its thread name** (`thread: "M4"` gives the drill size). Check against the fastener tables in the standard library first.

## Not recommended

- **`~` guesses and `keep`.** This is the 2D constraint solver we have kept out.
- **`near([x, y, z])` to pick a face.** It breaks without a message when a size changes. Firmament's named faces are better.
- **`bolts[2].wall`.** Positions in a list move when a hole is added. Firmament's keys do not.
- **Sketch algebra** (`disc + spin(ear, count: 3) - bore`). `Compose` with roles says the same and says which part is stock.
- **Feature order as meaning.** In Partdown a fillet applies to whatever is above it.
