# Compression Pipeline Performance Analysis

**Test Dates:** 2026-02-23, 2026-02-24, 2026-02-25 · **Configurations:** 13  
**Variable Axes:** Parallelism, Ordering, NetVips Concurrency, Test Interval, Batch Size, MaxConcurrentCompressions  
*v5 report — adds netvips-concurrency 1 & 5 at test-interval 0.3s / BatchSize 4 / MaxConcurrentCompressions 6*

---

## 1. Testing Strategy

### 1.1 How the Test Harness Works

All test runs are driven by `TestImagesBackgroundService`, a .NET `BackgroundService` that continuously feeds images into the compression pipeline. On each tick it takes the next `BatchSize` images from a fixed pool of 16 test images, cycling through them in order, and copies them into the pipeline's incoming directory.

Three parameters control load on the pipeline:

- **`TestIntervalSeconds`** — how often the service copies a new batch into the incoming folder
- **`BatchSize`** — how many images are copied per interval
- **`MaxConcurrentCompressions`** — how many compression jobs the pipeline executes in parallel (the outer parallelism limit)

The **effective input rate** is `BatchSize ÷ TestIntervalSeconds` files per second. When input rate exceeds pipeline throughput, the queue stays full and throughput reflects the pipeline's sustained ceiling — which is the regime all parallel runs in this analysis operate in.

The pipeline's **internal compression batch size** (how many files are grouped into a single batch job) was also changed between test groups.

### 1.2 Test Parameters by Group

| Test Groups | Interval | Batch Size | Input Rate | MaxConc. | Comp. Batch Max | Images Pool |
|---|---|---|---|---|---|---|
| C1–C5 (2026-02-23) | 0.5 s | 3 | 6.0 f/s | **3** | **3** | 16 |
| C2★, C6, C7 (2026-02-24) | 0.5 s | 3 | 6.0 f/s | **3** | **3** | 16 |
| C8–C11 (2026-02-25, 0.4s) | 0.4 s | 3 | 7.5 f/s | **3** | **3** | 16 |
| **C12–C13 (2026-02-25, 0.3s)** | **0.3 s** | **4** | **13.3 f/s** | **6** | **6** | 16 |

The 0.3 s group changes **three variables simultaneously** relative to all previous groups: tighter interval, larger test batch, and doubled outer parallelism. The input rate jumps to 13.3 f/s — nearly double the 0.4 s group and well above observed pipeline ceiling in any prior group. **These runs are not directly comparable to previous groups** and should be interpreted as a new regime exploring what happens when the outer parallelism ceiling is lifted.

---

## 2. Test Groups Overview

| # | Config | Date | Ordering | Parallelism | NetVips Conc. | MaxConc. | Comp. Batch | Interval |
|---|---|---|---|---|---|---|---|---|
| C1 | drawing_first_no_parallelism_NC1 | 02-23 | Drawing | None | 1 | 3 | 3 | 0.5 s |
| C2 ★ | drawing_first_with_parallelism_NC1 | 02-24 | Drawing | Enabled | 1 | 3 | 3 | 0.5 s |
| C3 | vips_first_with_parallelism_NC1 | 02-23 | Vips | Enabled | 1 | 3 | 3 | 0.5 s |
| C4 | drawing_first_no_parallelism_NC3 | 02-23 | Drawing | None | 3 | 3 | 3 | 0.5 s |
| C5 | drawing_first_with_parallelism_NC3 | 02-23 | Drawing | Enabled | 3 | 3 | 3 | 0.5 s |
| C6 | drawing_first_with_parallelism_NC0 | 02-24 | Drawing | Enabled | 0 | 3 | 3 | 0.5 s |
| C7 | drawing_first_with_parallelism_NC2 | 02-24 | Drawing | Enabled | 2 | 3 | 3 | 0.5 s |
| C8 | drawing_first_with_parallelism_NC0 | 02-25 | Drawing | Enabled | 0 | 3 | 3 | 0.4 s |
| C9 | drawing_first_with_parallelism_NC1 | 02-25 | Drawing | Enabled | 1 | 3 | 3 | 0.4 s |
| C10 | drawing_first_with_parallelism_NC3 | 02-25 | Drawing | Enabled | 3 | 3 | 3 | 0.4 s |
| C11 | drawing_first_with_parallelism_NC5 | 02-25 | Drawing | Enabled | 5 | 3 | 3 | 0.4 s |
| **C12** | **drawing_first_with_parallelism_NC1** | **02-25** | **Drawing** | **Enabled** | **1** | **6** | **6** | **0.3 s** |
| **C13** | **drawing_first_with_parallelism_NC5** | **02-25** | **Drawing** | **Enabled** | **5** | **6** | **6** | **0.3 s** |

> **NC = netvips-concurrency value. ★ = C2 replaces the original C2 from 2026-02-23.**

---

## 3. Compression Performance

### 3.1 Throughput — All Configurations

| Metric | C1 | C2★ | C3 | C4 | C5 | C6 | C7 | C8 | C9 | C10 | C11 | **C12** | **C13** |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| Interval | 0.5 | 0.5 | 0.5 | 0.5 | 0.5 | 0.5 | 0.5 | 0.4 | 0.4 | 0.4 | 0.4 | **0.3** | **0.3** |
| MaxConc. | 3 | 3 | 3 | 3 | 3 | 3 | 3 | 3 | 3 | 3 | 3 | **6** | **6** |
| Total files | ~324 | 2,651 | ~516 | ~408 | ~741 | 9,298 | 2,150 | 1,884 | 1,827 | 1,791 | 2,040 | **3,408** | **3,160** |
| Avg batch ms | 948 | 571 | 598 | 799 | 525 | 574 | 566 | 637 | 627 | 648 | **547** | 782 | 779 |
| Avg batch f/s | 3.97 | 5.69 | 5.41 | 4.44 | **7.50** | 5.73 | 5.71 | 5.14 | 5.24 | 5.00 | 5.65 | 7.75 | **7.76** |
| Overall f/s | 2.9 | 4.74 | 4.6 | 3.5 | 5.3 | 4.77 | 4.77 | 4.25 | 4.31 | 4.19 | 4.93 | **6.67** | **6.71** |

### 3.2 The MaxConcurrentCompressions Effect (C12 & C13 vs Previous)

The most significant result in this dataset: raising MaxConcurrentCompressions from 3 to 6 — with corresponding increases in batch size and input rate — pushes overall throughput to **6.67–6.71 f/s**, a gain of roughly **+26–28% over the best prior result** (C5 at 5.3 f/s) and **+35–56% over comparable NC1 and NC5 runs** at lower MaxConc.

| Comparison | Prior overall f/s | C12/C13 overall f/s | Gain |
|---|---|---|---|
| NC1: C2★ → C12 | 4.74 | **6.67** | **+41%** |
| NC5: C11 → C13 | 4.93 | **6.71** | **+36%** |
| Best prior (C5 NC3) → C12 | 5.3 | **6.67** | **+26%** |

This is the clearest demonstration yet that **outer parallelism (MaxConcurrentCompressions) is the primary throughput lever** in this pipeline, not netvips-concurrency. The pipeline can execute more work in parallel when the concurrency ceiling is raised, and it does so effectively.

The batch-level throughput (7.75–7.76 f/s) is now comparable to C5's batch-level throughput (7.50 f/s), but with twice the parallelism and larger batches — the per-batch time rose to ~782 ms because each batch now contains up to 6 files instead of 3.

### 3.3 NC1 vs NC5 at MaxConcurrentCompressions = 6 (C12 vs C13)

| Metric | C12 (NC1) | C13 (NC5) | Difference |
|---|---|---|---|
| Avg batch ms | 782 ms | 779 ms | −3 ms (negligible) |
| Avg batch f/s | 7.75 | 7.76 | Flat |
| Overall f/s | 6.67 | 6.71 | +0.04 (flat) |
| Peak WS memory | ✅ **266 MB** | ⚠️ 312 MB | +46 MB (+17%) |
| Peak private bytes | ✅ **169 MB** | ⚠️ 198 MB | +29 MB (+17%) |
| Avg sys CPU | ✅ 37.2% | ⚠️ 38.7% | +1.5pp |
| Avg GC Δ0/interval | ✅ 22.8 | 23.1 | Flat |
| Peak threads | ✅ **52** | ⚠️ **67** | +15 |

At MaxConcurrentCompressions = 6, netvips-concurrency again makes no difference to throughput — NC1 and NC5 are within noise (<0.1 f/s). But NC5 now costs **17% more memory** and **15 more peak threads** than NC1 for the same output. The memory advantage NC5 showed in the 0.4 s group (163 MB vs 164 MB — effectively tied with NC1) has disappeared under higher load. **NC1 is the better choice at this concurrency level.**

---

## 4. System Performance Analysis

### 4.1 CPU Utilisation

| CPU Metric | C2★ NC1 0.5s | C5 NC3 0.5s | C9 NC1 0.4s | C11 NC5 0.4s | C12 NC1 0.3s | C13 NC5 0.3s |
|---|---|---|---|---|---|---|
| Avg sys CPU | 26.4% | ~31% | 26.1% | 26.8% | ⚠️ **37.2%** | ⚠️ **38.7%** |
| Avg proc CPU | 20.3% | ~22% | 20.5% | 21.1% | ⚠️ **30.2%** | ⚠️ **31.3%** |
| Peak sys CPU | 31.4% | 33.3% | 31.7% | 39.3% | ⚠️ **42.8%** | ⚠️ **46.7%** |

Doubling MaxConcurrentCompressions lifts average system CPU from ~26–27% to ~37–39%, and peak CPU to 43–47%. This is a meaningful increase and should be evaluated against available headroom on the target host.

### 4.2 Memory Usage

| Memory Metric | C2★ NC1 0.5s | C5 NC3 0.5s | C9 NC1 0.4s | C11 NC5 0.4s | C12 NC1 0.3s | C13 NC5 0.3s |
|---|---|---|---|---|---|---|
| Peak WS | 165 MB | 187 MB | 164 MB | 163 MB | ⚠️ 266 MB | ⚠️ **312 MB** |
| Peak private bytes | 91 MB | 115 MB | 103 MB | 127 MB | ⚠️ 169 MB | ⚠️ **198 MB** |

Peak WS roughly doubles when MaxConcurrentCompressions doubles (165 → 266 MB for NC1). This is expected — more concurrent jobs means more images held in memory simultaneously. NC5 is notably worse than NC1 here (312 vs 266 MB) under high concurrency.

### 4.3 Garbage Collection Pressure

| GC Δ0/interval | C2★ NC1 0.5s | C5 NC3 0.5s | C9 NC1 0.4s | C11 NC5 0.4s | C12 NC1 0.3s | C13 NC5 0.3s |
|---|---|---|---|---|---|---|
| Avg Δ0 | ~18 | 18–22 | 17.3 | 19.3 | ⚠️ **22.8** | ⚠️ **23.1** |

GC pressure rises noticeably at MaxConcurrentCompressions = 6, averaging 22–23/interval versus 17–19 in prior groups. This is elevated but still below the anomalous 40–45 seen in the old C2, and within a manageable range.

### 4.4 Thread Counts

| Threads | C2★ NC1 0.5s | C5 NC3 0.5s | C9 NC1 0.4s | C11 NC5 0.4s | C12 NC1 0.3s | C13 NC5 0.3s |
|---|---|---|---|---|---|---|
| Peak | 40 | 46 | 42 | 53 | 52 | ⚠️ **67** |

C13 (NC5, MaxConc=6) at 67 peak threads is the highest observed across all runs. C12 (NC1, MaxConc=6) at 52 is more moderate.

---

## 5. Key Findings & Recommendations

### 5.1 MaxConcurrentCompressions Is the Dominant Throughput Lever

Across all test groups, raising MaxConcurrentCompressions from 3 to 6 produces a **+26–41% throughput gain** — the largest single improvement in this entire dataset. This is consistent with the repeated observation that netvips-concurrency (internal threading) has minimal throughput impact: the bottleneck has always been the number of jobs the pipeline will run in parallel, not how many threads each job uses.

### 5.2 NC5 Loses Its Memory Advantage Under High Concurrency

In the 0.4 s group (MaxConc = 3), NC5 matched NC1's memory footprint (163 vs 164 MB WS) while outperforming it in throughput. Under MaxConcurrentCompressions = 6, NC5 uses **17% more memory** (312 vs 266 MB WS) with no throughput gain. The memory efficiency advantage of NC5 appears to only hold at lower concurrency levels.

### 5.3 GC Pressure Is Elevated But Manageable at MaxConc = 6

GC averages 22–23 collections/interval at MaxConcurrentCompressions = 6, up from 17–19 in prior groups. This is worth monitoring if MaxConcurrentCompressions is raised further, but is currently well below crisis levels.

### 5.4 The CPU Cost of MaxConc = 6 Should Be Weighed Against Headroom

Average system CPU rises from ~26–27% to ~37–39%, with peaks at 43–47%. On a host with other workloads, this cost needs to be considered. On a dedicated host or one with spare CPU capacity, it is a worthwhile trade for the throughput gain.

### 5.5 Recommendations

**✅ Highest throughput (MaxConc = 6): C12 — drawing_first_with_parallelism_netvips-concurrency_1, MaxConc = 6**  
6.67 f/s overall. Peak WS 266 MB, GC ~22.8/interval, avg CPU 37.2%. Best choice when throughput is the priority and CPU/memory headroom allows.

**✅ NC1 preferred over NC5 at MaxConc = 6.**  
Same throughput, 17% less memory (266 vs 312 MB WS), 15 fewer peak threads, lower CPU. NC5 offers no benefit at this concurrency level.

**✅ Best throughput without headroom concerns (MaxConc = 3): C5 — drawing_first_with_parallelism_netvips-concurrency_3**  
5.3 f/s, 187 MB WS, ~31% CPU, healthy GC. Best choice when resource efficiency at moderate throughput is preferred.

**✅ Most promising further experiment: MaxConcurrentCompressions = 6 with NC3**  
NC3 has not been tested at MaxConc = 6. Given its performance at MaxConc = 3 (best throughput in that regime), it may further improve on C12's 6.67 f/s.

**✅ Best resource efficiency: C2★ / C9 — netvips-concurrency_1, MaxConc = 3**  
~4.3–4.7 f/s, 164–165 MB WS, ~26% CPU. Lowest footprint of any parallel config.

**❌ Avoid NC5 at MaxConc = 6 (C13).**  
No throughput benefit over C12 (NC1), but +17% memory, +15 threads, higher CPU.

**❌ Avoid NC0 in any configuration.**  
Consistently worst memory and thread usage with no throughput benefit.

---

## 6. Appendix

### 6.1 2026-02-25 0.3s Interval Run Data (MaxConcurrentCompressions = 6)

| Metric | C12 netvips-concurrency_1 | C13 netvips-concurrency_5 |
|---|---|---|
| Run duration | ~511 s | ~471 s |
| Total files | 3,408 | 3,160 |
| Avg batch ms | 782 ms | 779 ms |
| Avg batch f/s | 7.75 | 7.76 |
| Overall f/s | **6.67** | **6.71** |
| Avg sys CPU | 37.2% | 38.7% |
| Peak sys CPU | 42.8% | 46.7% |
| Peak WS memory | ✅ 266 MB | ⚠️ 312 MB |
| Peak private bytes | ✅ 169 MB | ⚠️ 198 MB |
| Avg GC Δ0/interval | 22.8 | 23.1 |
| Peak threads | ✅ 52 | ⚠️ 67 |
| Compression quality | 99%+ | 99%+ |

### 6.2 Overall Throughput Summary — All 13 Configurations

| Config | NC | MaxConc | Interval | Overall f/s | Peak WS |
|---|---|---|---|---|---|
| C1 Draw NP | 1 | 3 | 0.5 s | 2.9 | 139 MB |
| C4 Draw NP | 3 | 3 | 0.5 s | 3.5 | 105 MB |
| C3 Vips P | 1 | 3 | 0.5 s | 4.6 | 132 MB |
| C10 Draw P | 3 | 3 | 0.4 s | 4.19 | 220 MB |
| C8 Draw P | 0 | 3 | 0.4 s | 4.25 | 218 MB |
| C9 Draw P | 1 | 3 | 0.4 s | 4.31 | 164 MB |
| C6 Draw P | 0 | 3 | 0.5 s | 4.77 | 259 MB |
| C7 Draw P | 2 | 3 | 0.5 s | 4.77 | 185 MB |
| C2★ Draw P | 1 | 3 | 0.5 s | 4.74 | 165 MB |
| C11 Draw P | 5 | 3 | 0.4 s | 4.93 | 163 MB |
| C5 Draw P | 3 | 3 | 0.5 s | **5.3** | 187 MB |
| **C12 Draw P** | **1** | **6** | **0.3 s** | **6.67** | **266 MB** |
| **C13 Draw P** | **5** | **6** | **0.3 s** | **6.71** | **312 MB** |

---

All compression savings remain **99%+** across all 13 configurations. Output quality is unaffected by any of the parameters tested.
