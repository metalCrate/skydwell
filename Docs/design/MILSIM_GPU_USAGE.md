---
title: "MilSim CPU and GPU Usage"
status: design-note
last_verified: "2026-12-14"
sources:
  - "../CONTRACTS.md"
  - "VISUALIZATION.md"
---

# MilSim CPU and GPU Usage

For a 32×32 or 64×64 IIR seeker, keeping rasterization on the CPU does **not** lose performance—it is usually **faster end-to-end** than using a GPU. You only start losing performance on the CPU once you scale up to high-resolution targeting pods (256×256+), complex multi-thousand-triangle meshes, or dozens of simultaneous imaging seekers.

---

## 1. Do You Actually Lose Performance on the CPU?

GPUs win on **throughput** (millions of pixels and triangles), not **latency** on tiny buffers. Do the arithmetic on a missile FPA:

* **Tiny memory footprint:** A 32×32 buffer is 1,024 pixels (2–4 KB); a 64×64 buffer is 4,096 pixels (8–16 KB). Both sit entirely inside a CPU core's L1 cache.
* **Tiny scene complexity:** Inside a narrow 2°–4° missile seeker FOV, only a handful of objects exist—1–2 airframes decomposed into ~6–10 thermal primitives (nozzle, plume, fuselage, wings) plus 10–30 flare sprites and a coarse cloud/terrain sample.
* **Actual CPU cost:** A SIMD software rasterizer drawing ~50 primitives into a 64×64 L1-resident buffer takes roughly **10–40 microseconds** per missile. Even 10 active Gen-4 IIR missiles updating at 50 Hz consume under **0.4 ms** of CPU time per rendered frame—and every missile is embarrassingly parallel across worker threads.
* **Why a GPU loses at this scale:** Because missile guidance runs inside your CPU physics loop, a GPU-rendered IIR frame requires a **GPU → CPU readback**:
* **Synchronous readback** forces a hard pipeline sync point where the CPU stalls waiting for the GPU queue to drain, cratering frame rate.
* **Asynchronous readback** (such as Unity's `AsyncGPUReadback` or Vulkan staging buffers) avoids stalling, but adds **1–3+ visual frames of latency**—roughly 16–50 ms of frame-rate-dependent lag that corrupts 50–100 Hz terminal guidance.



**When CPU *does* hit a wall:** If you later want 256×256+ FLIR targeting pods, detailed 3D aircraft meshes with per-pixel thermal material maps, volumetric cloud raymarching inside the seeker, or 50+ simultaneous IIR drones/missiles in the air at once.

---

## 2. Exact Benefits of the CPU-Side Approach

| Benefit | Why It Matters for This Simulator |
| --- | --- |
| **Zero-latency, same-tick coupling** | Missile guidance at tick $t_n$ reads the exact thermal frame from $t_n$ inside the fixed-timestep loop, completely decoupled from rendering FPS. |
| **Replay determinism** | Bit-exact hashes apply to the same binary, OS, ISA and pinned runtime and CPU feature settings. Compare cross-OS and cross-ISA values within documented tolerances. |
| **Fast, zero-dependency headless CI** | `SimCli` runs thousands of terminal IIR engagements per minute on cheap CPU-only CI runners with zero graphics drivers, window systems, or GPU allocations. |
| **Zero engine coupling & 100% WYSIWYG parity** | The exact pixel buffer that steered the missile is uploaded as a texture to the Replay Inspector—no chance of the engine's visual shader diverging from the seeker's logic. |

---

## 3. How to Keep Those Same Benefits on a GPU

If you eventually need GPU compute for high-resolution IIR/FLIR or massive seeker counts, you can preserve almost all of the advantages above—provided you **do not** use the game engine's visual camera pipeline (`Camera.Render` / `SubViewport`) and instead follow five strict rules:

### 1. Decouple from the Engine via Standalone Compute

Run IIR inside a standalone headless **Vulkan Compute** or **WebGPU (`wgpu` / Dawn)** context owned by `SimCore`, completely separate from Godot's or Unity's renderer. This keeps `SimCli` engine-free and lets you dispatch seeker frames on your fixed simulation clock instead of the engine's visual frame rate.

### 2. Move the Tracker Reduction onto the GPU (Kill Pixel Readbacks)

Never copy full thermal textures back to the CPU during normal flight. Chain a second compute shader immediately after rasterization that runs a **shared-memory parallel tree reduction** to compute the target centroid, bounding box, peak radiance, and template correlation score directly on the GPU.

* Read back only a single **32-byte result struct** per missile (batched into one tiny staging buffer for all active missiles).
* Copy the full thermal image to a display texture *only* for the single missile currently open in the Replay Inspector.

### 3. Turn Variable Async Latency into a Fixed Deterministic Delay

An asynchronous readback returning "whenever the GPU finishes" breaks determinism because fast and slow GPUs return results on different ticks. Instead, enforce a **deterministic ring-buffered pipeline delay**:

* Dispatch seeker frame for tick $t_n$ asynchronously.
* Always consume that result at tick $t_{n + k}$ (for example, $k = 1$ guidance step, or 10–20 ms—which closely mirrors real FPA readout and FPGA processing latency anyway).
* Only block on a fence if the GPU has not finished by tick $t_{n + k}$. Fast GPUs never inject early results; normal GPUs never stall the CPU.

### 4. Enforce Determinism With Integer / Fixed-Point Shaders

Even with strict SPIR-V flags like `NoContraction` or `FloatControls2`, floating-point rounding and FMA contraction still diverge subtly across NVIDIA, AMD, Intel, and Mesa drivers, and fixed-function hardware rasterizers have vendor-specific edge tie-breaking rules. To keep GPU results reproducible:

* **Compute in integer / fixed-point radiance** (e.g., `uint16` or `uint32` counts—matching real 14-bit IR focal plane ADCs) and write a deterministic compute-shader rasterizer rather than relying on the fixed-function graphics pipeline.
* **Ban floating-point atomics** (`atomicAdd` on floats sums in non-deterministic warp completion order). Use fixed-order tree reductions in shared memory or integer atomics.
* If you keep floating-point shaders for speed, relax cross-vendor CI assertions from bit-exact hashes to bounded tolerances (e.g., centroid error under 0.5 px or SSIM thresholds).

### 5. Run Headless CI on Software Vulkan (`Lavapipe` / `SwiftShader`)

On GPU-less CI servers, point your Vulkan/WebGPU backend at **Mesa Lavapipe** (Linux) or **SwiftShader** (Windows). Lavapipe is a full Vulkan CPU ICD that executes your exact SPIR-V compute shaders via LLVM JIT with identical fences, buffers, and validation layers. While Lavapipe is roughly 100–1,000× slower than a discrete GPU at 1080p, it is plenty fast for correctness tests on 64×64 IIR buffers—keeping your headless test pipeline intact.

---

## Practical Decision Rule

Keep v1 CPU-side behind `IIirRasterizer` in the [canonical contracts](../CONTRACTS.md). Return `SeekerTrackResult` and accept caller-provided pixel scratch when the inspector needs pixels. Preserve the same boundary for a later GPU backend.
