# DFM review decks

A design-for-manufacture review is settled in a slide deck that the toolmaker and the customer mail back and forth.
`aetheris dfm` writes that deck from a part with a [`Mold` block](mold.md) and a review file, and reads the answers
back into the review file from the copy that returns.

```bash
aetheris dfm build housing.dfm.firmament --out housing-dfm.pptx --pdf housing-dfm.pdf
aetheris dfm read housing-dfm-returned.pptx --review housing.dfm.firmament          # shows what would change
aetheris dfm read housing-dfm-returned.pptx --review housing.dfm.firmament --write
```

The [power header's review](../../../fixtures/Canonical/PowerHeader/housing.dfm.firmament) is a complete example.

## The review file

```firmament
DfmReview HousingDfm {
  part: "housing.firmament";
  title: "Power header housing, 2 x 5";
  revision: "A";
  date: 2027-01-02;
  preparedBy: "Claude";
  from: "Aetheris";
  to: "Customer";

  Tool {
    construction: "Three-plate, cold runner. Straight pull";
    cavities: 4;
    cavityPressure: 50MPa;
    cycle: 18s;
    annualVolume: 250000;
    Parameter melt { title: "Melt temperature"; value: "280 to 300 °C"; basis: "The resin maker's processing sheet"; }
  }
}

Review DFM-03 {
  title: "Ten core pins are thin and easy to bend";
  target: HeaderHousing.Bores;
  status: Open;
  risk: Medium;
  at: [3mm, -1.5mm, 3mm]; view: Top; span: 9mm;
  Issue DFM-03-I { author: "Claude"; organization: "Aetheris"; date: 2027-01-02; text: "…"; }
  Proposal DFM-03-P { author: "Claude"; organization: "Aetheris"; date: 2027-01-02; text: "…"; }
}
```

- `part` is found beside the review file. `Tool` and everything in it is optional. Clamp force, output and machine time
  are worked out from it and marked as resting on an assumption; the other values are shown as you wrote them, with
  their `basis`.
- `risk` is `Low`, `Medium` or `High`.
- `at` is the place on the model the issue is about. `view` is where it is seen from: `Above`, `AboveBack`, `Below`,
  `BelowBack`, `Top`, `Bottom`, `Front`, `Back`, `Left` or `Right`. `span` is how much of the model the picture shows.
  `cut: X`, `Y` or `Z` cuts the part through the place, square to that axis. `build` says so if the place is hidden
  behind the part. Without `at`, the slide shows the whole part.
- A `Proposal` can name a value to change with `property`, `current` and `proposed`.

## The deck

| Slide | What is on it |
| --- | --- |
| Summary | Two pictures, the part's data, and what the other side has to answer |
| Issue list | Every decision and issue: risk, proposal, status, and who it waits for |
| Tool design | The tool's values with where each comes from, and the cavity layout |
| Parting line | The line on the part in red, and the opened tool |
| Gate | The gate, and where flow fronts are estimated to meet |
| Ejection | The ejector pins, to size |
| Draft and wall thickness | Both, as colors on the part |
| One for each issue | A picture with the place marked, and everything said so far, each with name, company and date |

Texts, tables, arrows and marks are PowerPoint objects that anyone can move and edit. Pictures are drawn from the
part's exact geometry. The bottom of every slide names the part file by eight characters that change when the part does.

What the checks find and no issue mentions is not in the deck. `build` lists it, so you can decide.

## The answers

Each slide that needs one has a red box: decision, comment, name and company, date. `read` takes:

- what was typed into those boxes;
- text boxes that were added to a slide, and boxes of yours that were changed;
- PowerPoint comments, with their author and date.

Each becomes an entry of its `Review`, and the next deck shows it. Reading the same deck twice adds nothing.

- `approve` and `reject` (and plain words for them, such as `ok` or `no`) change the status. Anything else, such as
  "approve if the radius grows", is kept as a comment and the issue stays open.
- **An answer without a name is not taken**, and `read` says which. If you know who sent the file, add
  `--from "Name, Company"`.
- A date such as 02/03/2027 is not guessed at, because it is two different days. The day of receipt is used:
  today, or `--received 2027-01-09`.
- A refused proposal waits for whoever made it. Add a new `Proposal` and set `status: Open`.
- If the part has changed since the deck was sent, `read` warns you to check that each answer still holds.

Programs other than PowerPoint may drop the record of what was sent. Then the answer boxes and comments are still read,
but added text boxes cannot be told from yours, and `read` says so. A PDF is for reading only.

## Not yet

No fill, cooling or warp simulation: knit lines and flow length are estimated from path lengths in the model. Runner
and cooling layout are not designed; the cavity layout is a sketch. Attached pictures, ink and arrows that the other
side draws are not read.
