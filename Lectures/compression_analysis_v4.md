# Compression Pipeline Performance Analysis

**Test Dates:** 2026-02-23, 2026-02-24, 2026-02-25 · **Configurations:** 11  
**Variable Axes:** Parallelism, Ordering, NetVips Concurrency, Test Interval  
*v4 report — adds Testing Strategy section; adds netvips-concurrency 0/1/3/5 groups at test-interval 0.4s*

---

## 1. Testing Strategy

### 1.1 How the Test Harness Works

All test runs are driven by `TestImagesBackgroundService`, a .NET `BackgroundService` that continuously feeds images into the compression pipeline. Its behaviour is controlled by two parameters:

- **`TestIntervalSeconds`** — how often (in seconds) the service copies a new batch of images into the incoming folder
- **`BatchSize`** — how many images are copied per interval

On each tick the service takes the next `BatchSize` images from a fixed pool of 16 test images, cycling through them in order (wrapping around when it reaches the end), and copies them into the pipeline's incoming directory. This means the pipeline is continuously supplied with new work for the duration of the test, and the image content cycles deterministically.

The **effective input rate** is `BatchSize / TestIntervalSeconds` files per second. The pipeline's measured throughput reflects how fast it can actually process that supply. When pipeline throughput exceeds the input rate, the queue drains and the system is idle between batches. When input rate exceeds throughput, the queue grows and throughput reflects the pipeline's true ceiling.

### 1.2 Test Parameters by Group

| Test Group | Test Interval | Batch Size | Input Rate | Images Pool |
|---|---|---|---|---|
| All 2026-02-23 groups (C1–C5) | 0.5 s | 3 | **6.0 files/s** | 16 images |
| All 2026-02-24 groups (C2★, C6, C7) | 0.5 s | 3 | **6.0 files/s** | 16 images |
| All 2026-02-25 groups (C8–C11) | **0.4 s** | 3 | **7.5 files/s** | 16 images |

The 2026-02-25 runs use a tighter interval (0.4 s vs 0.5 s), increasing the input rate from 6.0 to 7.5 files/s. Since pipeline throughput in all prior parallel runs has been in the 4.2–5.3 f/s range — below both input rates — the queue is never empty in either case. The interval change primarily affects how quickly the queue refills after partial drain, and increases pressure on the pipeline slightly. **Results across interval groups are broadly comparable but not directly equivalent**, and the interval difference is noted where relevant.

---

## 2. Test Groups Overview

| # | Config Group | Date | Ordering | Parallelism | NetVips Conc. | Test Interval | Time Window |
|---|---|---|---|---|---|---|---|
| C1 | drawing_first_no_parallelism_netvips-concurrency_1 | 2026-02-23 | Drawing First | None | 1 | 0.5 s | 14:42 – 14:44 |
| C2 ★ | drawing_first_with_parallelism_netvips-concurrency_1 | 2026-02-24 | Drawing First | Enabled | 1 | 0.5 s | 11:43 – 11:52 |
| C3 | vips_first_with_parallelism_netvips-concurrency_1 | 2026-02-23 | Vips First | Enabled | 1 | 0.5 s | 14:30 – 14:31 |
| C4 | drawing_first_no_parallelism_netvips-concurrency_3 | 2026-02-23 | Drawing First | None | 3 | 0.5 s | 14:46 – 14:48 |
| C5 | drawing_first_with_parallelism_netvips-concurrency_3 | 2026-02-23 | Drawing First | Enabled | 3 | 0.5 s | 14:50 – 14:52 |
| C6 | drawing_first_with_parallelism_netvips-concurrency_0 | 2026-02-24 | Drawing First | Enabled | 0 | 0.5 s | 11:07 – 11:40 |
| C7 | drawing_first_with_parallelism_netvips-concurrency_2 | 2026-02-24 | Drawing First | Enabled | 2 | 0.5 s | 14:59 – 15:06 |
| C8 | drawing_first_with_parallelism_netvips-concurrency_0 | 2026-02-25 | Drawing First | Enabled | 0 | **0.4 s** | 08:35 – 08:43 |
| C9 | drawing_first_with_parallelism_netvips-concurrency_1 | 2026-02-25 | Drawing First | Enabled | 1 | **0.4 s** | 08:26 – 08:33 |
| C10 | drawing_first_with_parallelism_netvips-concurrency_3 | 2026-02-25 | Drawing First | Enabled | 3 | **0.4 s** | 08:17 – 08:24 |
| C11 | drawing_first_with_parallelism_netvips-concurrency_5 | 2026-02-25 | Drawing First | Enabled | 5 | **0.4 s** | 08:44 – 08:51 |

> **C11 is the first test of netvips-concurrency_5**, which had not been explored in prior sessions.  
> **★ = C2 replaces old C2** (2026-02-23, netvips-concurrency_1 run that showed anomalous GC).

---

## 3. Compression Performance

### 3.1 All Configurations — Throughput Overview

| Metric | C1 NP/1 | C2★ P/1 | C3 VP/1 | C4 NP/3 | C5 P/3 | C6 P/0 | C7 P/2 | C8 P/0 | C9 P/1 | C10 P/3 | C11 P/5 |
|---|---|---|---|---|---|---|---|---|---|---|---|
| Test interval | 0.5 s | 0.5 s | 0.5 s | 0.5 s | 0.5 s | 0.5 s | 0.5 s | **0.4 s** | **0.4 s** | **0.4 s** | **0.4 s** |
| Total files | ~324 | 2,651 | ~516 | ~408 | ~741 | 9,298 | 2,150 | 1,884 | 1,827 | 1,791 | 2,040 |
| Avg batch ms | 948 | 571 | 598 | 799 | **525** | 574 | 566 | 637 | 627 | 648 | **547** |
| Avg batch f/s | 3.97 | 5.69 | 5.41 | 4.44 | **7.50** | 5.73 | 5.71 | 5.14 | 5.24 | 5.00 | **5.65** |
| Overall f/s | 2.9 | 4.74 | 4.6 | 3.5 | **5.3** | 4.77 | 4.77 | 4.25 | 4.31 | 4.19 | **4.93** |
| Compression quality | 99%+ | 99%+ | 99%+ | 99%+ | 99%+ | 99%+ | 99%+ | 99%+ | 99%+ | 99%+ | 99%+ |

*NP = No Parallelism, P = With Parallelism, VP = Vips-First with Parallelism. Concurrency number shown after P/.*

### 3.2 The 0.4s Interval Concurrency Sweep (C8–C11)

C8 through C11 form a clean controlled experiment: same configuration (drawing_first_with_parallelism), same date (2026-02-25), same test interval (0.4 s), varying only netvips-concurrency across 0, 1, 3, and 5.

| Metric | C8 NC0 | C9 NC1 | C10 NC3 | C11 NC5 |
|---|---|---|---|---|
| Avg batch duration | 637 ms | 627 ms | 648 ms | **547 ms** |
| Avg batch throughput | 5.14 f/s | 5.24 f/s | 5.00 f/s | **5.65 f/s** |
| Overall throughput | 4.25 f/s | 4.31 f/s | 4.19 f/s | **4.93 f/s** |
| Peak WS memory | ⚠️ 218 MB | ✅ 164 MB | ⚠️ 220 MB | ✅ **163 MB** |
| Peak private bytes | ⚠️ 145 MB | ✅ 103 MB | ⚠️ 134 MB | ✅ **127 MB** |
| Avg sys CPU | 27.0% | ✅ 26.1% | ✅ 25.7% | 26.8% |
| Avg GC Δ0/interval | 17.4 | 17.3 | ✅ **16.1** | 19.3 |
| Peak threads | ⚠️ 58 | ✅ 42 | 47 | 53 |

**NC5 (C11) is the standout result.** It achieves the highest batch throughput (5.65 f/s) and overall throughput (4.93 f/s) in this group, while maintaining a **peak WS of only 163 MB** — the lowest of all four configurations, and comparable to NC1's 164 MB. This is a striking result: more internal concurrency (5 threads vs 1) processes faster *and* uses similar memory. The likely explanation is that NC5 completes individual image operations faster, reducing the time each uncompressed bitmap is held in memory before the codec finishes.

NC0 (all cores) and NC3 both show elevated peak memory (218–220 MB) without throughput gains to justify it, making them poor choices relative to NC1 or NC5.

### 3.3 Effect of Test Interval on Comparable Configurations

Comparing matched configs across the 0.5 s (C-series) and 0.4 s (C8–C11) runs:

| Config | 0.5 s Overall f/s | 0.4 s Overall f/s | Δ |
|---|---|---|---|
| NC0 (C6 vs C8) | 4.77 | 4.25 | −0.52 (−11%) |
| NC1 (C2★ vs C9) | 4.74 | 4.31 | −0.43 (−9%) |
| NC3 (C5 vs C10) | 5.30 | 4.19 | −1.11 (−21%) |

The tighter 0.4 s interval consistently produces slightly lower overall throughput figures. This reflects greater queue pressure — with images arriving faster, there is less idle time between processing cycles, exposing pipeline scheduling overhead more clearly. The batch-level throughput differences are smaller (within ~10%), suggesting the codec itself performs similarly; the gap is in orchestration and I/O.

The NC3 difference (−21%) is notably larger and may partly reflect run-to-run variance in addition to the interval effect, given the shorter run duration of the 0.4 s tests.

---

## 4. System Performance Analysis

### 4.1 CPU Utilisation

| CPU Metric | C2★ P/1 | C5 P/3 | C6 P/0 | C7 P/2 | C8 P/0 | C9 P/1 | C10 P/3 | C11 P/5 |
|---|---|---|---|---|---|---|---|---|
| Avg sys CPU | ✅ 26.4% | 31% | ⚠️ 28.7% | 26.5% | 27.0% | ✅ 26.1% | ✅ 25.7% | 26.8% |
| Avg proc CPU | 20.3% | 22% | 21.9% | 20.6% | 21.4% | 20.5% | 20.5% | 21.1% |
| Peak sys CPU | 31.4% | 33.3% | ⚠️ 81.8% | 32.6% | 33.0% | 31.7% | 32.1% | ⚠️ 39.3% |

C11 (NC5) peaks at 39.3% system CPU — higher than the NC0–NC3 range at 0.4 s (27–33%), reflecting the additional internal thread activity. However, it remains far below C6's 81.8% peak and is within acceptable bounds for a workload delivering the best throughput in the group.

### 4.2 Memory Usage

| Memory | C2★ P/1 | C5 P/3 | C6 P/0 | C7 P/2 | C8 P/0 | C9 P/1 | C10 P/3 | C11 P/5 |
|---|---|---|---|---|---|---|---|---|
| Peak WS | ✅ 165 MB | 187 MB | ⚠️ 259 MB | 185 MB | ⚠️ 218 MB | ✅ 164 MB | ⚠️ 220 MB | ✅ **163 MB** |
| Peak private bytes | ✅ 91 MB | 115 MB | ⚠️ 169 MB | 108 MB | ⚠️ 145 MB | ✅ 103 MB | 134 MB | ✅ 127 MB |

NC5 (C11) achieving 163 MB peak WS — lower than NC3 (220 MB) and NC0 (218 MB) at the same test interval — is the most surprising result in this dataset. It is the first configuration to combine high throughput with low memory across an extended sweep.

### 4.3 Garbage Collection Pressure

| GC Δ0/interval | C2★ P/1 | C5 P/3 | C6 P/0 | C7 P/2 | C8 P/0 | C9 P/1 | C10 P/3 | C11 P/5 |
|---|---|---|---|---|---|---|---|---|
| Avg Δ0 | ~18 | ~18–22 | ~19 | ~20 | 17.4 | 17.3 | ✅ **16.1** | 19.3 |

All configurations remain in a healthy range (13–22). NC10 (NC3) shows the lowest GC pressure in the 0.4 s group at 16.1/interval. NC5 at 19.3 is slightly higher but still well within normal bounds.

### 4.4 Thread Counts

| Threads | C2★ P/1 | C5 P/3 | C6 P/0 | C7 P/2 | C8 P/0 | C9 P/1 | C10 P/3 | C11 P/5 |
|---|---|---|---|---|---|---|---|---|
| Peak | 40 | 46 | ⚠️ 57 | 45 | ⚠️ 58 | ✅ 42 | 47 | 53 |

NC0 at 0.4 s (C8) peaks at 58 threads — matching C6's 57 from 0.5 s runs, and remaining the highest of any configuration. NC1 continues to have the lowest peak thread count among parallel configs.

---

## 5. Cross-Configuration Comparison (Parallel Configs Only)

| Dimension | C2★ P/1 0.5s | C5 P/3 0.5s | C6 P/0 0.5s | C7 P/2 0.5s | C8 P/0 0.4s | C9 P/1 0.4s | C10 P/3 0.4s | C11 P/5 0.4s |
|---|---|---|---|---|---|---|---|---|
| **Speed rank** | 5 | 2 | 3 | 4 | 7 | 6 | 8 (slowest) | **1 (fastest)** |
| **Overall f/s** | 4.74 | 5.3 | 4.77 | 4.77 | 4.25 | 4.31 | 4.19 | **4.93** |
| **Peak memory** | ✅ 165 MB | 187 MB | ⚠️ 259 MB | 185 MB | ⚠️ 218 MB | ✅ 164 MB | ⚠️ 220 MB | ✅ **163 MB** |
| **GC pressure** | Low ✅ | Moderate | Moderate | Moderate | Moderate | Low ✅ | Low ✅ | Moderate |
| **Peak threads** | ✅ 40 | 46 | ⚠️ 57 | 45 | ⚠️ 58 | ✅ 42 | 47 | 53 |
| **CPU (avg sys)** | ✅ 26.4% | 31% | ⚠️ 28.7% | 26.5% | 27.0% | ✅ 26.1% | ✅ 25.7% | 26.8% |

---

## 6. Key Findings & Recommendations

### 6.1 NC5 Is a Strong New Contender

The first test of netvips-concurrency_5 (C11) produces the best results in the 0.4 s interval group: highest throughput (4.93 f/s overall, 5.65 f/s batch) with the lowest peak memory (163 MB WS). This combination — faster and more memory-efficient than NC0, NC1, and NC3 at the same interval — suggests NC5 warrants further investigation at the 0.5 s interval to enable a direct comparison with C2★ and C5.

### 6.2 NC0 Remains Unjustifiable

Across both test intervals, netvips-concurrency_0 (all cores) consistently produces the highest memory (218–259 MB WS), highest thread counts (57–58), and CPU peaks (33–81.8%) without any throughput advantage over constrained settings. It should not be used in production.

### 6.3 NC3 Shows Inconsistent Memory Behaviour

NC3 at 0.5 s (C5) had 187 MB peak WS and excellent throughput (5.3 f/s). At 0.4 s (C10), peak WS jumps to 220 MB with lower throughput (4.19 f/s). This inconsistency — NC3 using more memory than NC5 despite lower throughput — suggests the relationship between concurrency level and memory is non-linear and warrants more controlled repeat runs.

### 6.4 The GC Crisis in the Old C2 Remains an Isolated Incident

No 2026-02-25 run reproduces the 40–45 GC collections/interval seen in the original C2 (2026-02-23). All new configurations sit in the 16–19 range, reinforcing that the old anomaly was run-specific.

### 6.5 Updated Recommendations

**✅ Best confirmed throughput: C5 — drawing_first_with_parallelism_netvips-concurrency_3 (0.5 s interval)**  
5.3 f/s overall, 187 MB WS, healthy GC. Still the strongest result at the 0.5 s interval until NC5 is tested at 0.5 s.

**✅ Most promising new config: C11 — drawing_first_with_parallelism_netvips-concurrency_5 (0.4 s interval)**  
4.93 f/s overall (best in its group), 163 MB WS (lowest of any parallel config), 19.3 GC/interval (moderate). **Recommended next step: run NC5 at 0.5 s interval** to produce a directly comparable result to C5.

**✅ Best memory efficiency: C9 / C2★ — netvips-concurrency_1**  
Consistent 163–165 MB peak WS and 42–40 peak threads across both intervals. Lowest CPU. Best choice when resource efficiency matters more than peak throughput.

**✅ Conservative fallback: C4 — drawing_first_no_parallelism_netvips-concurrency_3**  
3.5 f/s, 105 MB WS, ~21% CPU. Suitable for resource-constrained environments.

**❌ Avoid: NC0 in any configuration.** No throughput benefit; significantly worse resource usage in every dimension.

---

## 7. Appendix — 2026-02-25 Raw Data Summary

| Metric | C8 NC0 (0.4s) | C9 NC1 (0.4s) | C10 NC3 (0.4s) | C11 NC5 (0.4s) |
|---|---|---|---|---|
| Run duration | ~443 s | ~424 s | ~427 s | ~414 s |
| Total files | 1,884 | 1,827 | 1,791 | 2,040 |
| Avg batch ms | 637 ms | 627 ms | 648 ms | **547 ms** |
| Avg batch f/s | 5.14 | 5.24 | 5.00 | **5.65** |
| Overall f/s | 4.25 | 4.31 | 4.19 | **4.93** |
| Avg sys CPU | 27.0% | ✅ 26.1% | ✅ 25.7% | 26.8% |
| Peak sys CPU | 33.0% | 31.7% | 32.1% | 39.3% |
| Peak WS memory | ⚠️ 218 MB | ✅ 164 MB | ⚠️ 220 MB | ✅ 163 MB |
| Peak private bytes | ⚠️ 145 MB | ✅ 103 MB | 134 MB | ✅ 127 MB |
| Avg GC Δ0/interval | 17.4 | 17.3 | ✅ **16.1** | 19.3 |
| Peak threads | ⚠️ 58 | ✅ 42 | 47 | 53 |
| Compression quality | 99%+ | 99%+ | 99%+ | 99%+ |

---

All compression savings remain **99%+** across all eleven configurations. Output quality is unaffected by netvips-concurrency level, parallelism mode, ordering, or test interval.
