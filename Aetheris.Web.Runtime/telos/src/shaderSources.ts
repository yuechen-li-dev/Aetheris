export interface TelosShaderSources {
  /** Camera, lights and shadow lookup, prefixed to every Telos shader and to custom passes. */
  frame: string;
  mesh: string;
  line: string;
  background: string;
  temporal?: string;
}

async function loadShader(url: URL): Promise<string> {
  try {
    const response = await fetch(url);
    if (!response.ok) throw new Error(`HTTP ${response.status}`);
    return await response.text();
  } catch (cause) {
    throw new Error(`telos-shader-load: ${url.pathname}`, { cause });
  }
}

export const loadPrismShader = () => loadShader(new URL("./shaders/prism.wgsl", import.meta.url));

/** Static asset URLs work in native ESM and are rewritten by browser bundlers. */
export async function loadTelosShaders(): Promise<TelosShaderSources> {
  const [frame, mesh, line, background] = await Promise.all([
    loadShader(new URL("./shaders/frame.wgsl", import.meta.url)),
    loadShader(new URL("./shaders/mesh.wgsl", import.meta.url)),
    loadShader(new URL("./shaders/line.wgsl", import.meta.url)),
    loadShader(new URL("./shaders/background.wgsl", import.meta.url)),
  ]);
  // Optional temporal assets never gate the existing viewport path.
  const temporal = await Promise.all([
    loadShader(new URL("./shaders/temporal-policy.wgsl", import.meta.url)),
    loadShader(new URL("./shaders/temporal-resolve.wgsl", import.meta.url)),
  ]).then(parts => parts.join("\n")).catch(() => undefined);
  return { frame, mesh, line, background, temporal };
}
