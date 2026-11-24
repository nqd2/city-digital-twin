# ADR-002: Clean-Room Unity Jobs + Burst + NativeArray Traffic Simulation (TM:PE-Inspired)

## 1. Trạng thái (Status)
**ĐÃ DUYỆT (APPROVED)** — Ngày: 2026-11-19

## 2. Bối cảnh (Context)
Bản MVP trước đó của `Project.Runtime.Traffic` (theo `ADR-001`) được port từ donor `maajor/OSMTrafficSim` trên nền `Unity.Entities 1.0.16` với giấy phép **GPL-3.0** (`STATUS.md` ghi nhận blocker bản quyền `D-01` chưa khép lại). Qua kiểm tra thực tế codebase, bản MVP cũ còn tồn tại nhiều hạn chế kiến trúc:
1. **Ràng buộc bản quyền GPL-3.0**: không phù hợp khi cần tích hợp sạch cùng `com.irt.osm2unity` (BSD-3-Clause) và các sản phẩm Digital Twin nội bộ/thương mại.
2. **Thiếu các cơ chế mô phỏng cốt lõi**:
   - Không có rendering/visual cho xe hay đèn tín hiệu (`com.unity.entities.graphics` chưa cài, không có instancing).
   - Xe chỉ đi ngẫu nhiên (random-walk), không có O-D pathfinding và không nhận phản hồi kẹt xe.
   - Xe nhảy cóc (teleport) qua nút giao thay vì chạy dọc đường cong `CanonicalJunction.TurnConnections.CurveGeometry`.
   - Đèn tín hiệu dùng phép chia lấy dư theo `laneIdx` (không đồng bộ các làn cùng nhánh) và kiểm tra sai giá trị enum `TrafficControlType` (`1` thay vì `3`).
   - Không có chuyển làn động (DLS), không kiểm tra chặn ngã tư (blocked junction), không có luật nhường đường / phát hiện xung đột giao lộ.
   - Dùng 3D LBVH cho bài toán đi theo làn gây nhiễu trên đường cong, làn ngược chiều và cầu vượt khác tầng.

## 3. Quyết định kiến trúc (Decisions)

### 3.1 Thay thế hoàn toàn bằng Clean-Room Unity Jobs + Burst + NativeArray (SoA)
- Xóa toàn bộ mã nguồn có nguồn gốc GPL-3.0 (`Blob/`, `BVH/`, `Components/`, `Systems/`, `Utils/`) trong `UnityProject/Assets/Project/Runtime/Traffic/`.
- Gỡ `com.unity.entities` khỏi `Packages/manifest.json` và các `.asmdef` liên quan; giữ nguyên các package hiệu năng cao không dính boilerplate ECS World: `com.unity.burst`, `com.unity.collections`, `com.unity.mathematics`.
- Giữ nguyên **100% hợp đồng dữ liệu đầu vào `RoadNetworkData`** (`Project.Runtime.MapData`) và hệ tọa độ chung từ `ADR-001`.

### 3.2 Áp dụng kiến trúc mô phỏng lấy cảm hứng từ TM:PE (Traffic Manager: President Edition)
Thiết kế mới kế thừa các ý tưởng thuật toán đã được kiểm chứng của TM:PE trên nền Struct-of-Arrays (SoA) + Burst Jobs:
- **Precomputed Lane Routing (`TrafficGraphBuilder` + `TrafficGraphData`)**: tiền tính toán bảng chuyển làn hợp lệ, đường cong Bezier qua nút giao, ma trận xung đột 2D (`ConflictMask`), làn lân cận cùng chiều (`AdjacentLeft`/`AdjacentRight`), và gom nhóm hướng tiếp cận (`ApproachGroup`) cho đèn tín hiệu.
- **Per-Lane Ordered Vehicle Index**: thay LBVH 3D bằng mảng xe sắp xếp theo vị trí dọc từng làn ($O(1)$ tìm xe phía trước có phân biệt sub-lane xe máy, đồng thời phục vụ kiểm tra khoảng trống chống kẹt ngã tư và đếm Flow/Wait cho đèn thích ứng).
- **Budgeted Burst A\* Pathfinding + Traffic Measurement Loop**: tìm đường O-D có trọng số theo tốc độ thực tế đo được (`RelativeMeanSpeed`) + nhiễu phân tán tải deterministic.
- **IDM Car-Following + Junction State Machine**: mô hình bám đuôi mượt (Intelligent Driver Model), kiểm tra đèn Xanh/Vàng/Đỏ (Fixed & Adaptive Flow/Wait), Blocked-Junction check, Priority/Conflict TTC check, và anti-deadlock.
- **Dynamic Lane Selection (DLS)**: nhìn trước 2–4 bước lộ trình, kiểm tra khe hở an toàn kiểu MOBIL để chuyển làn mượt mà khi làn trước kẹt.
- **Đa phương tiện & Hiển thị Single-Mesh GPU Instancing**: 4 loại phương tiện (`Motorbike` có sub-lane nhẹ, `Car`, `Truck`, `Bus`) hiển thị bằng **1 unit-box mesh duy nhất** scale theo kích thước từng loại xe và tô màu qua `Graphics.DrawMeshInstanced` (0 B GC/frame, 1–2 draw calls cho 1.000–2.000 xe).

### 3.3 Khả năng kiểm thử & tích hợp
- `TrafficSimulationEngine` thuần C# (`IDisposable`) chạy độc lập không cần ECS World hay Scene, cho phép chạy toàn bộ EditMode unit tests & benchmarks trực tiếp với deterministic seed.
- `RoadNetworkEditorWindow` tự động gắn `TrafficSimulationManager` + `TrafficSimulationHud` khi sinh bản đồ để bấm Play là chạy ngay trên mọi vùng OSM.

## 4. Hệ quả (Consequences)
- Khép kín hoàn toàn rủi ro bản quyền GPL-3.0 trong `UnityProject/Assets/` (100% clean-room + BSD-3-Clause OSM2Unity).
- Giảm đáng kể độ phức tạp phụ thuộc package (không cần `com.unity.entities`) trong khi vẫn giữ hiệu năng Burst đa nhân cho 500–2.000+ xe.
- Bộ test `SyntheticFixtureTests`, `RealWorldOsmTests`, `TrafficBenchmarkTests`, `TrafficSimulationPlayModeTests` được cập nhật sang API mới và bổ sung `TrafficSimulationCoreTests` kiểm chứng chi tiết từng cơ chế mô phỏng.
