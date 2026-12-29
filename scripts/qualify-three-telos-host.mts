// Run tests/host-witness.ts in Chromium. With --software it needs no GPU.
//   npm --prefix Aetheris.Web.Runtime/telos run build:witness
//   node scripts/qualify-three-telos-host.mts <path to playwright's index.mjs> [--software] [--executable <browser>]
import { createServer } from "node:http";
import { readFile } from "node:fs/promises";
import { resolve, extname, sep } from "node:path";
import { pathToFileURL, fileURLToPath } from "node:url";

const repo = resolve(fileURLToPath(new URL("..", import.meta.url)));
const [modulePath, ...options] = process.argv.slice(2);
if (!modulePath) throw new Error("Pass an explicit Playwright module path.");
const { chromium } = await import(pathToFileURL(resolve(modulePath)).href);
const types: Record<string, string> = { ".js": "text/javascript", ".html": "text/html", ".wgsl": "text/plain" };
const server = createServer(async (request, response) => {
  try {
    const file = resolve(repo, "." + decodeURIComponent(new URL(request.url!, "http://localhost").pathname));
    if (!file.startsWith(repo + sep)) throw new Error("outside repo");
    const data = await readFile(file);
    response.setHeader("Content-Type", types[extname(file)] ?? "application/octet-stream");
    response.end(data);
  } catch {
    response.statusCode = 404;
    response.end("not found");
  }
});
await new Promise<void>((done) => server.listen(0, "127.0.0.1", done));
const { port } = server.address() as { port: number };
const executable = options.indexOf("--executable");
const software = ["--enable-unsafe-webgpu", "--enable-features=Vulkan,WebGPU", "--use-webgpu-adapter=swiftshader", "--use-vulkan=swiftshader", "--ignore-gpu-blocklist"];
const browser = await chromium.launch({
  executablePath: executable < 0 ? undefined : options[executable + 1],
  args: options.includes("--software") ? ["--no-sandbox", ...software] : [],
});
try {
  const page = await browser.newPage({ viewport: { width: 700, height: 900 } });
  const crashes: string[] = [];
  page.on("pageerror", (error: Error) => crashes.push(String(error)));
  await page.goto(`http://127.0.0.1:${port}/Aetheris.Web.Runtime/telos/tests/host-browser.html`);
  await page.waitForFunction(() => Boolean((window as unknown as { telosHost?: unknown }).telosHost), null, { timeout: 180000 });
  const report = await page.evaluate(() => (window as unknown as { telosHost: { status: string } }).telosHost);
  console.log(JSON.stringify({ ...report, crashes }, null, 2));
  if (report.status !== "PASS" || crashes.length) process.exitCode = 1;
} finally {
  await browser.close();
  server.close();
}
