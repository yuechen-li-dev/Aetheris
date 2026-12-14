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

@compute @workgroup_size(64)
fn extrude(@builtin(global_invocation_id) id: vec3u) {
    let i = id.x;
    let count = arrayLength(&columns);
    if (i >= count) { return; }
    let col = columns[i];
    let normal = normalize(vec2f(col.tangent.y, -col.tangent.x));
    for (var row = 0u; row < 2u; row++) {
        let p = 6u*i + 3u*row;
        let n = 6u*count + p;
        mesh[p] = bitcast<u32>(col.xy.x);
        mesh[p+1] = bitcast<u32>(col.xy.y);
        mesh[p+2] = bitcast<u32>(select(col.bottom, col.top, row == 1u));
        mesh[n] = bitcast<u32>(normal.x);
        mesh[n+1] = bitcast<u32>(normal.y);
        mesh[n+2] = 0u;
    }
    if (col.firstIndex != 0xffffffffu) {
        let j = 12u*count + col.firstIndex;
        let v = col.vertex;
        mesh[j] = v;
        mesh[j+1] = v+2u;
        mesh[j+2] = v+1u;
        mesh[j+3] = v+1u;
        mesh[j+4] = v+2u;
        mesh[j+5] = v+3u;
    }
}
