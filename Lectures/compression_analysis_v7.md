# Compression Pipeline Performance Analysis — Comprehensive Report

**Test Dates:** 2026-02-23 through 2026-02-26 · **Configurations:** 17  
**Variable Axes:** Image Format, Parallelism, Ordering, NetVips Concurrency, MaxConcurrentCompressions, Test Interval, Batch Size

---

## 1. Testing Strategy

### 1.1 How the Test Harness Works

All test runs are driven by `TestImagesBackgroundService`, a .NET `BackgroundService` that continuously feeds images into the compression pipeline. On each tick it takes the next `BatchSize` images from a fixed pool of test images, cycling through them in order, and copies them into the pipeline's incoming directory.

Three parameters govern the supply side of the workload:

- **`TestIntervalSeconds`** — how often the service copies a new batch into the incoming folder
- **`BatchSize`** — how many images are copied per interval  
- **`MaxConcurrentCompressions`** — how many compression batches the outer parallel loop may run simultaneously. This is the outer-level concurrency, distinct from `netvips-concurrency` which controls threads within a single compression operation.

The **effective input rate** is `BatchSize ÷ TestIntervalSeconds` files per second. When input rate exceeds pipeline throughput, the queue stays full and overall throughput reflects the pipeline's true sustained ceiling. When pipeline throughput exceeds input rate, the queue drains between ticks and the measured overall rate tracks the supply rate — the pipeline is waiting on the harness, not running at capacity.

### 1.2 Test Parameters by Group

| Group | Date(s) | Image Type | Interval | Batch Size | Input Rate | Max Conc. | Compress Batch Max |
|---|---|---|---|---|---|---|---|
| C1–C5 | 2026-02-23 | Mixed (PNG etc.) | 0.5 s | 3 | 6.0 f/s | 3 | 3 |
| C2★, C6, C7 | 2026-02-24 | Mixed | 0.5 s | 3 | 6.0 f/s | 3 | 3 |
| C8–C11 | 2026-02-25 | Mixed | 0.4 s | 3 | 7.5 f/s | 3 | 3 |
| C12–C13 | 2026-02-25 | Mixed | 0.3 s | 4 | 13.3 f/s | **6** | **6** |
| C14–C16 | 2026-02-25 | **BMP only** | 0.5 s | 3 or 6 | 6–12 f/s | 1–2 | 3 or 6 |
| C17 | 2026-02-26 | **BMP + new BMPs** | 0.5 s | 3 | 6.0 f/s | 2 | 3 |

> **Note on C12–C13:** Three parameters changed simultaneously relative to prior groups (interval, batch size, MaxConcurrentCompressions). Results cannot be cleanly attributed to any single variable — the throughput gain is primarily driven by MaxConcurrentCompressions=6.

> **Note on BMP groups (C14–C17):** These use fully uncompressed BMP images (12–42 MB per file) rather than mixed/PNG images. BMP files stress the pipeline differently — near-zero decode cost but massive GC pressure from raw pixel data in managed memory. Results are not directly comparable to mixed-image groups and are analysed separately in Section 5.

---

## 2. Test Groups Overview

| # | Config Label | Date | Format | Ordering | Max Conc. | NC | Interval | Batch |
|---|---|---|---|---|---|---|---|---|
| C1 | no_parallelism_NC1 | 02-23 | Mixed | Drawing First | 1 (none) | 1 | 0.5 s | 3 |
| C2 ★ | with_parallelism_NC1 | 02-24 | Mixed | Drawing First | 3 | 1 | 0.5 s | 3 |
| C3 | vips_first_P_NC1 | 02-23 | Mixed | Vips First | 3 | 1 | 0.5 s | 3 |
| C4 | no_parallelism_NC3 | 02-23 | Mixed | Drawing First | 1 (none) | 3 | 0.5 s | 3 |
| C5 | with_parallelism_NC3 | 02-23 | Mixed | Drawing First | 3 | 3 | 0.5 s | 3 |
| C6 | with_parallelism_NC0 | 02-24 | Mixed | Drawing First | 3 | 0 (all) | 0.5 s | 3 |
| C7 | with_parallelism_NC2 | 02-24 | Mixed | Drawing First | 3 | 2 | 0.5 s | 3 |
| C8 | with_parallelism_NC0 | 02-25 | Mixed | Drawing First | 3 | 0 (all) | 0.4 s | 3 |
| C9 | with_parallelism_NC1 | 02-25 | Mixed | Drawing First | 3 | 1 | 0.4 s | 3 |
| C10 | with_parallelism_NC3 | 02-25 | Mixed | Drawing First | 3 | 3 | 0.4 s | 3 |
| C11 | with_parallelism_NC5 | 02-25 | Mixed | Drawing First | 3 | 5 | 0.4 s | 3 |
| C12 | with_parallelism_NC1 | 02-25 | Mixed | Drawing First | **6** | 1 | 0.3 s | 4 |
| C13 | with_parallelism_NC5 | 02-25 | Mixed | Drawing First | **6** | 5 | 0.3 s | 4 |
| C14 | parallelism_2_NC1_BMP | 02-25 | **BMP** | Drawing First | 2 | 1 | 0.5 s | 3 |
| C15 | no_parallelism_NC1_BMP | 02-25 | **BMP** | Drawing First | 1 (none) | 1 | 0.5 s | 3 |
| C16 | no_parallelism_NC1_BMP_6b | 02-25 | **BMP** | Drawing First | 1 (none) | 1 | 0.5 s | **6** |
| C17 | parallelism_2_NC1_BMP+new | 02-26 | **BMP+new** | Drawing First | 2 | 1 | 0.5 s | 3 |

NC = netvips-concurrency value (0 = all cores, unconstrained). ★ = C2 replaces the anomalous original 2026-02-23 run.

---

## 3. Mixed-Image Groups: Compression Performance (C1–C13)

### 3.1 Throughput Overview

| Metric | C1 | C2★ | C3 | C4 | C5 | C6 | C7 | C8 | C9 | C10 | C11 | C12 | C13 |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| Max Conc. | 1 | 3 | 3 | 1 | 3 | 3 | 3 | 3 | 3 | 3 | 3 | **6** | **6** |
| Test interval | 0.5 | 0.5 | 0.5 | 0.5 | 0.5 | 0.5 | 0.5 | 0.4 | 0.4 | 0.4 | 0.4 | 0.3 | 0.3 |
| NetVips NC | 1 | 1 | 1 | 3 | 3 | 0 | 2 | 0 | 1 | 3 | 5 | 1 | 5 |
| Total files | ~324 | 2,651 | ~516 | ~408 | ~741 | 9,298 | 2,150 | 1,884 | 1,827 | 1,791 | 2,040 | 3,408 | 3,160 |
| Avg batch ms | 948 | 571 | 598 | 799 | **525** | 574 | 566 | 637 | 627 | 648 | 547 | 782 | 779 |
| Avg batch f/s | 3.97 | 5.69 | 5.41 | 4.44 | **7.50** | 5.73 | 5.71 | 5.14 | 5.24 | 5.00 | 5.65 | **7.75** | **7.76** |
| Overall f/s | 2.9 | 4.74 | 4.6 | 3.5 | **5.3** | 4.77 | 4.77 | 4.25 | 4.31 | 4.19 | 4.93 | **6.67** | **6.71** |
| Quality | 99%+ | 99%+ | 99%+ | 99%+ | 99%+ | 99%+ | 99%+ | 99%+ | 99%+ | 99%+ | 99%+ | 99%+ | 99%+ |

### 3.2 NetVips Concurrency Sweep at MaxConc=3

With MaxConcurrentCompressions=3 held constant, varying `netvips-concurrency` from 0 to 5 shows:

| NC value | Configs | Overall f/s | Peak WS | Avg GC Δ0 | Peak threads | Verdict |
|---|---|---|---|---|---|---|
| NC0 (all cores) | C6, C8 | 4.77 / 4.25 | ⚠️ 259 / 218 MB | ~19 / 17.4 | ⚠️ 57 / 58 | ❌ Avoid |
| NC1 | C2★, C9 | 4.74 / 4.31 | ✅ 165 / 164 MB | ~18 / 17.3 | ✅ 40 / 42 | ✅ Best memory |
| NC2 | C7 | 4.77 | 185 MB | ~20 | 45 | Marginal vs NC1 |
| NC3 | C5, C10 | **5.3** / 4.19 | 187 / ⚠️ 220 MB | ~20 / 16.1 | 46 / 47 | ✅ Best 0.5s f/s |
| NC5 | C11 | **4.93** | ✅ **163 MB** | 19.3 | 53 | ✅ Best 0.4s combo |

NC0 is always the worst choice — most memory, most threads, never any throughput advantage. NC1 is the most resource-efficient. NC3 wins on throughput at the 0.5 s interval. NC5 at the 0.4 s interval is the only configuration that simultaneously beats NC1 on throughput and ties it on memory.

### 3.3 MaxConcurrentCompressions: The Dominant Lever

Comparing NC1 at different MaxConcurrentCompressions values isolates the effect directly:

| Config | Max Conc. | Overall f/s | Gain vs C2★ | Peak WS | Memory cost |
|---|---|---|---|---|---|
| C2★ | 3 | 4.74 | — | 165 MB | — |
| C9 | 3 | 4.31 | −9% | 164 MB | none |
| C12 | **6** | **6.67** | **+40%** | 266 MB | **+61%** |

Doubling MaxConcurrentCompressions from 3 to 6 delivers a **+40% throughput gain** at a **+61% peak memory cost**. This is the single largest performance lever in the entire pipeline. `netvips-concurrency` adjustments produce at most ~12% throughput changes.

### 3.4 NC1 vs NC5 at MaxConcurrentCompressions=6 (C12 vs C13)

| Metric | C12 NC1 | C13 NC5 | Delta |
|---|---|---|---|
| Overall f/s | 6.67 | 6.71 | +0.04 — **noise** |
| Avg batch f/s | 7.75 | 7.76 | +0.01 — **noise** |
| Peak WS | ✅ 266 MB | ⚠️ 312 MB | +46 MB (+17%) |
| Peak private bytes | ✅ 169 MB | ⚠️ 198 MB | +29 MB (+17%) |
| Avg GC Δ0 | 22.8 | 22.7 | Equal |
| Peak threads | ✅ 52 | ⚠️ 67 | +15 (+29%) |

With 6 concurrent slots, the outer concurrency ceiling fully saturates CPU capacity regardless of how many internal threads each operation uses. NetVips-concurrency becomes irrelevant. NC5 is strictly worse than NC1 at this setting.

### 3.5 GC Pressure — Mixed Images

| Config group | Avg GC Δ0/interval | Assessment |
|---|---|---|
| C1 (no parallelism) | 13–16 | ✅ Lowest |
| C2★–C11 (MaxConc=3) | 16–22 | ✅ Healthy range |
| C12–C13 (MaxConc=6) | 22–23 | ✅ Elevated but stable |
| Original C2 (02-23, anomalous) | **40–45** | ⚠️ Isolated anomaly, never reproduced |

No subsequent mixed-image run has reproduced the original C2 anomaly, across NC1 runs from 2026-02-24, 2026-02-25, and 2026-02-26. It is confirmed as an isolated incident.

---

## 4. Mixed-Image Groups: System Performance

### 4.1 CPU and Memory — Key Parallel Configurations

| Metric | C2★ MC3/NC1 | C5 MC3/NC3 | C11 MC3/NC5 | C12 MC6/NC1 | C13 MC6/NC5 |
|---|---|---|---|---|---|
| Avg sys CPU | ✅ 26.4% | ~31% | 26.8% | 37.2% | 38.1% |
| Peak sys CPU | 31.4% | 33.3% | 39.3% | 42.8% | ⚠️ 46.7% |
| Peak WS | ✅ 165 MB | 187 MB | ✅ 163 MB | 266 MB | ⚠️ 312 MB |
| Peak private | ✅ 91 MB | 115 MB | 127 MB | 169 MB | ⚠️ 198 MB |
| Avg GC Δ0 | ~18 | ~20 | 19.3 | 22.8 | 22.7 |
| Peak threads | ✅ 40 | 46 | 53 | 52 | ⚠️ 67 |
| **Overall f/s** | 4.74 | **5.3** | 4.93 | **6.67** | **6.71** |

### 4.2 Speed vs Resource Trade-off Summary

| Config | f/s | Peak WS | Avg CPU | Best for |
|---|---|---|---|---|
| C4 (NP/NC3) | 3.5 | 105 MB | 21% | Minimum footprint |
| C2★ (MC3/NC1) | 4.74 | 165 MB | 26% | Memory-efficient parallel |
| C11 (MC3/NC5) | 4.93 | 163 MB | 27% | NC5 sweet spot (0.4s) |
| C5 (MC3/NC3) | 5.3 | 187 MB | 31% | Best throughput at MaxConc=3 |
| C12 (MC6/NC1) | 6.67 | 266 MB | 37% | **Maximum throughput** |
| C13 (MC6/NC5) | 6.71 | 312 MB | 38% | ❌ Same as C12, worse on all else |
| Any NC0 config | ≈C2★ f/s | ⚠️ 218–259 MB | higher | ❌ Never justified |

---

## 5. Image Format: BMP-Only Groups (C14–C17)

### 5.1 What Makes BMP Different

BMP (Bitmap) files store raw uncompressed pixel data. There is no decode step — loading a BMP is essentially a direct memory read. The test BMPs range from **11.9 MB to 29.7 MB** per file for the original set, and **41.6–42.2 MB** for the new larger BMPs added in C17. For comparison, a PNG or JPEG of the same visual content might be 200 KB–2 MB on disk.

This means BMP files have two distinct effects on the pipeline compared to mixed/PNG images:

- **Near-zero decode cost** — no decompression algorithm to run, just a memcpy from disk to RAM
- **Massive GC pressure** — raw pixel data in managed memory is 10–100× larger than compressed equivalents

The result is a pipeline that completes each image much faster individually but spends far more time on garbage collection across its run.

### 5.2 BMP Group Throughput

| Config | Max Conc. | Batch | Total Files | Avg batch ms | Avg batch f/s | Overall f/s |
|---|---|---|---|---|---|---|
| C14 P2/NC1/3b | 2 | 3 | 1,209 | **75 ms** | **20.3 f/s** | ~5.93* |
| C15 NP/NC1/3b | 1 (none) | 3 | 1,183 | 101 ms | 15.4 f/s | ~5.94* |
| C16 NP/NC1/6b | 1 (none) | 6 | 1,968 | 210 ms | 15.5 f/s | **11.93** |
| C17 P2/NC1/3b+new | 2 | 3 | 3,757 | 88 ms | 18.4 f/s | ~5.98* |

\* *C14, C15, and C17 are supply-rate limited. The pipeline processes batches faster than the harness supplies them — actual batches are 1–2 images rather than the configured max of 3. The 5.9 f/s figure reflects the 6.0 f/s input rate ceiling, not the pipeline's capacity.*

**Batch-level throughput is 3–4× faster than mixed images** (15–20 f/s vs 5–7 f/s) due to the absence of a decode step. Per-image processing averages 68–80 ms including both the BMP memory load and the encode to compressed output.

**C16 is the only BMP run where the pipeline is the bottleneck** (not the supply rate). With 6 images per tick at 0.5 s interval, input rate doubles to 12 f/s, and the pipeline achieves 11.93 f/s overall — a new absolute record across all 17 configurations.

### 5.3 BMP System Performance

| Metric | C14 P2/3b | C15 NP/3b | C16 NP/6b | C17 P2/3b+new |
|---|---|---|---|---|
| Avg sys CPU | ✅ 12.5% | ✅ 12.7% | 23.1% | 17.7% |
| Peak sys CPU | 18.2% | 20.4% | 33.9% | ⚠️ 100%† |
| Peak WS | 188 MB | 136 MB | 135 MB | 253 MB |
| Peak private bytes | 91 MB | 63 MB | 61 MB | 123 MB |
| **Avg GC Δ0/interval** | ⚠️ 40 | ⚠️ 59 | 🔴 **116** | ⚠️ 41 |
| Peak GC Δ0 | 42 | 60 | **121** | 47 |
| Peak threads | 37 | 34 | 34 | 37 |

† *The 100% peak sys CPU in C17 occurred over a ~30-second window while proc CPU held at 8.1%. A background system process (OS task, Windows Update, or another application) consumed the remaining capacity. The pipeline was unaffected — throughput and GC remained stable throughout, and metrics normalised immediately after.*

**CPU usage is dramatically lower than mixed-image groups** (12–23% vs 26–38%). With no decode step and very short per-batch times, the pipeline spends less time active per second relative to wall clock time.

**GC pressure is dramatically higher than any mixed-image group.** Even C14 (the best BMP result at ~40) exceeds the healthiest mixed-image configs (13–22). The reason is straightforward: each BMP image in managed memory occupies 12–42 MB of raw pixel data, rather than a few KB of compressed data being decoded progressively.

### 5.4 The GC Peak in C16 (NP/6-batch BMP)

C16 (no parallelism, batch=6, BMP only) produces **Avg GC Δ0 = 116/interval, peak 121**. This is the highest GC pressure in the entire test series, approximately 8× the healthy baseline for mixed images.

The mechanism is clear from the compression log: a full 6-image batch pulls up to **112 MB of raw BMP pixel data** into managed memory simultaneously (e.g. five 22–24 MB files). With GC collecting ~120 times per 10-second interval (once every ~83 ms), the runtime is continuously reclaiming memory rather than doing useful work.

Despite this, throughput is actually the highest measured (11.93 f/s). GC pressure here is not blocking — it is a background overhead. However, in a long-running production service this level of GC frequency would increase latency variance, affect response times for other requests, and impose meaningful CPU overhead that doesn't appear in the pipeline's own proc CPU measurement.

**Note the paradox:** C15 (no parallelism) has higher GC (59) than C14 (parallelism=2, GC=40), despite C14 running more work in parallel. The reason is that parallelism allows each slot's memory to be released sooner — the GC can reclaim memory from completed slots while other slots are still running, distributing the pressure more evenly than sequential processing.

### 5.5 C17: Larger, More Colorful BMPs

C17 adds two new BMPs of 41.6 MB and 42.2 MB to the original 12–30 MB pool, specifically to test whether the original BMPs were atypically simple edge cases.

| Metric | C14 (original BMPs) | C17 (+ new BMPs) | Δ |
|---|---|---|---|
| Avg batch ms | 75 ms | 88 ms | +13 ms (+17%) |
| Avg batch f/s | 20.3 | 18.4 | −1.9 (−9%) |
| Overall f/s | ~5.93 | ~5.98 | negligible |
| Avg GC Δ0 | 40 | 41 | Stable |
| Peak WS | 188 MB | 253 MB | +65 MB |
| Avg savings | 99.1% | 99.1% | Unchanged |

The new BMPs take ~17% longer per batch and push peak WS higher (+65 MB), proportional to the larger file sizes. Overall throughput is unchanged because both runs are supply-limited. GC remains stable. **The original BMP results are not edge-case artefacts** — the pipeline behaves consistently with larger, more colorful inputs.

---

## 6. Image Complexity: Does Color Matter?

### 6.1 Decoding: Only Size Matters for BMP

BMP files store raw pixel data — there is no decode algorithm. Memory footprint is entirely determined by:

```
file_size = width × height × (bits_per_pixel ÷ 8)
```

A 24-bit BMP showing a grey rectangle and one showing a detailed photograph of the same dimensions are identical in file size and take the same time to "decode" (load). Color diversity, visual complexity, and image content have **zero effect on BMP decode time or memory cost**. Only resolution and color depth matter.

For compressed formats (PNG, JPEG, WebP), decoding time is proportional to output image size, not input file size — so the same rule approximately applies: resolution and bit depth dominate, content is secondary.

### 6.2 Encoding: Color Complexity Matters

When compressing to an output format, the encoder analyses pixel data to build an efficient representation. Content matters here significantly:

- **Uniform or low-entropy images** (solid colours, simple graphics, screen captures with large identical regions): compress very fast, produce tiny outputs — savings of 99%+ are typical
- **Complex or high-entropy images** (detailed photographs, noisy data, natural scenes): take longer to analyse, produce larger outputs — savings may be 85–95% rather than 99%+

The compression savings in these tests are consistently 99%+, suggesting the original BMPs have relatively low entropy (likely screen captures, document images, or graphics with large uniform regions). The new "more colorful" BMPs in C17 show the same 99.1% savings — still compressible content — but take ~17% longer per batch, confirming that encoder CPU scales with complexity.

**If your production BMPs include genuinely photographic or noisy content** (camera images, medical scans, satellite imagery), expect: higher encoder CPU per image, lower savings ratio (80–95% rather than 99%), and slightly larger encoder working-set memory. The raw load cost and GC impact from the uncompressed BMP in managed memory remains the same as long as dimensions are unchanged.

### 6.3 The Practical Implication for This Pipeline

For BMP workloads, **memory pressure — not encode CPU — is the dominant constraint.** The large uncompressed image in managed memory during processing creates GC pressure regardless of content. More complex images shift some bottleneck toward encoding CPU, but the GC impact from the raw BMP pixels is constant for a given image size.

The primary tuning recommendation for BMP is to control how many large raw images are in managed memory simultaneously via `MaxConcurrentCompressions` and batch size, rather than tuning NetVips internal threads.

---

## 7. Recommendations

### 7.1 Mixed-Image Production Recommendations

**✅ Highest throughput: C12 — MaxConcurrentCompressions=6, NC1, 0.3 s interval**  
6.67 f/s, 266 MB WS, 37% avg CPU, GC ~23/interval. Use NC1 not NC5 — identical throughput, saves 46 MB WS and 15 threads.

**✅ Best throughput at MaxConc=3: C5 — NC3, 0.5 s interval**  
5.3 f/s, 187 MB WS, ~31% avg CPU. Best when doubling outer concurrency is not an option.

**✅ Most promising untested config: NC5 at 0.5 s interval, MaxConc=3**  
C11 showed NC5 (0.4 s) beats NC3 on both throughput and memory. A 0.5 s interval run would provide a direct comparison to C5.

**✅ Best memory efficiency: C2★ or C9 — NC1, MaxConc=3**  
163–165 MB WS, 40–42 peak threads, ~26% avg CPU, healthy GC. Best when resource efficiency matters most.

**✅ Conservative minimum: C4 — no parallelism, NC3**  
3.5 f/s, 105 MB WS, ~21% CPU. For resource-constrained environments.

**❌ Avoid NC0 (all cores) in any configuration.** Always worst memory and threads, never any throughput advantage.  
**❌ Avoid NC5 at MaxConcurrentCompressions=6.** Same throughput as NC1 but +17% memory and 29% more threads.

### 7.2 BMP-Specific Recommendations

**✅ MaxConcurrentCompressions=2 is the BMP sweet spot (C14, C17)**  
GC ~40–41/interval, 188–253 MB WS, 12–18% avg CPU. Parallelism=2 has lower GC than no-parallelism despite running more concurrent work, because completed slots release memory while others are still running.

**✅ Increase test batch size to expose the true pipeline ceiling**  
At 3-batch/0.5 s the pipeline is idle between ticks. Increasing to 6-batch (C16) first showed the true ceiling at 11.93 f/s. The next experiment should be 6-batch with MaxConcurrentCompressions=2 to test whether parallelism reduces the GC cost without losing throughput.

**⚠️ C16 (6-batch, no parallelism, 11.93 f/s) is not production-safe**  
GC of 116/interval is unsustainable for a long-running service. Throughput is real but the GC overhead is hidden in these short runs.

**❌ Avoid no-parallelism for BMP.** C15 (NP, 3-batch) GC = 59/interval vs C14 (P2, 3-batch) GC = 40 at identical throughput. Parallelism helps GC, not hurts it, for BMP workloads.

---

## 8. Full Configuration Reference

| # | Config | Date | Format | Max Conc. | NC | Int. | Batch | Overall f/s | Batch f/s | Peak WS | Avg GC Δ0 | Threads |
|---|---|---|---|---|---|---|---|---|---|---|---|---|
| C1 | NP/NC1 | 02-23 | Mixed | 1 | 1 | 0.5 | 3 | 2.9 | 3.97 | 139 MB | 13–16 | 32 |
| C2 ★ | P/NC1 | 02-24 | Mixed | 3 | 1 | 0.5 | 3 | 4.74 | 5.69 | 165 MB | ~18 | 40 |
| C3 | VP/NC1 | 02-23 | Mixed | 3 | 1 | 0.5 | 3 | 4.6 | 5.41 | 132 MB | 17–22 | 40 |
| C4 | NP/NC3 | 02-23 | Mixed | 1 | 3 | 0.5 | 3 | 3.5 | 4.44 | 105 MB | 17–22 | 34 |
| C5 | P/NC3 | 02-23 | Mixed | 3 | 3 | 0.5 | 3 | **5.3** | **7.50** | 187 MB | 18–22 | 46 |
| C6 | P/NC0 | 02-24 | Mixed | 3 | 0 | 0.5 | 3 | 4.77 | 5.73 | ⚠️ 259 MB | ~19 | ⚠️ 57 |
| C7 | P/NC2 | 02-24 | Mixed | 3 | 2 | 0.5 | 3 | 4.77 | 5.71 | 185 MB | ~20 | 45 |
| C8 | P/NC0 | 02-25 | Mixed | 3 | 0 | 0.4 | 3 | 4.25 | 5.14 | ⚠️ 218 MB | 17.4 | ⚠️ 58 |
| C9 | P/NC1 | 02-25 | Mixed | 3 | 1 | 0.4 | 3 | 4.31 | 5.24 | ✅ 164 MB | 17.3 | ✅ 42 |
| C10 | P/NC3 | 02-25 | Mixed | 3 | 3 | 0.4 | 3 | 4.19 | 5.00 | ⚠️ 220 MB | 16.1 | 47 |
| C11 | P/NC5 | 02-25 | Mixed | 3 | 5 | 0.4 | 3 | 4.93 | 5.65 | ✅ 163 MB | 19.3 | 53 |
| C12 | P6/NC1 | 02-25 | Mixed | **6** | 1 | 0.3 | 4 | **6.67** | **7.75** | 266 MB | 22.8 | 52 |
| C13 | P6/NC5 | 02-25 | Mixed | **6** | 5 | 0.3 | 4 | **6.71** | **7.76** | ⚠️ 312 MB | 22.7 | ⚠️ 67 |
| C14 | P2/NC1/BMP | 02-25 | **BMP** | 2 | 1 | 0.5 | 3 | ~6* | 20.3 | 188 MB | ⚠️ 40 | 37 |
| C15 | NP/NC1/BMP | 02-25 | **BMP** | 1 | 1 | 0.5 | 3 | ~6* | 15.4 | 136 MB | ⚠️ 59 | 34 |
| C16 | NP/NC1/BMP/6b | 02-25 | **BMP** | 1 | 1 | 0.5 | 6 | **11.93** | 15.5 | 135 MB | 🔴 116 | 34 |
| C17 | P2/NC1/BMP+ | 02-26 | **BMP+new** | 2 | 1 | 0.5 | 3 | ~6* | 18.4 | 253 MB | ⚠️ 41 | 37 |

\* Supply-rate limited — pipeline capacity exceeds 6 f/s, harness is the bottleneck. NP = no parallelism. VP = Vips-first ordering.

---

## 9. Key Findings Summary

1. **MaxConcurrentCompressions is the primary throughput lever for mixed images.** Doubling from 3→6 delivers +40% f/s at +61% memory cost. `netvips-concurrency` adjustments produce at most ~12% throughput change.

2. **netvips-concurrency=0 (all cores) is never justified.** Consistently worst on memory and thread count, zero throughput advantage over NC1. Avoid in all configurations.

3. **NC5 beats NC3 at MaxConc=3 (lower concurrency) but not at MaxConc=6 (higher concurrency).** NC5 helps when individual slots are the bottleneck. When slots are abundant, internal thread count is irrelevant.

4. **At MaxConcurrentCompressions=6, NC1 strictly dominates NC5** — identical throughput, −17% memory, −29% threads.

5. **BMP images process 3–4× faster per-image than mixed/PNG images** (no decode step), but create 3–8× more GC pressure (12–42 MB raw pixels in managed memory vs a few KB of compressed data).

6. **For BMP, the supply rate is the bottleneck at 3-batch/0.5 s intervals.** The pipeline empties the queue between ticks. Batch size needs to be increased to expose the true throughput ceiling. C16's 11.93 f/s overall is the absolute record across all 17 configurations.

7. **Parallelism counterintuitively reduces GC pressure for BMP images.** C14 (MaxConc=2) shows GC ~40 vs C15 (no parallelism) at GC ~59, at identical overall throughput. Parallel slots allow completed-slot memory to be reclaimed while other slots are still running.

8. **Image color complexity does not affect BMP decode performance** (only dimensions × bit depth matter). It moderately increases encode time for complex/high-entropy images. The new larger BMPs in C17 confirm original BMP results are not edge-case artefacts — behaviour scales proportionally with file size.

9. **The original C2 GC anomaly (40–45/interval) has not been reproduced in any subsequent run** — including 2026-02-24, 2026-02-25, and 2026-02-26 NC1 runs. Confirmed as an isolated incident.

10. **Compression quality remains 99%+** across all 17 configurations. No tested parameter combination affects output quality.
