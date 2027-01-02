# DFM review decks

Outcome: success, for the route through PowerPoint. Helios has nothing of this yet.

`DfmReview` (source), `DfmDeck` (slides), `PartPicture` (software renderer), `SlideDeck` (one slide model, written as
PPTX or PDF) and `ReviewDeckReader` (returned deck to source). Issues are the `Review` threads drawings already had,
with a title, a risk and a place to look at.

Decisions:

- PowerPoint is the interface and the source file is the record. The deck carries a manifest of what was sent, as a
  custom XML part, so an added text box can be told from ours. LibreOffice drops it; the reader says so and falls back.
- An unsigned approval is not an approval. Neither is a conditional one.
- A rejection waits for the side whose proposal was rejected. At first it waited for nobody, and the issue would have
  disappeared from both lists.
- The place of an issue is a point, not a face name. It is not followed when the part changes; the fingerprint warns.

Found on the way: `Comment` was the one review entry whose name could not hold hyphens, so an answer written back into
the source no longer parsed.

Checked by hand: every slide of the header's deck in LibreOffice and its PDF in two engines, and a round trip with
answers typed by a script. Not opened in PowerPoint itself. The package passes the Open XML validator.
