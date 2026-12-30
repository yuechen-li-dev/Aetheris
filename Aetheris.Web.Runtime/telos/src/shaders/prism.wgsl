// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Yuechen Li. Part of Three Telos; licence text in Aetheris.Web.Runtime/telos/LICENSE.
// Adjacent columns share their vertices, except across original B-rep face boundaries.
// xy and tangent are canonical samples chosen by the kernel for both cap and rail.
struct Column {
    xy: vec2f,
    tangent: vec2f,
    bottom: f32,
    top: f32,
    firstIndex: u32,  // 0xffffffff at the end of each strip
    vertex: u32,
}
@group(0) @binding(0) var<storage, read> columns: array<Column>;
@group(0) @binding(1) var<storage, read_write> mesh: array<u32>;

fn strip(i: u32, capVertices: u32, capIndices: u32) {
    let count = arrayLength(&columns);
    if (i >= count) { return; }
    let col = columns[i];
    let normal = normalize(vec2f(col.tangent.y, -col.tangent.x));
    for (var row = 0u; row < 2u; row++) {
        let p = 6u*(capVertices+i) + 3u*row;
        let n = 6u*(capVertices+count) + p;
        mesh[p] = bitcast<u32>(col.xy.x);
        mesh[p+1] = bitcast<u32>(col.xy.y);
        mesh[p+2] = bitcast<u32>(select(col.bottom, col.top, row == 1u));
        mesh[n] = bitcast<u32>(normal.x);
        mesh[n+1] = bitcast<u32>(normal.y);
        mesh[n+2] = 0u;
    }
    if (col.firstIndex != 0xffffffffu) {
        let j = 12u*(capVertices+count) + 2u*capIndices + col.firstIndex;
        let v = col.vertex;
        mesh[j] = v;
        mesh[j+1] = v+2u;
        mesh[j+2] = v+1u;
        mesh[j+3] = v+1u;
        mesh[j+4] = v+2u;
        mesh[j+5] = v+3u;
    }
}

// Worker benchmark: strips only, mirrored cap assembled by the CPU.
@compute @workgroup_size(64)
fn extrude(@builtin(global_invocation_id) id: vec3u) {
    strip(id.x, 0u, 0u);
}

// Telos: one immutable vertex/normal/index buffer, in SDK face-range order.
// Cap packet contains two counts, XYZ float32 words, then lower triangle indices.
@group(0) @binding(2) var<storage, read> cap: array<u32>;
@compute @workgroup_size(64)
fn resident(@builtin(global_invocation_id) id: vec3u) {
    let i = id.x;
    let vertices = cap[0];
    let indices = cap[1];
    let stride = 6u*(vertices + arrayLength(&columns));
    strip(i, vertices, indices);
    if (i < vertices) {
        let lo = 3u*i;
        let hi = lo + 3u*vertices;
        mesh[lo] = cap[2u+lo];
        mesh[lo+1u] = cap[3u+lo];
        mesh[lo+2u] = cap[4u+lo];
        mesh[hi] = cap[2u+lo];
        mesh[hi+1u] = cap[3u+lo];
        mesh[hi+2u] = bitcast<u32>(columns[0].top);
        mesh[stride+lo] = 0u;
        mesh[stride+lo+1u] = 0u;
        mesh[stride+lo+2u] = bitcast<u32>(-1.0f);
        mesh[stride+hi] = 0u;
        mesh[stride+hi+1u] = 0u;
        mesh[stride+hi+2u] = bitcast<u32>(1.0f);
    }
    if (3u*i < indices) {
        let src = 2u + 3u*(vertices+i);
        let dst = 2u*stride + 3u*i;
        for (var k = 0u; k < 3u; k++) {
            mesh[dst+k] = cap[src+k];
            mesh[dst+indices+k] = vertices + cap[src+((3u-k)%3u)];
        }
    }
}
