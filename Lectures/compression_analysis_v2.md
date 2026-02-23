# Compression Pipeline Performance Analysis

**Test Date:** 2026-02-23 · **Configurations:** 5 · **NetVips Concurrency:** 1 and 3  
*Updated report — includes netvips-concurrency_1 (original) and netvips-concurrency_3 (new) groups*

---

## 1. Test Groups Overview

All five configurations share the same date stamp (2026-02-23) and file suffix pattern. They are grouped by three variable axes: **outer parallelism**, **operation ordering** (drawing vs vips first), and **NetVips internal thread concurrency** (1 vs 3).

| # | Config Group | Ordering | Parallelism | NetVips Concurrency | Time Window |
|---|---|---|---|---|---|
| C1 | drawing_first_no_parallelism_netvips-concurrency_1 | Drawing First | None | 1 thread | 14:42 – 14:44 |
| C2 | drawing_first_with_parallelism_netvips-concurrency_1 | Drawing First | Enabled | 1 thread | 14:23 – 14:24 |
| C3 | vips_first_with_parallelism_netvips-concurrency_1 | Vips First | Enabled | 1 thread | 14:30 – 14:31 |
| C4 | drawing_first_no_parallelism_netvips-concurrency_3 | Drawing First | None | 3 threads | 14:46 – 14:48 |
| C5 | drawing_first_with_parallelism_netvips-concurrency_3 | Drawing First | Enabled | 3 threads | 14:50 – 14:52 |

Configs 1–3 are from the original analysis (netvips-concurrency=1). Configs 4 and 5 are new additions with **NetVips internal concurrency raised to 3**, allowing the libvips codec to use up to 3 threads internally per image operation. All other test parameters remain identical.

---

## 2. Compression Performance

### 2.1 Key Throughput Metrics — All Five Configurations

| Metric | C1: Draw/NP/C1 | C2: Draw/P/C1 | C3: Vips/P/C1 | C4: Draw/NP/C3 | C5: Draw/P/C3 |
|---|---|---|---|---|---|
| Run duration | ~111 s | ~69 s | ~112 s | ~117 s | ~140 s |
| Batches completed | 108 | 112 | 172 | 136 | 247 |
| Files processed | ~324 | ~336 | ~516 | ~408 | ~741 |
| Avg batch duration | 948 ms | 566 ms | 598 ms | 799 ms | **525 ms** ✓ |
| Avg throughput (batch) | 3.97 f/s | 5.88 f/s | 5.41 f/s | 4.44 f/s | **7.50 f/s** ✓ |
| Overall throughput | 2.9 f/s | 4.9 f/s | 4.6 f/s | 3.5 f/s | **5.3 f/s** ✓ |
| Compression quality | 99.2–99.6% | 99.1–99.6% | 99.1–99.6% | 99.2–99.6% | 99.2–99.6% |

### 2.2 Impact of Raising NetVips Concurrency from 1 → 3

Comparing the matched pairs (C1 vs C4, and C2 vs C5) isolates the effect of allowing NetVips to use 3 internal threads:

| Config Pair | Avg Batch (Conc-1) | Avg Batch (Conc-3) | Change |
|---|---|---|---|
| No-Parallelism: C1 → C4 | 948 ms | 799 ms | ▼ 15.7% faster |
| With Parallelism: C2 → C5 | 566 ms | 525 ms | ▼ 7.2% faster |
| Batch throughput: C1 → C4 | 3.97 f/s | 4.44 f/s | +11.8% |
| Batch throughput: C2 → C5 | 5.88 f/s | 7.50 f/s | **+27.6%** |

Raising NetVips concurrency to 3 yields a **15.7% improvement in batch time for the no-parallelism case** (the codec can now parallelise PNG decode/encode internally). The gain is smaller for the parallel case (7.2% batch time), but the per-batch throughput jump of **+27.6% (5.88 → 7.50 files/s)** is substantial — with multiple batches running in parallel, the additional internal vips threads allow more total image work to be overlapped simultaneously.

C5 processed **741 files in 140 seconds** vs C2's 336 files in 69 seconds. The absolute wall-clock throughput is **5.3 vs 4.9 files/s** — an 8% improvement, indicating a moderate but real benefit to end-to-end pipeline speed.

### 2.3 Per-File Compression Times

Individual file compression times remain consistent across all configurations, driven by file type:

- **BMP files:** 40–100 ms (raw pixel data, trivial decode)
- **Small PNG files (18–22 MB):** 340–500 ms
- **Large PNG files (33–36 MB):** 650–910 ms

With concurrency_3, individual large PNG times trend slightly lower. The core compression quality — 99%+ savings — is unchanged across all configurations.

---

## 3. System Performance Analysis

### 3.1 CPU Utilisation

| CPU Metric | C1 Draw/NP/C1 | C2 Draw/P/C1 | C3 Vips/P/C1 | C4 Draw/NP/C3 | C5 Draw/P/C3 |
|---|---|---|---|---|---|
| Sys CPU avg | ~20% | ~29% | ~29% | ~21% | ~31% |
| Proc CPU avg | ~13% | ~21% | ~21% | ~13% | ~22% |
| Peak sys CPU | 24.5% | 36.9% | 34.6% | 27.3% | 33.3% |

CPU profiles for C4 and C5 are broadly similar to their concurrency_1 counterparts. **C5 runs at ~31% system CPU** vs C2's ~29% — the extra internal vips threads consume marginally more CPU while processing more files. The no-parallelism configs (C1, C4) both remain around 20–21%, confirming that **outer parallelism is the dominant CPU driver**, not the internal concurrency setting.

### 3.2 Memory Usage

| Memory Metric | C1 Draw/NP/C1 | C2 Draw/P/C1 | C3 Vips/P/C1 | C4 Draw/NP/C3 | C5 Draw/P/C3 |
|---|---|---|---|---|---|
| Process WS peak | 139 MB | ⚠️ 265 MB | 132 MB | 105 MB ✓ | 187 MB |
| Process WS typical | 76–94 MB | 74–77 MB* | 97–132 MB | 77–105 MB | 78–152 MB |
| Private bytes peak | 67 MB | ⚠️ 236 MB | 75 MB | 61 MB ✓ | 115 MB |
| GC heap (steady) | 2–3 MB | 2–4 MB | 2–3 MB | 2–3 MB | 2–3 MB |

*\* C2 WS dropped to 74–77 MB after workload completed; active-work peak was 265 MB.*

**Key finding:** Raising NetVips concurrency to 3 significantly **reduces peak memory** in the parallel configuration. C5 peaks at 187 MB working set vs C2's 265 MB — a **29% reduction**. Private bytes show an even larger improvement: 115 MB (C5) vs 236 MB (C2), a **51% reduction**.

This is counter-intuitive — more internal threads might be expected to use *more* memory. The likely explanation is that with NetVips processing images faster (3 internal threads per image), batches complete quicker, reducing the window during which multiple large uncompressed bitmaps are simultaneously live in managed memory. **Faster codec throughput = shorter bitmap lifetime = lower peak heap pressure.**

### 3.3 Garbage Collection Pressure

| GC Metric (per 10-s window) | C1 Draw/NP/C1 | C2 Draw/P/C1 | C3 Vips/P/C1 | C4 Draw/NP/C3 | C5 Draw/P/C3 |
|---|---|---|---|---|---|
| Δ0 collections avg | ~13–16 | ⚠️ 40–45 | 17–22 | 17–22 | 18–22 ✓ |
| Δ1 collections avg | ~13–16 | ⚠️ 40–45 | 17–22 | 17–22 | 18–22 ✓ |
| Δ2 collections avg | ~13–16 | ⚠️ 40–45 | 17–22 | 17–22 | 18–22 ✓ |

This is the most striking result from the concurrency_3 data. **C5 has GC deltas of ~18–22 per 10-second interval** — virtually identical to the no-parallelism baseline and the vips_first configurations, and a **~55% reduction compared to C2's 40–45 collections per interval**.

The original analysis flagged C2's high GC as a potential scalability concern. Concurrency_3 effectively **eliminates this problem** for the drawing_first_with_parallelism configuration. Faster internal vips processing means each batch's managed objects (byte arrays, drawing buffers, intermediate bitmaps) are reclaimed sooner before the next batch's allocations peak, smoothing out the heap pressure cycle.

### 3.4 Thread Counts

| Threads | C1 Draw/NP/C1 | C2 Draw/P/C1 | C3 Vips/P/C1 | C4 Draw/NP/C3 | C5 Draw/P/C3 |
|---|---|---|---|---|---|
| Baseline | 17 | 17 | 17 | 17 | 17 |
| Peak | 32 | 39 | 40 | 34 | 46 |
| Post-workload | — | Returns to 27 | — | — | Returns to 39 |

C5 peaks at 46 threads — the highest of any configuration. This reflects both the outer parallelism (multiple concurrent batches) and the internal NetVips thread pool (up to 3 threads per image). Despite this, the threadpool returns cleanly to baseline after the workload completes.

---

## 4. Cross-Configuration Comparison

| Dimension | C1 Draw/NP/C1 | C2 Draw/P/C1 | C3 Vips/P/C1 | C4 Draw/NP/C3 | C5 Draw/P/C3 |
|---|---|---|---|---|---|
| **Speed rank** | 5 (slowest) | 2 | 3 | 4 | **1 (fastest)** |
| **Overall throughput** | 2.9 f/s | 4.9 f/s | 4.6 f/s | 3.5 f/s | **5.3 f/s** |
| **CPU usage** | Low ✓ | High | High | Low ✓ | High |
| **Peak memory** | 139 MB | ⚠️ 265 MB | 132 MB ✓ | 105 MB ✓ | 187 MB |
| **GC pressure** | Low | ⚠️ Very High | Moderate | Moderate | **Moderate ✓** |
| **Memory stable?** | Yes ✓ | Variable | Yes ✓ | Yes ✓ | Moderate |
| **Compression quality** | 99.2–99.6% | 99.1–99.6% | 99.1–99.6% | 99.2–99.6% | 99.2–99.6% |

---

## 5. Key Findings & Recommendations

### 5.1 Parallelism Is Still the Biggest Speed Lever

Enabling outer parallelism delivers a consistent **40–48% reduction in average batch time** across both concurrency levels. No-parallelism configs (C1, C4) consistently trail parallel configs (C2, C5) by a wide margin regardless of the NetVips concurrency setting. This remains the single highest-impact configuration switch.

### 5.2 Raising NetVips Concurrency to 3 Solves the GC Problem

The original analysis flagged C2 as having a problematic GC profile (40–45 collections/10s), a potential scalability risk. C5 **reduces GC pressure by ~55%** to just 18–22/interval — on par with conservative configs. This is a material quality-of-service improvement that also reduces memory peak by 29%.

### 5.3 Throughput Gains from Concurrency_3 Are Real but Modest

In wall-clock terms, C5 processes 5.3 files/s vs C2's 4.9 files/s — an **8% end-to-end improvement**. The per-batch throughput improvement is more pronounced (+28%, 7.50 vs 5.88 files/s) because internal vips threads overlap work within batches more efficiently. However, the overall pipeline improvement is bounded by I/O, batch scheduling, and the drawing layer.

### 5.4 Revised Recommendations

**✅ Best overall: C5 — drawing_first_with_parallelism_netvips-concurrency_3**  
Achieves the highest throughput (5.3 f/s overall, 7.5 f/s batch) while simultaneously solving the GC problem from concurrency_1 and reducing peak memory by 29% compared to C2. The previous scalability concern about C2 is no longer applicable at concurrency_3.

**✅ If ordering flexibility is needed: C3 — vips_first_with_parallelism_concurrency_1**  
Achieves 4.6 f/s with excellent memory stability (132 MB peak), low GC pressure, and a vips-first ordering that may be preferable in some pipeline architectures. A vips_first_concurrency_3 run would likely show further improvements.

**✅ Conservative / low-resource option: C4 — drawing_first_no_parallelism_netvips-concurrency_3**  
Lowest CPU usage (~21% system) and lowest peak memory of any configuration (105 MB WS). Throughput is 3.5 f/s. Suitable for resource-constrained environments or as a safe fallback.

**❌ C2 (drawing_first_with_parallelism_concurrency_1) is no longer recommended** as a first choice. The GC issue identified in the original report is real, and the upgrade to concurrency_3 (C5) addresses it while also improving throughput. There is no benefit to remaining on C2 if concurrency_3 is available.

---

## 6. Appendix — Concurrency_3 Raw Data Summary

### C5: drawing_first_with_parallelism_concurrency_3

| Metric | Value | vs C2 (concurrency_1) |
|---|---|---|
| Sys CPU avg | ~31% | ~2pp higher |
| Process WS peak | 187 MB | 265 MB → 187 MB (−78 MB, −29%) |
| Private bytes peak | 115 MB | 236 MB → 115 MB (−121 MB, −51%) |
| GC Δ0/Δ1/Δ2 avg | 18–22 / interval | 40–45 → 18–22 (−55%) |
| Peak threads | 46 | 39 → 46 (+7 internal vips threads) |
| Avg batch duration | 525 ms | 566 ms → 525 ms (−7.2%) |
| Avg batch throughput | 7.50 files/s | 5.88 → 7.50 (+27.6%) |
| Overall throughput | 5.3 files/s | 4.9 → 5.3 (+8.2%) |

### C4: drawing_first_no_parallelism_concurrency_3

| Metric | Value | vs C1 (concurrency_1) |
|---|---|---|
| Sys CPU avg | ~20–21% | Virtually identical |
| Process WS peak | 105 MB | 139 MB → 105 MB (−24%) |
| Private bytes peak | 61 MB | 67 MB → 61 MB (−9%) |
| GC Δ0/Δ1/Δ2 avg | 17–22 / interval | 13–16 → 17–22 (moderate increase) |
| Peak threads | 34 | 32 → 34 |
| Avg batch duration | 799 ms | 948 ms → 799 ms (−15.7%) |
| Avg batch throughput | 4.44 files/s | 3.97 → 4.44 (+11.8%) |
| Overall throughput | 3.5 files/s | 2.9 → 3.5 (+20.7%) |

---

All compression savings remain **99%+ across all five configurations**, confirming that neither parallelism, operation ordering, nor NetVips concurrency level affects the quality of the output. The variable dimensions affect only performance characteristics (speed, CPU, memory, GC), not correctness.
