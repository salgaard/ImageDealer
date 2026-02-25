# Compression Pipeline Performance Analysis

**Test Dates:** 2026-02-23, 2026-02-24, 2026-02-25 · **Configurations:** 14  
**Variable Axes:** Parallelism, Ordering, NetVips Concurrency, Test Interval, Batch Size, MaxConcurrentCompressions, **Image Format** *v6 report — adds C14 (BMP-only workload) at MaxConcurrentCompressions 6*

---

## 1. Testing Strategy

### 1.1 How the Test Harness Works

All test runs are driven by `TestImagesBackgroundService`, a .NET `BackgroundService` that continuously feeds images into the compression pipeline. On each tick it takes the next `BatchSize` images from a fixed pool of test images (16 mixed images for C1–C13; BMP-only for C14), cycling through them in order, and copies them into the pipeline's incoming directory.

Three parameters control load on the pipeline:

- **`TestIntervalSeconds`** — how often the service copies a new batch into the incoming folder
- **`BatchSize`** — how many images are copied per interval
- **`MaxConcurrentCompressions`** — how many compression jobs the pipeline executes in parallel (the outer parallelism limit)

The **effective input rate** is `BatchSize ÷ TestIntervalSeconds` files per second. When input rate exceeds pipeline throughput, the queue stays full and throughput reflects the pipeline's sustained ceiling.

The pipeline's **internal compression batch size** (how many files are grouped into a single batch job) was also changed between test groups.

### 1.2 Test Parameters by Group

| Test Groups | Interval | Batch Size | Input Rate | MaxConc. | Comp. Batch Max | Images Pool |
|---|---|---|---|---|---|---|
| C1–C5 (2026-02-23) | 0.5 s | 3 | 6.0 f/s | **3** | **3** | Mixed (16) |
| C2★, C6, C7 (2026-02-24) | 0.5 s | 3 | 6.0 f/s | **3** | **3** | Mixed (16) |
| C8–C11 (2026-02-25) | 0.4 s | 3 | 7.5 f/s | **3** | **3** | Mixed (16) |
| C12–C13 (2026-02-25) | 0.3 s | 4 | 13.3 f/s | **6** | **6** | Mixed (16) |
| **C14 (2026-02-25)** | **0.5 s** | **3** | **6.0 f/s** | **6** | **3** | **Only BMP** |

The 0.3 s group changes **three variables simultaneously** relative to all previous groups: tighter interval, larger test batch, and doubled outer parallelism. The input rate jumps to 13.3 f/s — nearly double the 0.4 s group and well above observed pipeline ceiling in any prior group. **These runs are not directly comparable to previous groups** and should be interpreted as a new regime exploring what happens when the outer parallelism ceiling is lifted.

---

## 2. Test Groups Overview

| # | Config | Date | Ordering | Parallelism | NetVips Conc. | MaxConc. | Comp. Batch | Interval |
|---|---|---|---|---|---|---|---|---|
| C1 | drawing_first_no_parallelism_NC1 | 02-23 | Drawing | None | 1 | 3 | 3 | 0.5 s |
| C2 | drawing_first_with_parallelism_NC1 | 02-24 | Drawing | Enabled | 1 | 3 | 3 | 0.5 s |
| C3 | vips_first_with_parallelism_NC1 | 02-23 | Vips | Enabled | 1 | 3 | 3 | 0.5 s |
| C4 | drawing_first_no_parallelism_NC3 | 02-23 | Drawing | None | 3 | 3 | 3 | 0.5 s |
| C5 | drawing_first_with_parallelism_NC3 | 02-23 | Drawing | Enabled | 3 | 3 | 3 | 0.5 s |
| C6 | drawing_first_with_parallelism_NC0 | 02-24 | Drawing | Enabled | 0 | 3 | 3 | 0.5 s |
| C7 | drawing_first_with_parallelism_NC2 | 02-24 | Drawing | Enabled | 2 | 3 | 3 | 0.5 s |
| C8 | drawing_first_with_parallelism_NC0 | 02-25 | Drawing | Enabled | 0 | 3 | 3 | 0.4 s |
| C9 | drawing_first_with_parallelism_NC1 | 02-25 | Drawing | Enabled | 1 | 3 | 3 | 0.4 s |
| C10 | drawing_first_with_parallelism_NC3 | 02-25 | Drawing | Enabled | 3 | 3 | 3 | 0.4 s |
| C11 | drawing_first_with_parallelism_NC5 | 02-25 | Drawing | Enabled | 5 | 3 | 3 | 0.4 s |
| C12 | drawing_first_with_parallelism_NC1 | 02-25 | Drawing | Enabled | 1 | 6 | 6 | 0.3 s |
| C13 | drawing_first_with_parallelism_NC5 | 02-25 | Drawing | Enabled | 5 | 6 | 6 | 0.3 s |
| **C14** | **drawing_first_with_paral_NC1 (BMP)** | **02-25** | **Drawing** | **Enabled** | **1** | **6** | **3** | **0.5 s** |

---

## 3. Compression Performance

### 3.1 Throughput — All Configurations

| Metric | C1 | C2★ | C3 | C4 | C5 | C6 | C7 | C8 | C9 | C10 | C11 | **C12** | **C13** | **C14 (BMP)** |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| Interval | 0.5 | 0.5 | 0.5 | 0.5 | 0.5 | 0.5 | 0.5 | 0.4 | 0.4 | 0.4 | 0.4 | **0.3** | **0.3** | **0.5** |
| MaxConc. | 3 | 3 | 3 | 3 | 3 | 3 | 3 | 3 | 3 | 3 | 3 | **6** | **6** | **6** |
| Total files | ~324 | 2,651 | ~516 | ~408 | ~741 | 9,298 | 2,150 | 1,884 | 1,827 | 1,791 | 2,040 | **3,408** | **3,160** | **1,838** |
| Avg batch ms | 948 | 571 | 598 | 799 | 525 | 574 | 566 | 637 | 627 | 648 | **547** | 782 | 779 | **75** |
| Avg batch f/s | 3.97 | 5.69 | 5.41 | 4.44 | **7.50** | 5.73 | 5.71 | 5.14 | 5.24 | 5.00 | 5.65 | 7.75 | **7.76** | **18.70** |
| Overall f/s | 2.9 | 4.74 | 4.6 | 3.5 | 5.3 | 4.77 | 4.77 | 4.25 | 4.31 | 4.19 | 4.93 | **6.67** | **6.71** | **5.20** |

### 3.2 The MaxConcurrentCompressions Effect
Raising MaxConcurrentCompressions from 3 to 6 remains the primary throughput lever for mixed workloads (C12/C13). However, **C14** reveals that image format is an even more powerful variable: by using only BMP images, the pipeline handles batches in just **75 ms**, pushing batch-level throughput to **18.7 f/s**. 

Note that C14's overall throughput (**5.2 f/s**) is lower than C12 because it was tested at a 0.5s interval (Input Rate = 6.0 f/s). At this speed, the pipeline is no longer the bottleneck; it is waiting on the test harness.

---

## 4. System Performance Analysis

### 4.1 CPU and Memory (High Concurrency)

| Metric | C12 NC1 0.3s | C13 NC5 0.3s | **C14 BMP NC1 0.5s** |
|---|---|---|---|
| Avg sys CPU | 37.2% | 38.7% | **13.6%** |
| Peak WS | 266 MB | 312 MB | **188 MB** |
| Avg GC Δ0 | 22.8 | 23.1 | ⚠️ **36.8** |
| Peak Threads | 52 | 67 | **38** |

C14 shows significantly lower CPU and memory usage compared to other MaxConc=6 runs, as BMP compression is computationally cheaper. However, it exhibits much higher **GC Δ0 (36.8)**, suggesting high-frequency object allocation during BMP processing.

---

## 5. Key Findings & Recommendations

### 5.1 Format-Specific Optimization
The pipeline is extremely efficient at processing BMP images, achieving nearly **3x the batch throughput** of mixed workloads. If the production workload is heavily BMP-weighted, the pipeline can likely handle much higher input rates than the current test harness provides.

### 5.2 Recommendations

**✅ For BMP-Heavy Workloads (C14):**
The pipeline is "idling" even at 5.2 f/s. If BMPs are the primary format, `MaxConcurrentCompressions` could likely be lowered to 3 to save memory without any loss in throughput, or the `TestInterval` could be tightened to 0.1s to find the true ceiling.

**✅ Highest Throughput (Mixed Workload): C12**
6.67 f/s overall. NC1 remains preferred over NC5 at high concurrency due to 17% lower memory footprint (266MB vs 312MB) and fewer threads.

---

## 6. Appendix

### 6.1 Overall Throughput Summary — All 14 Configurations

| Config | NC | MaxConc | Interval | Overall f/s | Peak WS |
|---|---|---|---|---|---|
| C1 Draw NP | 1 | 3 | 0.5 s | 2.9 | 139 MB |
| C4 Draw NP | 3 | 3 | 0.5 s | 3.5 | 105 MB |
| C10 Draw P | 3 | 3 | 0.4 s | 4.19 | 220 MB |
| C8 Draw P | 0 | 3 | 0.4 s | 4.25 | 218 MB |
| C9 Draw P | 1 | 3 | 0.4 s | 4.31 | 164 MB |
| C3 Vips P | 1 | 3 | 0.5 s | 4.6 | 132 MB |
| C2★ Draw P | 1 | 3 | 0.5 s | 4.74 | 165 MB |
| C6 Draw P | 0 | 3 | 0.5 s | 4.77 | 259 MB |
| C7 Draw P | 2 | 3 | 0.5 s | 4.77 | 185 MB |
| C11 Draw P | 5 | 3 | 0.4 s | 4.93 | 163 MB |
| **C14 Draw P (BMP)** | **1** | **6** | **0.5 s** | **5.20** | **188 MB** |
| C5 Draw P | 3 | 3 | 0.5 s | **5.3** | 187 MB |
| **C12 Draw P** | **1** | **6** | **0.3 s** | **6.67** | **266 MB** |
| **C13 Draw P** | **5** | **6** | **0.3 s** | **6.71** | **312 MB** |

---
*All compression savings remain 99%+ across all 14 configurations.*