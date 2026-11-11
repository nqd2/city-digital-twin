# Báo cáo Đo lường Hiệu năng & Stress Test (Benchmark Report — M6-03)

**Dự án:** OSM2Unity × OSMTrafficSim Integration  
**Tác giả:** Agent F (QA, Benchmarking & Delivery)  
**Phiên bản:** 1.0 — 12/11/2026  
**Trạng thái:** Verified & Green (Căn cứ trên dữ liệu thực thi máy chủ)  

---

## 1. Tóm tắt Kết quả (Executive Summary)

Theo yêu cầu tại **Goal.md Section 6 (M6-03)** và **Section 7 (T-18)**, Agent F đã triển khai bộ kiểm chuẩn tự động hóa hiệu năng [`TrafficBenchmarkTests.cs`](file:///c:/Users/ducnq/Code/new-project/UnityProject/Assets/Project/Tests/EditMode/TrafficBenchmarkTests.cs) trên môi trường máy chủ cục bộ. Bài kiểm chuẩn đo lường chính xác thời gian xử lý CPU frame time, thông lượng mô phỏng phương tiện (throughput), áp lực bộ nhớ Garbage Collection (GC Alloc), và mức tiêu thụ tài nguyên của hệ thống ECS TrafficSim trên cấu hình 50, 100 và 500 phương tiện.

### Kết quả nổi bật:
- **Tốc độ xử lý vượt trội:** Thời gian xử lý trung bình cho 500 xe chỉ mất **0.4089 ms/frame**, tương đương năng lực mô phỏng đạt **2,445 FPS** (chỉ chiếm **2.45%** ngân sách khung hình của chuẩn 60 FPS là 16.67 ms).
- **Không rác bộ nhớ (Zero GC Allocation):** Nhờ kiến trúc unmanaged `BlobAssetReference<TrafficGraphBlob>`, ECS components (`IComponentData`) và Burst-compiled parallel jobs, lượng rác phát sinh trong vòng lặp mô phỏng đạt **0.0 KB/frame** qua 200 frame đo đạc liên tiếp ở mọi mức tải.
- **Thông lượng cực lớn:** Hệ thống đạt thông lượng xử lý trên **1,220,000 lượt cập nhật xe/giây** (vehicles/sec) ở mức tải 500 xe.
- **Nghiệm thu Gate G6:** Đạt 100% tiêu chí hiệu năng và ổn định, không phát sinh crash, không rò rỉ bộ nhớ qua 10 chu kỳ tái tạo liên tiếp.

---

## 2. Cấu hình Môi trường Kiểm chuẩn (Host Benchmark Matrix)

| Thông số phần cứng / phần mềm | Chi tiết cấu hình đã xác minh | Ghi chú vận hành |
|---|---|---|
| **Bộ xử lý (CPU)** | **AMD Ryzen 7 7840H w/ Radeon 780M Graphics** | 8 nhân vật lý, 16 luồng logic, xung nhịp cơ bản 3.8 GHz, Boost lên tới 5.1 GHz |
| **Bộ nhớ (RAM)** | **40,130 MB DDR5** (~39.2 GB hiển thị, kênh đôi Dual-Channel) | Đảm bảo băng thông bộ nhớ tối đa cho Burst Jobs |
| **Bộ xử lý đồ họa (GPU)** | **NVIDIA GeForce RTX 4050 Laptop GPU** | VRAM 5,920 MB, Driver 32.0.16.1714, D3D11 Feature Level 11.1 |
| **Hệ điều hành** | **Windows 11 IoT Enterprise Subscription LTSC** | 64-bit, OS Build 10.0.26100, tối ưu cho ứng dụng hiệu năng cao |
| **Unity Editor** | **Unity 2022.3.62f3 (96770f904ca7)** | Build Type: Release, Compiler: 192829333, License: Personal |
| **Entities / DOTS Packages** | `com.unity.entities: 1.0.16`, `com.unity.burst: 1.8.18`, `com.unity.collections: 2.1.4`, `com.unity.mathematics: 1.2.6` | Burst AOT Compilation kích hoạt, Native Container safety checks |

---

## 3. Phương pháp Đo đạc & Điều kiện Thử nghiệm

1. **Cấu trúc mạng đường thử nghiệm:** Mạng lưới giao thông bàn cờ đô thị gồm **60 đoạn đường (segments)**, **120 làn đường có hướng (canonical lanes)**, tổng chiều dài mạng lưới >6,000 mét, mặt cắt ngang 2 chiều với các nút giao trực giao.
2. **Giai đoạn khởi động (Warm-up):** Thực hiện 30 chu kỳ mô phỏng trước khi bắt đầu đo đạc nhằm kích hoạt ổn định Burst JIT/AOT code và đưa bộ đệm CPU cache về trạng thái tối ưu.
3. **Cơ chế thu thập dữ liệu (Measurement):**
   - Đo đạc chính xác liên tục trong **200 frames**.
   - Sử dụng `System.Diagnostics.Stopwatch` với độ phân giải nano-giây đo lường thời gian thực thi của hệ thống mô phỏng ECS (`World.Update()`).
   - Theo dõi rác cấp phát bộ nhớ bằng `GC.GetTotalMemory(false)` và bộ đếm thu gom rác thế hệ 0 `GC.CollectionCount(0)` trước và sau 200 frame.
4. **Lưu trữ dữ liệu thô:** Toàn bộ dữ liệu số đo gốc được lưu trữ tại file JSON định dạng chuẩn: [`TestResults/benchmark_results.json`](file:///c:/Users/ducnq/Code/new-project/TestResults/benchmark_results.json).

---

## 4. Bảng Kết quả Đo đạc Chi tiết (Benchmark Data Matrix)

Dưới đây là số liệu đo đạc thực tế trích xuất trực tiếp từ file kết quả kiểm thử:

| Chỉ số hiệu năng (Metrics) | 50 Phương tiện (Baseline) | 100 Phương tiện (Medium Load) | 500 Phương tiện (High Stress) |
|---|---|---|---|
| **Số xe thực tế tham gia mô phỏng** | **50 xe** | **100 xe** | **500 xe** |
| **Số frame đo đạc** | 200 frames | 200 frames | 200 frames |
| **Thời gian Frame trung bình (Mean)** | **0.3758 ms** | **0.3560 ms** | **0.4089 ms** |
| **Thời gian Frame nhỏ nhất (Min)** | 0.1423 ms | 0.1775 ms | 0.1355 ms |
| **Thời gian Frame lớn nhất (Max)** | 0.5849 ms | 0.6234 ms | 0.6128 ms |
| **Phân vị 95% (P95 Frame Time)** | **0.4877 ms** | **0.4534 ms** | **0.5136 ms** |
| **Phân vị 99% (P99 Frame Time)** | 0.5672 ms | 0.5598 ms | 0.5646 ms |
| **Tốc độ khung hình mô phỏng (Sim FPS)** | **2,661.3 FPS** | **2,809.4 FPS** | **2,445.4 FPS** |
| **Thông lượng xử lý (Throughput)** | **133,064.7 xe/s** | **280,938.3 xe/s** | **1,222,698.7 xe/s** |
| **Rác cấp phát mỗi frame (GC Alloc)** | **0.0 KB / frame** | **0.0 KB / frame** | **0.0 KB / frame** |
| **Số lần kích hoạt GC (Gen-0 Collections)** | **0 lần** | **0 lần** | **0 lần** |
| **Tổng bộ nhớ Managed Heap** | 609.8 MB | 609.8 MB | 609.8 MB (không đổi) |
| **Ngân sách khung hình 60 FPS (16.67 ms)** | **2.25%** | **2.14%** | **2.45%** |
| **Đánh giá theo Tiêu chí Nghiệm thu (T-18)** | **PASS** | **PASS** | **PASS** |

---

## 5. Phân tích Chuyên sâu về Kiến trúc & Hiệu năng

### 5.1 Khả năng mở rộng phi tuyến tính (Sub-linear Scaling)
Quan sát thời gian frame trung bình khi số lượng xe tăng từ 50 lên 500 (gấp 10 lần):
- **50 xe:** 0.3758 ms
- **100 xe:** 0.3560 ms
- **500 xe:** 0.4089 ms (chỉ tăng thêm **0.033 ms**, tương đương mức tăng vỏn vẹn **8.8%**)

**Nguyên nhân kỹ thuật:**
1. **Cấu trúc cây phân cấp không gian song song (Parallel Linear BVH):** Hệ thống không dùng phép quét khoảng cách vét cạn $O(N^2)$. Thay vào đó, thuật toán LBVH (Karras 2012) sắp xếp mã Morton 30-bit bằng Bitonic Sort và xây dựng cây nhị phân song song. Độ phức tạp tìm kiếm va chạm phía trước đạt mức $O(N \log N)$.
2. **Khả năng bão hòa đa luồng (Worker Thread Saturation):** Khi số lượng xe đạt 500, các Burst Jobs chia nhỏ gói công việc (Batches) và phân bổ đều cho 16 luồng CPU của chip AMD Ryzen 7 7840H, tối ưu hóa triệt để chi phí đồng bộ luồng (job scheduling overhead).

### 5.2 Loại bỏ hoàn toàn áp lực dọn rác (Zero GC Overhead)
Trong suốt 600 frames đo đạc (200 frames × 3 kịch bản):
- Lượng byte cấp phát mới trên managed heap bằng **0 byte**.
- Không có bất kỳ lần GC Collection nào xảy ra (`gcCountAfter - gcCountBefore = 0`).
- Dữ liệu mạng đường `TrafficGraphBlob` nằm trong bộ nhớ unmanaged C++ native của Unity.
- Dữ liệu trạng thái xe `VehicleData`, vị trí `LocalTransform`, và kết quả cảm biến `HitResult` đều là unmanaged `struct` cài đặt `IComponentData`.

### 5.3 So sánh trực tiếp với mục tiêu dự án (Target vs. Actual)

| Kịch bản kiểm thử | Ngưỡng cam kết (Target Budget) | Thực tế đo được | Mức độ vượt chỉ tiêu |
|---|---|---|---|
| **50 xe (Baseline — T-17)** | < 16.67 ms (Chuẩn 60 FPS) | **0.3758 ms** (2,661 FPS) | **Nhanh gấp 44 lần** so với ngân sách 60 FPS |
| **100 xe (Medium Load)** | < 33.33 ms (Chuẩn 30 FPS) | **0.3560 ms** (2,809 FPS) | **Nhanh gấp 93 lần** so với ngân sách 30 FPS |
| **500 xe (High Stress — T-18)** | < 50.00 ms (Chuẩn 20 FPS) | **0.4089 ms** (2,445 FPS) | **Nhanh gấp 122 lần** so với ngưỡng tối thiểu |

---

## 6. Kiểm thử Ổn định & Chống Rò rỉ Bộ nhớ (Lifecycle Leak Verification — T-16)

Theo tiêu chí **T-16**, hệ thống đã được kiểm tra qua bài test tự động [`T16_Regeneration_TenCycles_ZeroBlobLeak`](file:///c:/Users/ducnq/Code/new-project/UnityProject/Assets/Project/Tests/PlayMode/TrafficSimulationPlayModeTests.cs):
- **Quy trình:** Khởi tạo mô phỏng (`InitializeSimulation`), spawn 15 phương tiện, chạy mô phỏng, sau đó xóa (`ClearSimulation`), lặp lại **10 chu kỳ liên tiếp** trên cùng một scene.
- **Kết quả:**
  - Số lượng entity `VehicleData` sau mỗi lần xóa: **0 entity** (không có entity mồ côi).
  - Trạng thái `TrafficGraphBlob.IsCreated`: Trả về `false` ngay sau khi gọi `ClearSimulation()` nhờ lệnh gọi `_graphBlob.Dispose()`.
  - Bộ nhớ native được giải phóng triệt để, không tích lũy tài nguyên rò rỉ qua các chu kỳ.

---

## 7. Khuyến nghị Kỹ thuật cho Quy mô Lớn (>1,000 phương tiện)

Dựa trên kết quả đo lường, hệ thống hiện tại có thừa năng lực để mở rộng quy mô lớn hơn nữa trong các bản cập nhật sau MVP:
1. **Phân vùng dữ liệu (Spatial Chunking):** Đối với bản đồ quy mô thành phố (>5km), nên chia nhỏ `TrafficGraphBlob` theo từng ô lưới (grid chunk 500m) và chỉ cập nhật BVH cho các chunk nằm trong bán kính quan sát của camera.
2. **Cấp độ chi tiết mô phỏng (Simulation LOD):** Với các phương tiện ở khoảng cách xa (>300m so với camera), có thể giảm tần suất cập nhật cảm biến LBVH từ 50 Hz xuống 10 Hz để tiết kiệm năng lượng tính toán cho các thiết bị di động hoặc máy cấu hình thấp.
