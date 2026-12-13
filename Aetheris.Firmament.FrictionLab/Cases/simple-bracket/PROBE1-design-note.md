# Simple bracket geometry

The two legs share a 10 by 10 mm heel in the XZ section. Trace the six
exposed sides once, then extrude the section 20 mm. The normal of the XZ
plane points toward negative Y, so the extrusion starts at minus the width
and ends at zero to preserve the original world coordinates.

| Leg | X (mm) | Y (mm) | Z (mm) |
| --- | --- | --- | --- |
| Foot | 0 to 60 | 0 to 20 | 0 to 10 |
| Upright | 0 to 10 | 0 to 20 | 0 to 60 |

The section area is 60 × 10 + 50 × 10 = 1,100 mm². The solid volume is
22,000 mm³. The two named rectangles in the layout share a wall thickness,
so a thickness edit moves the inside corner with both legs.
