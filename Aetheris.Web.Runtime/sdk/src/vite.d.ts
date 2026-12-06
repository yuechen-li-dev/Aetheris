import type { Plugin } from 'vite';
export interface AetherisCadOptions {
  /** Run geometry on the AOT runtime in the development server too (default: AETHERIS_DEV_AOT=1). Needs the AOT package. */
  aotWorker?: boolean;
}
export declare function aetherisCad(options?: AetherisCadOptions): Plugin;
export default aetherisCad;
