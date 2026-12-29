import type { TelosDevice } from "./device.js";
import type { TelosField, TelosDepthMode } from "./contracts.js";
import { telosLayouts } from "./frameState.js";
const vertexLayout: GPUVertexBufferLayout = {
  arrayStride: 12,
  attributes: [{ shaderLocation: 0, offset: 0, format: "float32x3" }],
};

// rgba32float must work without the optional float32-filterable feature.
// Auto layout would infer a filtering sampler for textureSample.
function fieldLayout(device: GPUDevice) {
  const visibility = GPUShaderStage.FRAGMENT;
  return device.createPipelineLayout({
    bindGroupLayouts: [device.createBindGroupLayout({
      entries: [
        { binding: 0, visibility, buffer: { type: "uniform" } },
        { binding: 1, visibility, texture: { sampleType: "unfilterable-float" } },
        { binding: 2, visibility, sampler: { type: "non-filtering" } },
      ],
    })],
  });
}

const drawLayout = (owner: TelosDevice, kind: "surfaces" | "strokes") => {
  const layouts = telosLayouts(owner);
  return owner.device.createPipelineLayout({ bindGroupLayouts: [layouts.frame, layouts[kind]] });
};
/** Surfaces into the shadow map: the mesh vertex shader, depth only, one sample. */
export function shadowPipeline(owner: TelosDevice) {
  return owner.resources.pipeline(JSON.stringify(["telos-mesh/2", "shadow"]), () => owner.device.createRenderPipeline({
    label: "telos-shadow",
    layout: drawLayout(owner, "surfaces"),
    vertex: { module: owner.resources.module("telos-mesh/2", owner.shaders.frame + owner.shaders.mesh), entryPoint: "vertex",
      buffers: [vertexLayout, { arrayStride: 12, attributes: [{ shaderLocation: 1, offset: 0, format: "float32x3" }] }] },
    primitive: { topology: "triangle-list", cullMode: "none" },
    depthStencil: { format: "depth32float", depthWriteEnabled: true, depthCompare: "less", depthBias: 1, depthBiasSlopeScale: 1.5 },
  }));
}

/** Cache identity includes shader semantics, drawing state and authoritative attachment formats. */
export function telosPipeline(
  owner: TelosDevice,
  kind: "mesh" | "line" | "overlay-mesh" | "overlay-line",
  artifact?: TelosField["artifact"],
  depthMode?: TelosDepthMode,
  transparent = false,
) {
  const format = owner.format,
    resources = owner.resources;
  const resolvedDepth =
    depthMode ??
    (kind.startsWith("overlay")
      ? "always-on-top"
      : kind.includes("line")
        ? "depth-biased"
        : "depth-tested");
  const id =
    artifact?.shaderId ??
    "telos-" + (kind.includes("mesh") ? "mesh/2" : "line/3");
  const key = JSON.stringify([
    id,
    kind,
    resolvedDepth,
    format,
    "depth32float",
    owner.sampleCount,
    transparent,
    artifact?.vertexEntryPoint ?? "vertex",
    artifact?.fragmentEntryPoint ?? "fragment",
  ]);
  const shader = resources.module(
    id,
    artifact?.wgsl ??
      owner.shaders.frame + (kind.includes("mesh") ? owner.shaders.mesh : owner.shaders.line),
  );
  return resources.pipeline(key, () =>
    owner.device.createRenderPipeline({
      label: key,
      layout: !artifact
        ? drawLayout(owner, kind.includes("mesh") ? "surfaces" : "strokes")
        : artifact.bindings[1]?.kind === "rgba32float"
          ? fieldLayout(owner.device)
          : "auto",
      vertex: {
        module: shader,
        entryPoint: artifact?.vertexEntryPoint ?? "vertex",
        buffers: artifact
          ? [
              {
                arrayStride: artifact.capabilities.includes(
                  "telos-field-rays/2",
                )
                  ? 76
                  : 72,
                attributes: [
                  ...[0, 1, 2].map((i) => ({
                    shaderLocation: i,
                    offset: i * 12,
                    format: "float32x3" as const,
                  })),
                  { shaderLocation: 3, offset: 36, format: "float32x4" },
                  { shaderLocation: 4, offset: 52, format: "float32x4" },
                  { shaderLocation: 5, offset: 68, format: "float32" },
                  ...(artifact.capabilities.includes("telos-field-rays/2")
                    ? [
                        {
                          shaderLocation: 6,
                          offset: 72,
                          format: "float32" as const,
                        },
                      ]
                    : []),
                ],
              },
            ]
          : kind.includes("mesh")
            ? [
                vertexLayout,
                {
                  arrayStride: 12,
                  attributes: [
                    { shaderLocation: 1, offset: 0, format: "float32x3" },
                  ],
                },
              ]
            : [
                {
                  arrayStride: 28,
                  stepMode: "instance",
                  attributes: [
                    { shaderLocation: 0, offset: 0, format: "float32x3" },
                    { shaderLocation: 1, offset: 12, format: "float32x3" },
                    { shaderLocation: 2, offset: 24, format: "uint32" },
                  ],
                },
              ],
      },
      fragment: {
        module: shader,
        entryPoint: artifact?.fragmentEntryPoint ?? "fragment",
        targets: [
          {
            format,
            blend: {
              color: {
                srcFactor: "src-alpha",
                dstFactor: "one-minus-src-alpha",
                operation: "add",
              },
              alpha: {
                srcFactor: "one",
                dstFactor: "one-minus-src-alpha",
                operation: "add",
              },
            },
          },
        ],
      },
      primitive: { topology: "triangle-list", cullMode: "none" },
      multisample: { count: owner.sampleCount },
      depthStencil: {
        format: "depth32float",
        depthWriteEnabled:
          !transparent && !kind.includes("line") && !kind.startsWith("overlay"),
        depthBias:
          resolvedDepth === "depth-biased" && kind.includes("mesh") ? -1 : 0,
        depthCompare:
          resolvedDepth === "always-on-top"
            ? "always"
            : kind.includes("line")
              ? "less-equal"
              : "less",
      },
    }),
  );
}
