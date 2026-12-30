import type { Matrix4 } from "three";
import type { TelosField } from "./contracts.js";

/** Conservative physical-pixel scissor. Keep the shader's full-screen ray
 * interpolation, including when the eye plane cuts through the field. */
export function fieldRect(bounds: TelosField["bounds"], localVP: Matrix4, width: number, height: number) {
  const { minimum: lo, maximum: hi } = bounds;
  const m = localVP.elements;
  let left = Infinity, top = Infinity, right = -Infinity, bottom = -Infinity;
  for (let i = 0; i < 8; i++) {
    const x = i & 1 ? hi[0] : lo[0], y = i & 2 ? hi[1] : lo[1], z = i & 4 ? hi[2] : lo[2];
    const w = m[3]*x + m[7]*y + m[11]*z + m[15];
    if (!(w > 0)) return { x: 0, y: 0, width, height };
    const u = (1 + (m[0]*x + m[4]*y + m[8]*z + m[12])/w) * width / 2;
    const v = (1 - (m[1]*x + m[5]*y + m[9]*z + m[13])/w) * height / 2;
    left = Math.min(left, u); top = Math.min(top, v);
    right = Math.max(right, u); bottom = Math.max(bottom, v);
  }
  const x = Math.max(0, Math.floor(left) - 1), y = Math.max(0, Math.floor(top) - 1);
  return { x, y, width: Math.min(width, Math.ceil(right) + 1) - x,
    height: Math.min(height, Math.ceil(bottom) + 1) - y };
}
