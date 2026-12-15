# Digital stock playback in Helios

A verified LinuxCNC build can request a display sidecar with `stockPreview: true`. The final controller replay exposes the center height of each column and the corresponding STEP target. The browser runtime run-length encodes the pair as a count and two float32 values, little endian, then base64. The sidecar stays outside job JSON, the controller receipt and the downloaded package. CPU checks still decide whether the job can post.

## Playback

Helios indexes the selected program's feed events by 16 × 16 tiles in part coordinates. One WebGPU invocation owns each column. The shader applies the flat, axial point, ramp and signed circular sweep rules. Retracts and traverses move the tool without removing stock. The prefix buffer excludes the motion under the playhead, so a partial sweep can be reversed. Forward playback advances the prefix. A longer jump can restore a cached pass boundary within a 64 MiB budget.

Telos owns the canvas, WebGPU device and render attachments. The stock mesh reads heights directly from storage. Playback uses a coarser display grid while cutting at the verification pitch. Pausing restores full resolution. A single readback on opening compares all final heights against the CPU sidecar. Contact shows removal during the last millimetre of the current feed. Deviation uses the local 3 × 3 STEP height envelope for display. Neither overlay replaces the interval checks, fixture checks or pass checks.

## Production check

In Chrome on an NVIDIA Ampere adapter, the original bearing mount and the two tool-comparison jobs (original order and grouped passes) each had zero final cells differing by more than 0.001 mm across 1,400,000 columns at 0.1 mm pitch. The original job cached ten pass boundaries. A 2.51 second sample during playback counted 317 GPU queue submissions on the stock canvas and waited for the queue to drain. This is a local rendering observation. It does not measure CAM compilation speed or machine cycle time.

The browser regression in Helios `tests/cam.spec.ts` seeks partway into roughing, finishes, seeks back and checks the same canvas pixels. It also checks the locked package. A separate production run disabled WebGPU on reopening the panel and reached the CPU top view.

The current preview requires one verified +Z setup. Columns cannot show hidden cavities. The holder sleeve length is schematic. A 2D replay and CPU final top view remain available without WebGPU.
