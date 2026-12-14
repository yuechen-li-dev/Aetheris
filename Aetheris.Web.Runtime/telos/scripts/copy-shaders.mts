import { cp, mkdir, rm } from "node:fs/promises";

const destination = process.argv[2];
if (!destination) throw new Error("Pass the TypeScript output directory.");
await mkdir(`${destination}/shaders`, { recursive: true });
await cp(new URL("../src/shaders/", import.meta.url), `${destination}/shaders`, {
  recursive: true,
});
// Share strip winding and the packed column layout with the worker benchmark.
await cp(new URL("../../sdk/src/prism.wgsl", import.meta.url), `${destination}/shaders/prism.wgsl`);
// Remove output from the former embedded-source module after incremental builds.
await rm(`${destination}/shaders.js`, { force: true });
await rm(`${destination}/shaders.d.ts`, { force: true });
