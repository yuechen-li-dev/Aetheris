# Game cars from master surfaces

Outcome: success for exterior game assets, as a Python pipeline in `demos/cars`. Not yet a Firmament feature.

## Why the sports-coupe fixtures did not converge

`fixtures/Canonical/Sculpting/sports-coupe` lofts one closed section from nose to tail and sets a second loft on it as the cabin. Every
feature has to be a row of that one cage. Arches are cage rows lifted out of the way, so they have no flare or return; the shoulder, hood
valley and lamp housings compete for the same few section points; the cabin meets the body in a plain intersection. Moving numbers does
not remove any of this.

## What replaced it

1. **Master surfaces.** Hood and wings, side, nose, tail, roof, screen and side glass are separate smooth functions driven by curves of
   7 to 11 points. Each is one-sided distance.
2. **Blends.** Curvature-continuous minimum and maximum, with a stated width that can vary along the car.
3. **One body function.** Its gradient is the shading normal, so reflections do not depend on the triangles.
4. **Feature curves.** Outlines are drawn in side, top, front or lamp view and cut into the mesh; vertices near a curve slide onto it, and
   vertices on an earlier curve are locked. Shut lines are two offsets of one curve.
5. **Levels of detail.** All materials of a part are simplified as one surface, so borders between them stay closed.

## Checks

- Khronos glTF validator: 0 errors and 0 warnings in all 9 files.
- Triangles with wheels counted: about 170,000, 55,000 and 16,000.
- Pictures of every version at full detail, and of the street car at every level.

## Limits

- Not measured: curvature continuity after blending, self-intersection, frame time in an engine.
- Cut vertices are placed on the surface by iteration; there is no certificate. The result is a mesh with no STEP export.
- The mirror housings, seats and wing are simple shapes. No baked occlusion, collision mesh or damage parts.

## Next

Bring the master surface and blend forms into Firmament, where the outlines would be ordinary Profiles, and retire the sports-coupe
fixtures once that builds this car.
