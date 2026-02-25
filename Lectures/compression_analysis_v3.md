# Compression Pipeline Performance Analysis

**Test Dates:** 2026-02-23 & 2026-02-24 · **Configurations:** 7 · **Variable Axes:** Parallelism, Ordering & NetVips Concurrency  
*v3 report — C2 replaced with a corrected netvips-concurrency_1 run; netvips-concurrency_0 and _2 added as C6 & C7*

---

## 1. Test Groups Overview

Seven configurations are compared across three axes: **outer parallelism**, **operation ordering** (drawing vs vips first), and **netvips-concurrency** (the NetVips internal thread count). The file suffix `vips-concurrency` in the 2026-02-24 logs is a typo for `netvips-concurrency` — they refer to the same setting.

| # | Config Group | Date | Ordering | Parallelism | NetVips Concurrency | Time Window |
|---|---|---|---|---|---|---|
| C1 | drawing_first_no_parallelism_netvips-concurrency_1 | 2026-02-23 | Drawing First | None | 1 | 14:42 – 14:44 |
| C2 ★ | drawing_first_with_parallelism_netvips-concurrency_1 | 2026-02-24 | Drawing First | Enabled | 1 | 11:43 – 11:52 |
| C3 | vips_first_with_parallelism_netvips-concurrency_1 | 2026-02-23 | Vips First | Enabled | 1 | 14:30 – 14:31 |
| C4 | drawing_first_no_parallelism_netvips-concurrency_3 | 2026-02-23 | Drawing First | None | 3 | 14:46 – 14:48 |
| C5 | drawing_first_with_parallelism_netvips-concurrency_3 | 2026-02-23 | Drawing First | Enabled | 3 | 14:50 – 14:52 |
| C6 | drawing_first_with_parallelism_netvips-concurrency_0 | 2026-02-24 | Drawing First | Enabled | 0 | 11:07 – 11:40 |
| C7 | drawing_first_with_parallelism_netvips-concurrency_2 | 2026-02-24 | Drawing First | Enabled | 2 | 14:59 – 15:06 |

> **Note on netvips-concurrency_0:** In NetVips, setting concurrency to 0 means **"use all available CPU cores"** — it is not zero threads. This is the fully unconstrained mode and represents the ceiling of what NetVips will consume internally.

> **Note on C2 replacement:** The original C2 (drawing_first_with_parallelism_netvips-concurrency_1, 2026-02-23) showed severe GC pressure (40–45 collections/10s) and a 265 MB memory peak. The new C2 is a fresh run of the same configuration from 2026-02-24, providing a cleaner baseline and enabling direct comparison with the netvips-concurrency_0 and _2 runs.

---

## 2. Compression Performance

### 2.1 Key Throughput Metrics — All Seven Configurations

| Metric | C1 Draw/NP/1 | C2 ★ Draw/P/1 | C3 Vips/P/1 | C4 Draw/NP/3 | C5 Draw/P/3 | C6 Draw/P/0 | C7 Draw/P/2 |
|---|---|---|---|---|---|---|---|
| Run duration | ~111 s | ~559 s | ~112 s | ~117 s | ~140 s | ~1,950 s | ~451 s |
| Batches completed | 108 | 910 | 172 | 136 | 247 | 3,194 | 741 |
| Total files processed | ~324 | 2,651 | ~516 | ~408 | ~741 | 9,298 | 2,150 |
| Avg batch duration | 948 ms | 571 ms | 598 ms | 799 ms | **525 ms** ✓ | 574 ms | 566 ms |
| Avg throughput (batch) | 3.97 f/s | 5.69 f/s | 5.41 f/s | 4.44 f/s | **7.50 f/s** ✓ | 5.73 f/s | 5.71 f/s |
| Overall throughput | 2.9 f/s | 4.74 f/s | 4.6 f/s | 3.5 f/s | **5.3 f/s** ✓ | 4.77 f/s | 4.77 f/s |
| Compression quality | 99.2–99.6% | 99.2–99.6% | 99.1–99.6% | 99.2–99.6% | 99.2–99.6% | 99.2–99.6% | 99.2–99.6% |

*Column suffix = netvips-concurrency value. NP = No Parallelism, P = With Parallelism. ★ = replaces old C2.*

### 2.2 The NetVips Concurrency Sweep (C2, C6, C7)

C2, C6, and C7 share the same configuration (drawing_first_with_parallelism, 2026-02-24) and differ only in netvips-concurrency. This isolates the effect of that single setting across values 0, 1, and 2:

| Metric | NC0 (all cores) | NC1 (C2) | NC2 | Trend |
|---|---|---|---|---|
| Avg batch duration | 574 ms | 571 ms | 566 ms | Marginal improvement |
| Overall throughput | 4.77 f/s | 4.74 f/s | 4.77 f/s | **Flat — effectively equal** |
| Peak WS memory | ⚠️ 259 MB | ✅ 165 MB | 185 MB | NC1 is best |
| Peak private bytes | ⚠️ 169 MB | ✅ 91 MB | 108 MB | NC1 is best |
| Avg sys CPU | ⚠️ 28.7% | ✅ 26.4% | 26.5% | NC1 is best |
| Peak threads | ⚠️ 57 | 40 | 45 | NC1 is lowest |
| Avg GC Δ0/interval | ~19 | ~18 | ~20 | All moderate |

**Key finding: netvips-concurrency has almost no effect on throughput but a significant effect on memory and CPU.** Across NC0, NC1, and NC2, average batch duration varies by only 8 ms and overall throughput is identical at ~4.74–4.77 f/s. NetVips internal threading is not the bottleneck here — the pipeline's outer batch scheduling and I/O are.

However, the resource cost diverges sharply. NC0 (unconstrained) consumes **259 MB peak WS**, spins up **57 threads**, and hits **81.8% CPU at peak** with a sustained ~28.7% average — without any throughput gain over NC1 or NC2. **NC1 is the sweet spot:** lowest memory (165 MB WS, 91 MB private), lowest CPU (26.4%), fewest threads (40), and GC on par with the others.

### 2.3 New C2 vs Old C2 (both netvips-concurrency_1)

| Metric | Old C2 (2026-02-23) | New C2 ★ (2026-02-24) | Change |
|---|---|---|---|
| Overall throughput | 4.9 f/s | 4.74 f/s | −0.16 f/s (−3.3%) |
| Avg batch duration | 566 ms | 571 ms | +5 ms (negligible) |
| Peak WS memory | 265 MB | ✅ **165 MB** | −37% (−100 MB) |
| Peak private bytes | 236 MB | ✅ **91 MB** | −61% (−145 MB) |
| GC Δ0/interval | ⚠️ 40–45 | ✅ **~18** | **−55% — major improvement** |
| Peak threads | 39 | 40 | Equivalent |
| Avg sys CPU | ~29% | 26.4% | −2.6pp lower |

The new C2 is a substantial improvement over the old at effectively the same throughput. The GC crisis (40–45 collections/interval) is entirely absent in the new run (~18/interval), suggesting the old C2 result was anomalous or influenced by transient system conditions on 2026-02-23.

### 2.4 NetVips Concurrency 1 vs 3 (C2 vs C5)

Raising netvips-concurrency from 1 to 3 (comparing new C2 to C5, both drawing_first_with_parallelism):

| Metric | C2 (NC1) | C5 (NC3) | Change |
|---|---|---|---|
| Overall throughput | 4.74 f/s | **5.3 f/s** | **+11.8%** |
| Avg batch throughput | 5.69 f/s | **7.50 f/s** | **+31.8%** |
| Peak WS memory | 165 MB | 187 MB | +22 MB (+13%) |
| Peak private bytes | 91 MB | 115 MB | +24 MB (+26%) |
| Avg GC Δ0/interval | ~18 | ~18–22 | Comparable |
| Peak threads | 40 | 46 | +6 |
| Avg sys CPU | 26.4% | ~31% | +4.6pp |

Raising netvips-concurrency from 1 to 3 delivers a genuine **+11.8% end-to-end throughput gain** and +31.8% batch throughput, at the cost of moderately more memory (+22 MB WS) and CPU (+4.6pp). This is a favourable trade-off for throughput-focused deployments.

---

## 3. System Performance Analysis

### 3.1 CPU Utilisation

| CPU Metric | C1 Draw/NP/1 | C2 ★ Draw/P/1 | C3 Vips/P/1 | C4 Draw/NP/3 | C5 Draw/P/3 | C6 Draw/P/0 | C7 Draw/P/2 |
|---|---|---|---|---|---|---|---|
| Sys CPU avg | ~20% | ✅ 26.4% | ~29% | ~21% | ~31% | ⚠️ 28.7% | ~26.5% |
| Proc CPU avg | ~13% | ~20.3% | ~21% | ~13% | ~22% | ~21.9% | ~20.6% |
| Peak sys CPU | 24.5% | 31.4% | 34.6% | 27.3% | 33.3% | ⚠️ **81.8%** | 32.6% |

The 81.8% peak system CPU for C6 (NC0) stands out as a risk in shared or multi-tenant environments. The new C2 (NC1) has the most favourable CPU profile of any parallel configuration at 26.4% average and 31.4% peak.

### 3.2 Memory Usage

| Memory Metric | C1 Draw/NP/1 | C2 ★ Draw/P/1 | C3 Vips/P/1 | C4 Draw/NP/3 | C5 Draw/P/3 | C6 Draw/P/0 | C7 Draw/P/2 |
|---|---|---|---|---|---|---|---|
| Process WS peak | 139 MB | ✅ 165 MB | 132 MB | ✅ 105 MB | 187 MB | ⚠️ 259 MB | 185 MB |
| Private bytes peak | 67 MB | ✅ 91 MB | 75 MB | ✅ 61 MB | 115 MB | ⚠️ 169 MB | 108 MB |
| GC heap (steady) | 2–3 MB | 2–3 MB | 2–3 MB | 2–3 MB | 2–3 MB | 2–3 MB | 2–3 MB |

Among parallel configurations, C2 (NC1) offers the lowest memory footprint, followed by C7 (NC2) and C5 (NC3). C6 (NC0) is the worst by a significant margin despite identical throughput to C2 and C7.

### 3.3 Garbage Collection Pressure

| GC (per 10-s window) | C1 Draw/NP/1 | C2 ★ Draw/P/1 | C3 Vips/P/1 | C4 Draw/NP/3 | C5 Draw/P/3 | C6 Draw/P/0 | C7 Draw/P/2 |
|---|---|---|---|---|---|---|---|
| Δ0 avg | 13–16 | ✅ ~18 | 17–22 | 17–22 | 18–22 | ~19 | ~20 |
| Δ1 avg | 13–16 | ✅ ~18 | 17–22 | 17–22 | 18–22 | ~19 | ~20 |
| Δ2 avg | 13–16 | ✅ ~18 | 17–22 | 17–22 | 18–22 | ~19 | ~20 |

All configurations show healthy GC profiles in the 13–22 range. The problematic 40–45 collections/interval seen in the old C2 (2026-02-23) is absent from all current runs, confirming it was anomalous rather than structural.

### 3.4 Thread Counts

| Threads | C1 Draw/NP/1 | C2 ★ Draw/P/1 | C3 Vips/P/1 | C4 Draw/NP/3 | C5 Draw/P/3 | C6 Draw/P/0 | C7 Draw/P/2 |
|---|---|---|---|---|---|---|---|
| Baseline | 17 | 18 | 17 | 17 | 17 | 17 | 21 |
| Peak | 32 | 40 | 40 | 34 | 46 | ⚠️ **57** | 45 |

---

## 4. Cross-Configuration Comparison

| Dimension | C1 Draw/NP/1 | C2 ★ Draw/P/1 | C3 Vips/P/1 | C4 Draw/NP/3 | C5 Draw/P/3 | C6 Draw/P/0 | C7 Draw/P/2 |
|---|---|---|---|---|---|---|---|
| **Speed rank** | 7 (slowest) | 4 | 5 | 6 | **1 (fastest)** | 2 | 3 |
| **Overall f/s** | 2.9 | 4.74 | 4.6 | 3.5 | **5.3** | 4.77 | 4.77 |
| **CPU** | Low ✅ | Low–mod ✅ | Moderate | Low ✅ | Moderate | ⚠️ High | Moderate |
| **Peak memory** | 139 MB | 165 MB ✅ | 132 MB ✅ | **105 MB** ✅ | 187 MB | ⚠️ 259 MB | 185 MB |
| **GC pressure** | Low | Low ✅ | Moderate | Moderate | Moderate | Moderate | Moderate |
| **Peak threads** | 32 | 40 | 40 | 34 | 46 | ⚠️ 57 | 45 |
| **Compression quality** | 99.2–99.6% | 99.2–99.6% | 99.1–99.6% | 99.2–99.6% | 99.2–99.6% | 99.2–99.6% | 99.2–99.6% |

---

## 5. Key Findings & Recommendations

### 5.1 NetVips Concurrency Has Almost No Effect on Throughput at Values 0–2

Across C6 (NC0), C2 (NC1), and C7 (NC2), overall throughput is flat at ~4.74–4.77 f/s and batch duration varies by only 8 ms. NetVips internal threading is not the bottleneck in this workload — the outer batch scheduling and I/O are. Increasing netvips-concurrency from 1 to 2 provides no measurable speed benefit.

### 5.2 NetVips Concurrency_0 (Unconstrained) Should Be Avoided

NC0 delivers the same throughput as NC1 and NC2 but uses 57% more memory (259 vs 165 MB WS), spins up 57 threads, and peaks at 81.8% system CPU. This creates unnecessary resource pressure and contention risk with no benefit. It should not be used in production.

### 5.3 Concurrency_3 Remains the Best Throughput Setting

NC3 (C5) delivers 5.3 f/s overall vs NC1's 4.74 f/s — an 11.8% end-to-end gain — with only moderate increases in memory (+22 MB WS) and CPU (+4.6pp). The per-batch improvement is even larger (+31.8%). For throughput-focused deployments, NC3 remains the strongest choice.

### 5.4 The Old C2 GC Issue Was Likely Anomalous

The 40–45 GC collections/interval from the old C2 run (2026-02-23) does not appear in the new C2 (2026-02-24) under identical configuration, nor in C4, C5, C6, or C7. This strongly suggests it was a transient condition during that specific test run rather than a structural problem with the netvips-concurrency_1 configuration.

### 5.5 Recommendations

**✅ Best throughput: C5 — drawing_first_with_parallelism_netvips-concurrency_3**  
5.3 f/s overall, 7.5 f/s batch, moderate memory (187 MB WS), healthy GC (~18–22/interval).

**✅ Best balance (memory + throughput): C2 — drawing_first_with_parallelism_netvips-concurrency_1**  
4.74 f/s overall, lowest memory of any parallel config (165 MB WS, 91 MB private), lowest CPU (26.4%), healthy GC (~18/interval).

**✅ Lowest resource use: C4 — drawing_first_no_parallelism_netvips-concurrency_3**  
3.5 f/s, lowest peak memory of all configs (105 MB WS), ~21% CPU.

**✅ Ordering alternative: C3 — vips_first_with_parallelism_netvips-concurrency_1**  
4.6 f/s, 132 MB WS, moderate GC. A netvips-concurrency_3 variant would likely bring it closer to C5.

**❌ Avoid: C6 — drawing_first_with_parallelism_netvips-concurrency_0**  
Identical throughput to C2 and C7, but 57% more memory (259 MB WS), 57 peak threads, and CPU bursts to 81.8%.

---

## 6. Appendix — 2026-02-24 Run Data Summary

### NetVips Concurrency Sweep (drawing_first_with_parallelism)

| Metric | C6 netvips-concurrency_0 | C2 ★ netvips-concurrency_1 | C7 netvips-concurrency_2 |
|---|---|---|---|
| Run duration | ~1,950 s | ~559 s | ~451 s |
| Total files processed | 9,298 | 2,651 | 2,150 |
| Avg batch duration | 574 ms | 571 ms | 566 ms |
| Overall throughput | 4.77 f/s | 4.74 f/s | 4.77 f/s |
| Avg sys CPU | ⚠️ 28.7% (peak 81.8%) | ✅ 26.4% | 26.5% |
| Peak WS memory | ⚠️ 259 MB | ✅ 165 MB | 185 MB |
| Peak private bytes | ⚠️ 169 MB | ✅ 91 MB | 108 MB |
| Avg GC Δ0/interval | ~19 | ~18 | ~20 |
| Peak threads | ⚠️ 57 | ✅ 40 | 45 |
| Compression quality | 99.2–99.6% | 99.2–99.6% | 99.2–99.6% |

---

All compression savings remain **99%+ across all seven configurations**, confirming that netvips-concurrency, parallelism, and operation ordering have no effect on output quality. The variable dimensions affect only resource usage and speed.
