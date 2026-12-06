import { createReadStream, existsSync } from 'node:fs';
import { cp, stat } from 'node:fs/promises';
import { extname, join, resolve, sep } from 'node:path';
import { fileURLToPath } from 'node:url';

const runtimeDirectory = fileURLToPath(new URL('./runtime/', import.meta.url));
const aotRuntimeDirectory = fileURLToPath(new URL('./runtime-aot/', import.meta.url));
const publicPath = '/aetheris-runtime/';
const aotPublicPath = '/aetheris-runtime-aot/';
const mime = new Map([['.js', 'text/javascript'], ['.json', 'application/json'], ['.wasm', 'application/wasm'], ['.pdb', 'application/octet-stream'], ['.dat', 'application/octet-stream']]);

/** Serves one runtime folder at a public path in the development server. */
function serveRuntime(server, prefix, directory) {
  server.middlewares.use(prefix, async (request, response, next) => {
    const relative = decodeURIComponent((request.url ?? '').split('?')[0]).replace(/^\/+/, '');
    const path = resolve(directory, relative);
    const runtimeRoot = resolve(directory);
    if (path !== runtimeRoot && !path.startsWith(runtimeRoot + sep)) return next();
    if (!existsSync(path)) return next();
    const file = await stat(path);
    if (!file.isFile()) return next();
    response.setHeader('Content-Type', mime.get(extname(path)) ?? 'application/octet-stream');
    // Development packages are replaced at the same preview version. Avoid
    // stale boot assets and Chromium private-context cache write failures
    // for the larger managed compiler assemblies.
    response.setHeader('Cache-Control', 'no-store');
    response.setHeader('Content-Length', file.size);
    createReadStream(path).pipe(response);
  });
}

/**
 * `aotWorker` runs geometry on the AOT runtime in the development server too, as production does: builds are many
 * times faster than on the interpreted development runtime, at the cost of an AOT SDK build
 * (`npm run build:production`). It defaults to the AETHERIS_DEV_AOT=1 environment variable, and requires the AOT
 * package when set.
 */
export function aetherisCad(options = {}) {
  let outputDirectory; let production = false; let aotWorker = false;
  return {
    name: 'aetheris-cad-runtime',
    enforce: 'pre',
    config: (_, environment) => {
      production = environment.command === 'build' && environment.mode === 'production';
      aotWorker = environment.command === 'serve' && (options.aotWorker ?? process.env.AETHERIS_DEV_AOT === '1');
      if ((production || aotWorker) && !existsSync(aotRuntimeDirectory))
        throw new Error(production ? 'Production requires the AOT SDK package. Run npm run sdk:install:production.'
          : 'The AOT development worker requires the AOT SDK package. Run npm run sdk:install:production, or unset AETHERIS_DEV_AOT.');
      return { define: { __AETHERIS_RUNTIME_BASE__: JSON.stringify(publicPath),
        __AETHERIS_WORKER_RUNTIME_BASE__: JSON.stringify(production || aotWorker ? aotPublicPath : publicPath) },
        optimizeDeps: { exclude: ['@aetheris/cad'] } };
    },
    configResolved: config => { outputDirectory = config.build.outDir; },
    configureServer(server) {
      serveRuntime(server, publicPath, runtimeDirectory);
      if (aotWorker) serveRuntime(server, aotPublicPath, aotRuntimeDirectory);
    },
    configurePreviewServer(server) {
      server.middlewares.use((request, response, next) => {
        const path = (request.url ?? '').split('?')[0];
        if (path.startsWith(aotPublicPath) || path.startsWith(publicPath)) {
          // Manifest-fingerprinted runtime assets are immutable. Boot files keep
          // a short freshness window so a newly deployed manifest is observed.
          response.setHeader('Cache-Control', /\.[a-z0-9]{10,}\.(?:wasm|dll|js|dat)$/.test(path)
            ? 'public, max-age=31536000, immutable' : 'public, max-age=300');
        }
        next();
      });
    },
    async writeBundle() {
      await cp(runtimeDirectory, join(outputDirectory, 'aetheris-runtime'), { recursive: true });
      if (production) await cp(aotRuntimeDirectory, join(outputDirectory, 'aetheris-runtime-aot'), { recursive: true });
    }
  };
}

export default aetherisCad;
