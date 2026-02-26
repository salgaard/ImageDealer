# Compression Pipeline Performance Analysis — Comprehensive Report

**Test Dates:** 2026-02-23 through 2026-02-26 · **Configurations:** 18  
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
| C17–C18 | 2026-02-26 | **BMP + new BMPs** | 0.5 s | 3 | 6.0 f/s | 2–3 | 3 |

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
| C18 | parallelism_3_NC3_BMP+new | 02-26 | **BMP+new** | Drawing First | 3 | 3 | 0.5 s | 3 |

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
| Avg sys CPU | ✅ 26.4% | ~31%† | 26.8% | 37.2% | 38.1% |
| **Avg proc CPU** | ✅ **20.3%** | **—**† | **21.1%** | **30.2%** | **30.7%** |
| Peak sys CPU | 31.4% | 33.3% | 39.3% | 42.8% | ⚠️ 46.7% |
| Peak WS | ✅ 165 MB | 187 MB | ✅ 163 MB | 266 MB | ⚠️ 312 MB |
| Peak private | ✅ 91 MB | 115 MB | 127 MB | 169 MB | ⚠️ 198 MB |
| Avg GC Δ0 | ~18 | ~20 | 19.3 | 22.8 | 22.7 |
| Peak threads | ✅ 40 | 46 | 53 | 52 | ⚠️ 67 |
| **Overall f/s** | 4.74 | **5.3** | 4.93 | **6.67** | **6.71** |

† *C5 (2026-02-23) system metrics were not uploaded — sys CPU estimated from run characteristics; proc CPU unavailable.*

### 4.2 Speed vs Resource Trade-off Summary

| Config | f/s | Peak WS | Avg sys CPU | Avg proc CPU | Best for |
|---|---|---|---|---|---|
| C4 (NP/NC3) | 3.5 | 105 MB | 21% | — | Minimum footprint |
| C2★ (MC3/NC1) | 4.74 | 165 MB | 26.4% | **20.3%** | Memory-efficient parallel |
| C11 (MC3/NC5) | 4.93 | 163 MB | 26.8% | **21.1%** | NC5 sweet spot (0.4s) |
| C5 (MC3/NC3) | 5.3 | 187 MB | ~31% | — | Best throughput at MaxConc=3 |
| C12 (MC6/NC1) | 6.67 | 266 MB | 37.2% | **30.2%** | **Maximum throughput** |
| C13 (MC6/NC5) | 6.71 | 312 MB | 38.1% | **30.7%** | ❌ Same as C12, worse on all else |
| Any NC0 config | ≈C2★ f/s | ⚠️ 218–259 MB | higher | higher | ❌ Never justified |

`—` = 2026-02-23 system metrics not uploaded.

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
| C16 NP/NC1/6b | 1 (none) | 6 | 1,968 | 210 ms | 15.5 f/s | ~11.93* |
| C17 P2/NC1/3b+new | 2 | 3 | 3,757 | 88 ms | 18.4 f/s | ~5.98* |
| C18 P3/NC3/3b+new | 3 | 3 | 2,934 | 90 ms | 17.9 f/s | ~5.93* |

\* *All BMP runs are supply-rate limited. The pipeline processes batches faster than the harness supplies them — actual batches are 1–2 images rather than the configured max of 3 (or the pipeline capacity ceiling for C16). Overall f/s reflects the input rate ceiling, not the pipeline's capacity.*

**Batch-level throughput is 3–4× faster than mixed images** (15–20 f/s vs 5–7 f/s) due to the absence of a decode step. Per-image processing averages 68–90 ms including both the BMP memory load and the encode to compressed output.

**All BMP runs are supply-rate limited.** The pipeline's batch-level capacity exceeds the input rate in every case:

| Config | Input rate | Batch f/s (pipeline capacity) | Overall f/s (ceiling hit) |
|---|---|---|---|
| C14, C15, C17, C18 (3-batch/0.5s) | 6.0 f/s | 15–20 f/s | ~6 f/s — supply ceiling |
| C16 (6-batch/0.5s) | **12.0 f/s** | 15.5 f/s | **~12 f/s — supply ceiling** |

C16 is not a case where the pipeline becomes the bottleneck — it is a case where the supply ceiling has been raised by 2× (via batch=6), and the pipeline still sits comfortably above it at 15.5 f/s. The 11.93 f/s overall figure matches the 12 f/s input rate, not the pipeline's capacity. **To find the true BMP throughput ceiling, a further increase in batch size or a reduction in test interval is needed.**

This also means the absolute record claim for C16 is misleading — it reflects a higher supply ceiling, not a higher pipeline throughput. The pipeline's demonstrated batch capacity of **20.3 f/s (C14)** is currently the best evidence of what the pipeline can actually sustain for BMP images, though even that is a lower bound.

### 5.3 BMP System Performance

| Metric | C14 P2/3b | C15 NP/3b | C16 NP/6b | C17 P2/3b+new | C18 P3/NC3/3b+new |
|---|---|---|---|---|---|
| Avg sys CPU | ✅ 12.5% | ✅ 12.7% | 23.1% | ⚠️ 17.7%† | 13.8% |
| Avg proc CPU | ✅ 7.0% | ✅ 6.8% | 13.1% | ✅ 7.7% | 8.4% |
| Peak sys CPU | 18.2% | 20.4% | 33.9% | ~~100%~~ (external)† | 31.3% |
| Peak WS | 188 MB | 136 MB | 135 MB | 253 MB‡ | 253 MB |
| Peak private bytes | 91 MB | 63 MB | 61 MB | 123 MB‡ | 125 MB |
| **Avg GC Δ0/interval** | ⚠️ 40 | ⚠️ 59 | 🔴 **116** | ⚠️ 41 | ⚠️ 41 |
| Peak GC Δ0 | 42 | 60 | **121** | 47 | 44 |
| Peak threads | 37 | 34 | 34 | 37 | **42** |

† *C17's avg and peak sys CPU are polluted by an external process spike. For approximately 30 seconds around 07:33, sys CPU spiked to 75.9% / 100.0% / 54.4% while proc CPU remained at 7.7–8.1% — the pipeline was not responsible. Ignoring those three readings, C17's avg sys CPU would be approximately **12–13%**, consistent with C14. The proc CPU column is unaffected and gives a reliable signal.*

‡ *C17's peak WS readings of 249–253 MB occur at multiple timestamps spread across the run (07:30, 07:36, 07:38, 07:39) and are not co-located with the CPU spike, so they are likely genuine pipeline peaks driven by the larger BMP files (41–42 MB) rather than an artefact of the external process.*

**Proc CPU is the more reliable metric** for comparing these runs, particularly for C17. The pipeline consistently uses 7–13% of process CPU across all BMP configurations, rising only for C16 where the 6-batch supply rate keeps the pipeline busier continuously.

**Overall CPU usage is dramatically lower than mixed-image groups** (~7–13% proc CPU vs 20–31% for mixed images). With no decode step and very fast per-batch times, the pipeline spends far less time active per second relative to wall clock.

### 5.4 BMP GC Pressure: Context, Optimisation, and Is It Still the Winner?

**The C16 GC peak in context**

C16 (no parallelism, batch=6) produces **Avg GC Δ0 = 116/interval, peak 121** — the highest in the entire test series. The mechanism: a full 6-image batch pulls up to 112 MB of raw BMP pixel data into managed memory simultaneously (e.g. five 22–24 MB files), and the GC runs approximately once every 83 ms to reclaim it. At C14 settings (MaxConc=2), GC runs once every ~250 ms, which is much more manageable.

**Note the counter-intuitive result:** C15 (no parallelism) has higher GC (59) than C14 (parallelism=2, GC=40), despite C14 running more work concurrently. The reason is that parallelism allows completed slots to release their large buffers sooner — the GC can reclaim memory from slot A while slot B is still processing, smoothing the allocation pattern. Sequential processing creates a sawtooth: allocate everything, process, free everything, repeat.

**Is the GC pressure actually a problem?**

There are two important mitigating factors that put these numbers in context. First, the BMP pipeline is idle for a much larger fraction of each monitoring interval — processing happens in fast bursts, so the GC is working on a process that is active for perhaps 15–20% of the time rather than the 60–80% of a saturated mixed-image run. Second, the GC heap stays at 2–4 MB throughout all BMP runs — collections are succeeding and not accumulating. This is a high-frequency, low-cost pattern, not a pathological leak or long-pause situation.

The realistic concern is GC pause frequency rather than GC failure. At ~40/interval (C14) that is one Gen0/1/2 collection every ~250 ms. These pauses are typically 1–5 ms at this heap size but are unpredictable, which could affect latency for other requests sharing the process. At 116/interval (C16) this is one pause every ~86 ms.

**Can we reduce BMP GC pressure with the current architecture?**

The drawing-first pipeline (System.Drawing decode → NetVips encode) is already reasonable for BMP. The raw pixel data lives in managed memory between these two steps, and that window is the source of GC pressure. Several approaches could help without a full architectural change:

- **Dispose early:** If System.Drawing objects are disposed immediately after NetVips has taken ownership of the pixel data, the managed buffer becomes eligible for collection sooner, reducing peak live set per slot.
- **MaxConcurrentCompressions tuning:** MaxConc=2 (C14, GC~40) is the current sweet spot. Going higher would stack more large buffers simultaneously and likely push GC further without the corresponding throughput benefit seen in mixed images (since the pipeline is already well ahead of the supply rate).
- **Server GC mode:** If the service runs in .NET's Workstation GC mode, switching to Server GC would run collectors on dedicated background threads, significantly reducing pause impact on application threads. This is a one-line configuration change and is worth testing.
- **Large Object Heap awareness:** The raw BMP arrays (12–42 MB) are allocated on the LOH, which is compacted less aggressively. Investigating `GCSettings.LohCompactionMode` or whether the pipeline can break large buffers into smaller managed chunks could help.

**Is BMP the overall performance winner?**

Yes, clearly. The comparison is stark:

| Metric | Best mixed (C12) | BMP C14 (P2/NC1) | BMP C18 (P3/NC3) | BMP C16 (6-batch) |
|---|---|---|---|---|
| Overall f/s | 6.67 | ~6 (supply ceiling) | ~6 (supply ceiling) | ~12 (supply ceiling) |
| Avg proc CPU | 30.2% | ✅ **7.0%** | 8.4% | 13.1% |
| Batch f/s (pipeline capacity) | 7.75 | ✅ **20.3** | 17.9 | 15.5 |
| Peak WS | 266 MB | ✅ 188 MB | 253 MB | 135 MB |

The BMP pipeline achieves batch throughput of **20 f/s at 7% proc CPU** — roughly 2.5× the batch throughput of the best mixed-image configuration at less than one-quarter the CPU cost. Even adding a generous allowance for GC overhead not captured in proc CPU, the system is doing dramatically more work per CPU-second on BMP input.

The GC argument does not disqualify BMP. At C14 settings (MaxConc=2, GC~40), collections are elevated but stable, and the process is otherwise nearly idle. The correct framing is: BMP gives **3–4× batch throughput at ~25% of the CPU cost**, in exchange for higher GC collection frequency. That is a strongly favourable trade for an image compression service. The remaining work is to find the true BMP pipeline ceiling by increasing the supply rate further.

### 5.5 C18: Higher Parallelism and NC on BMP+new (P3/NC3)

C18 tests whether raising MaxConcurrentCompressions from 2 to 3 and netvips-concurrency from 1 to 3 improves BMP throughput, using the same BMP+new pool and supply rate as C17.

| Metric | C17 P2/NC1 | C18 P3/NC3 | Δ |
|---|---|---|---|
| Avg batch ms | 88 ms | 90 ms | +2 ms (noise) |
| Avg batch f/s | 18.4 | 17.9 | −0.5 (noise) |
| Overall f/s | ~5.98 | ~5.93 | Equal |
| Avg proc CPU | 7.7% | 8.4% | +0.7pp |
| Avg GC Δ0 | 41 | 41 | Equal |
| Peak WS | 253 MB | 253 MB | Equal |
| Peak threads | 37 | **42** | +5 |

The result is conclusive: **higher parallelism and NC produce no benefit for BMP at this supply rate.** With the queue regularly empty between harness ticks, there is nothing to parallelise harder against — the pipeline is waiting on the supply rate, not on its own capacity. C18 adds 5 peak threads for no measurable gain on any metric. The supply-rate ceiling completely masks any parameter differences for BMP at 3-batch/0.5s. MaxConcurrentCompressions=2, NC1 (C17) remains the preferred setting.

### 5.6 C17: Larger, More Colorful BMPs (reference)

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
GC ~40–41/interval, 188–253 MB WS, ~7% avg proc CPU. Parallelism=2 produces lower GC than no-parallelism at identical overall throughput, because completed slots release large BMP buffers while other slots are still running.

**✅ Increase supply rate to find the true pipeline ceiling**  
All BMP runs are supply-limited — the pipeline's batch capacity (15–20 f/s) is consistently above the input rate. Raising batch size or reducing interval at MaxConc=2 will expose the real ceiling, which is currently unknown and likely considerably above 20 f/s.

**⚠️ C16 (6-batch, no parallelism): high throughput but unsustainable GC for production**  
11.93 f/s overall matches the 12 f/s supply ceiling — the pipeline isn't the bottleneck. GC at 116/interval means one collection pause every ~86 ms. For a long-running service this is risky. The next experiment should be 6-batch with MaxConcurrentCompressions=2 to test whether parallelism brings GC back to ~40 while maintaining the higher throughput.

**❌ Avoid no-parallelism for BMP.** C15 (NP, 3-batch) GC = 59/interval vs C14 (P2, 3-batch) GC = 40 at identical overall throughput. Parallelism reduces GC pressure for BMP by releasing large buffers sooner.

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
| C18 | P3/NC3/BMP+ | 02-26 | **BMP+new** | 3 | 3 | 0.5 | 3 | ~6* | 17.9 | 253 MB | ⚠️ 41 | 42 |

\* Supply-rate limited — pipeline capacity exceeds 6 f/s, harness is the bottleneck. NP = no parallelism. VP = Vips-first ordering.

---

## 9. Key Findings Summary

1. **MaxConcurrentCompressions is the primary throughput lever for mixed images.** Doubling from 3→6 delivers +40% f/s at +61% memory cost. `netvips-concurrency` adjustments produce at most ~12% throughput change.

2. **netvips-concurrency=0 (all cores) is never justified.** Consistently worst on memory and thread count, zero throughput advantage over NC1. Avoid in all configurations.

3. **NC5 beats NC3 at MaxConc=3 (lower concurrency) but not at MaxConc=6 (higher concurrency).** NC5 helps when individual slots are the bottleneck. When slots are abundant, internal thread count is irrelevant.

4. **At MaxConcurrentCompressions=6, NC1 strictly dominates NC5** — identical throughput, −17% memory, −29% threads.

5. **BMP images process 3–4× faster per-image than mixed/PNG images** (no decode step), but create 3–8× more GC pressure (12–42 MB raw pixels in managed memory vs a few KB of compressed data).

6. **All BMP runs are supply-rate limited** — the pipeline's batch capacity (15–20 f/s) exceeds the harness input rate in every case, including C16. The 11.93 f/s overall figure for C16 reflects a higher supply ceiling (12 f/s from 6-batch/0.5s), not the pipeline's own limit. The true BMP pipeline ceiling has not yet been found and requires a further increase in batch size or a shorter test interval.

7. **Parallelism counterintuitively reduces GC pressure for BMP images.** C14 (MaxConc=2) shows GC ~40 vs C15 (no parallelism) at GC ~59, at identical overall throughput. Parallel slots allow completed-slot memory to be reclaimed while other slots are still running.

8. **Image color complexity does not affect BMP decode performance** (only dimensions × bit depth matter). It moderately increases encode time for complex/high-entropy images. The new larger BMPs in C17 confirm original BMP results are not edge-case artefacts — behaviour scales proportionally with file size.

9. **The original C2 GC anomaly (40–45/interval) has not been reproduced in any subsequent run** — including 2026-02-24, 2026-02-25, and 2026-02-26 NC1 runs. Confirmed as an isolated incident.

10. **Compression quality remains 99%+** across all 17 configurations. No tested parameter combination affects output quality.
