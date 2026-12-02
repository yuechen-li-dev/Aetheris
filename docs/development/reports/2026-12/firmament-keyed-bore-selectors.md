# Keyed bore selections

A named selection can bind a keyed shaft-hole Pattern member. The member's
published entry loop and shaft wall are the two roles in this pass. The ordinary
compile-time choice binder checks all arms of `match` before choosing the
bundle. Set expressions combine members of one role kind.

The Compose construction supplies the selected entry's loop and edge IDs to
the existing in-memory rolling-ball planner. The retained shaft faces keep
their construction correspondence. The AP242 diameter attachment takes the
face IDs from the selected wall after rounding.

The canonical witness reimports as a manifold solid on both choices. Flipping
from `Left` to `Right` moves the 0.5 mm toroidal round and every STEP PMI
shaft-face association from X = −15 mm to X = +15 mm. Reordering the Pattern
rows still selects the right hole. Removing the left key locates the
`mounts.left` arm in the authored source. Tests also cover mixed kinds, invalid
match arms, and empty or multiple fillet targets.

The full Release lane finished with 7246 passed, 2 skipped, and zero failures.
