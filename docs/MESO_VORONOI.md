# Điều phối xe theo vùng Voronoi (Meso Voronoi)

Tài liệu sử dụng, kiến trúc tích hợp và cách chạy kiểm thử cho lớp điều phối vùng Voronoi tùy chọn (opt-in). Mặc định toàn bộ scene và `TrafficSimulationManager` không đổi hành vi khi chưa gắn `TrafficMesoHost` hoặc chưa gọi `engine.SetMesoCoordinator(...)`.

## 1. Kiến trúc & ranh giới quyền hạn

```mermaid
flowchart LR
    MGR["TrafficSimulationManager"] -->|OnSimulationInitialized| HOST["TrafficMesoHost (opt-in)"]
    HOST --> VRM["VoronoiRegionMap (VoronoiRegionBuilder)"]
    HOST --> COORD["VoronoiMesoCoordinator"]
    COORD --> FLOW["MesoFlowTracker (vạch dừng + hàng chờ >45m)"]
    HOST -.->|"tùy chọn UseBrainPolicyScope"| ADAPTER["MesoRegionBrainAdapter"]
    ADAPTER --> SNAP["MesoRegionSnapshot (lazy, sealed)"]
    SNAP --> BRAIN["BrainScope (BrainFrameWork verbatim)"]
    COORD -->|"StepRegions 1 lần/bước"| ENG["TrafficSimulationEngine"]
    BHOST["TrafficBrainHost (tùy chọn, độc lập)"] -->|"AttachDecisionProvider"| ENG
```

| Thành phần | Namespace / Đường dẫn | Vai trò |
|---|---|---|
| `VoronoiRegionBuilder`, `VoronoiRegionMap` | `Project.Traffic.Framework.Meso` (`TrafficFramework/Meso/`) | Gộp cụm nút cùng tầng có kết nối; chia làn theo khoảng cách mạng đường vô hướng (trung điểm). |
| `MesoFlowTracker` | `Project.Traffic.Framework.Meso` (`TrafficFramework/Meso/`) | Đếm sự kiện xe qua vạch dừng theo hướng (không dùng `FlowCount`), theo dõi hàng chờ vượt 45 m và độ dốc xu hướng hàng chờ. |
| `VoronoiMesoCoordinator` | `Project.Traffic.Framework.Meso` (`TrafficFramework/Meso/`) | Giữ đúng 1 vùng sở hữu mỗi xe, bàn giao cam kết liên vùng, giãn nhịp làn rẽ riêng, tách hoãn vì an toàn và từ chối hợp tác. |
| `MesoQueries`, `MesoRegionSnapshot`, `MesoRegionBrainAdapter` | `Project.Runtime.Traffic.BrainAdapter.Meso` (`TrafficBrainAdapter/Meso/`) | Cầu nối chỉ-đọc tới `BrainFrameWork` verbatim (không sửa `ThirdParty/BrainFramework/`). |
| `TrafficMesoHost` | `Project.Runtime.Traffic.BrainAdapter.Meso` (`TrafficBrainAdapter/Meso/`) | Component Unity opt-in gắn `VoronoiMesoCoordinator` và dữ liệu vùng trực tiếp cho `BrainScope` vào vòng đời `TrafficSimulationManager`. |
| `PairedExperimentRunner` | `Project.Traffic.Framework.Meso` (`TrafficFramework/Meso/`) | Bộ chạy thử nghiệm ghép cặp A/B (lịch xe cố định, hàng chờ ngoài biên, cắt mốc và drain). |

**Ranh giới thiết kế:**
- Controller vùng và Brain chỉ đọc trạng thái giao thông / đèn và đề xuất mục tiêu (`PrepareLaneLeft/Right`, `YieldForMergeGap`, `PaceApproach`, `ClearJunction`).
- Không thay đổi tuyến đường, không ghi đè tín hiệu đèn, không hạ chuẩn an toàn vi mô.
- Không có phụ thuộc ngược từ `Project.Traffic.Framework` sang `Project.Runtime.MapData` hay `BrainFramework`.

## 2. Cách sử dụng

### A. Gắn nhanh qua `TrafficMesoHost` (Unity Inspector)
1. Thêm component `TrafficMesoHost` lên cùng GameObject với `TrafficSimulationManager` (hoặc kéo tham chiếu vào trường `SimulationManager`).
2. Giữ `AutoBindOnEnable = true`. Component sẽ tự gắn khi engine đã khởi tạo và tự dựng lại `VoronoiRegionMap` + `VoronoiMesoCoordinator` mỗi khi `TrafficSimulationManager.InitializeSimulation(...)` chạy lại.
3. **Giãn nhịp làn rẽ riêng (`EnableExperimentalFlowPacing`) mặc định TẮT (`false`)** ở cấp host để an toàn (xem mục 3). Chỉ bật checkbox `EnableExperimentalFlowPacing` trong Inspector hoặc gọi `host.SetExperimentalFlowPacing(true)` khi muốn thử nghiệm.
4. Mặc định `UseBrainPolicyScope = false` (chạy chính sách rule-based gốc, không yêu cầu `BrainRuntime`).
5. Khi muốn dùng Brain tùy chỉnh:
   - Bật `UseBrainPolicyScope = true` và gán `BrainRuntime` chứa scope `MesoRegionScope` (ID mặc định: `traffic.meso.region_policy`, kiểu `BrainContext -> MesoRegionPolicyOutput`).
   - Dữ liệu vùng trực tiếp (`MovementFlowStats`, `QueueTrend`, `ActiveCommitments`, `IncomingRequests`, `PolicyInput`, `SignalState`) được cấp lười qua `CoordinatorRegionObservationProvider` + `MesoRegionSnapshot` và tự động `Seal()` sau mỗi bước.
6. `TrafficMesoHost` hoạt động độc lập với `TrafficBrainHost` (không đụng tới `AttachedDecisionProvider` hay `ColorVehiclesByBrain`).

### B. Gắn trực tiếp bằng code (C#)

```csharp
var regionMap = VoronoiRegionBuilder.Build(engine.Graph, VoronoiBuilderOptions.Default);
var coordinator = new VoronoiMesoCoordinator(engine.Graph, regionMap);

// Tùy chọn: gắn BrainScope cho từng vùng hoặc mặc định
var adapter = new MesoRegionBrainAdapter(defaultScope: myScope);
coordinator.SetDefaultRegionPolicy(adapter);

engine.SetMesoCoordinator(coordinator);
// ...
engine.ClearMesoCoordinator();
```

### C. So sánh ghép cặp A/B

Dùng `PairedExperimentRunner.RunPaired(...)` trên `TwoJunctionCorridorBuilder` (hỗ trợ cả `DedicatedLeftTurnBay` và `SharedThroughLeftLane`) với cùng danh sách `ScheduledTripSpec`, cùng hạt giống và đèn cố định để đo:
- Mức giảm tổng thời gian chậm (yêu cầu đạt: >= 5%).
- Biến động P95 từng hướng (giới hạn: tối đa `max(2s, 5% P95 gốc)`).
- Số xe chưa thoát tại thời điểm chốt (tách ngoài biên vs trong mạng) và báo riêng mọi chuyến chưa hoàn tất sau thời gian drain.

## 3. Lưu ý kỹ thuật & giới hạn

- **Trạng thái triển khai — chưa rollout giãn nhịp (Flow Pacing = EXPERIMENTAL):**
  - Ở cấp host Unity (`TrafficMesoHost`), `EnableExperimentalFlowPacing` mặc định **TẮT (`false`)** để an toàn.
  - Ở cấp thư viện (`MesoCoordinatorOptions.Default`), `EnableFlowPacing` vẫn giữ `true` để tương thích API và các bài đo trực tiếp.
  - Để bật thử nghiệm trên `TrafficMesoHost`: đánh dấu checkbox `EnableExperimentalFlowPacing` trong Inspector hoặc gọi `host.SetExperimentalFlowPacing(true)` (tắt lại bằng `host.SetExperimentalFlowPacing(false)` mà không tháo coordinator).
- **Không sửa `ThirdParty/BrainFramework/`:** `SafeBrainScopeRunner.StepSnapshotSafe` chỉ tự `Seal()` `TrafficWorldSnapshot`, vì vậy `MesoRegionBrainAdapter` luôn gọi `snapshot.Seal()` trong khối `finally` riêng.
- **Giảm boxing:** `MesoRegionSnapshot` dùng trường kiểu tĩnh và bitmask đếm truy vấn; query tham chiếu không box, query struct chỉ box tối đa 1 lần ở lần đọc đầu tiên (dùng `ReadQueueTrend()`, `ReadPolicyInput()`, `ReadSignalState()` để không box khi giữ trực tiếp `MesoRegionSnapshot`).
- **Dọn override khi tháo hoặc tắt giữa bước:** `TrafficSimulationEngine` giữ cache override riêng theo `(TripId, VehicleControlOverride)` cho `ITrafficDecisionProvider` chạy lệch nhịp và dùng cờ `_mesoAppliedLastStep` để tự xóa override meso cũ ngay khi gọi `ClearMesoCoordinator()` hoặc đặt `IsEnabled = false` mà không ghi đè provider đang gắn.
- **Khởi tạo lại bản đồ:** `TrafficSimulationManager.ClearSimulation()` hủy engine cũ mà không phát event riêng; `TrafficMesoHost.UnbindFromSimulation()` luôn kiểm tra `_boundEngine.IsInitialized` và `ReferenceEquals(_boundEngine.MesoCoordinator, Coordinator)` trước khi gọi `ClearMesoCoordinator()`.
- **Ngưỡng bypass nút bị chặn:** `VehicleMicroSimJob` giữ nguyên cơ chế `BlockTimer < blockBypassLimit` cho công bằng baseline; không giả định nút bị chặn luôn giữ xe vô hạn.
- **Quy ước không gian đường:** Với dữ liệu OSM một chiều, phân vùng luôn chạy Dijkstra vô hướng trên độ dài làn để bảo đảm trung điểm 100 m trên đoạn A -> B dài 200 m.

## 4. Kết quả kiểm thử cuối cùng (Unity 2022.3.62f3)

- **EditMode** ([meso-final-EditMode.xml](../TestResults/meso-final-EditMode.xml), [meso-final-EditMode.log](../TestResults/meso-final-EditMode.log)): **104/107 PASS, 1 FAIL, 2 SKIPPED**
  - Đạt toàn bộ chức năng & hồi quy: `TrafficMesoHostTests` (7/7), `MesoMergeIntegrationTests` (3/3), `MesoExperimentAccountingTests` (2/2), `NguyenTraiMesoTests` (5/5), các bài chức năng `VoronoiMesoTests` (8/8) và toàn bộ test hiện hữu (kể cả 12 bài OSM fixture).
  - Bỏ qua (2, live network có sẵn): `RealWorldOsmTests.Live_Auto_FallsBackWhenOverpassUnavailable`, `RealWorldOsmTests.Live_OsmApi_FetchesAndParses`.
  - Không đạt (1 — **cổng hiệu năng #15, không nới ngưỡng**): `VoronoiMesoTests.PairedABExperiment_TwoJunctionCorridor_DedicatedBay_MultiSeed`.
- **PlayMode** ([meso-final-PlayMode.xml](../TestResults/meso-final-PlayMode.xml), [meso-final-PlayMode.log](../TestResults/meso-final-PlayMode.log)): **10/10 PASS, 0 FAIL, 0 SKIPPED**.
- **Cổng A/B hành lang 2 nút (`DedicatedBay(200m)`, đèn cố định, 3 seed):** trung bình `Base = 6699.09s`, `Treat = 6972.26s`, giảm **`-4.08%`** (yêu cầu `>= +5.00%`) -> **FAIL (chưa rollout; giữ mặc định tắt ở `TrafficMesoHost`)**.
  - Seed 101: `6704.94s -> 7042.64s` (`-5.04%`, cutoff B/T `73/75`, `WestLeft` P95 `+12.67s`).
  - Seed 202: `5462.38s -> 5936.38s` (`-8.68%`, cutoff B/T `72/73`, mọi P95 đạt).
  - Seed 303: `7929.96s -> 7937.76s` (`-0.10%`, cutoff B/T `76/76`, mọi P95 đạt).
- **Nguyễn Trãi 400m (`NguyenTraiMesoTests`):**
  - Bao phủ vùng: `135` vùng (`850/860` làn xe = `98.8%`), `416` làn tách trung điểm, `4` làn trên cao tách biệt.
  - Ghép cặp khói (cố định & thích ứng, seed `20261224`): `Base = 48.48s`, `Treat = 48.48s` (`0.00%`, `pacingIssued = 70`, `pacingSuppressedShared = 1743`) -> **INCONCLUSIVE** do vấn đề tuyến/cửa sổ có sẵn (cả B và T giống nhau): `NT_Route_4(48->505)` có 2 xe máy rẽ thoát ở làn cùng đoạn (`506`/`504`, `SAME_SEG_EXIT`), và `NT_Route_0(22->44)` có `ff = 130.2s > 130.0s` cửa sổ smoke.

## 5. Chạy kiểm thử (Unity batchmode)

Môi trường chuẩn: Unity `2022.3.62f3`.

```powershell
# Toàn bộ EditMode (hoặc lọc riêng VoronoiMesoTests / NguyenTraiMesoTests)
& "C:\Program Files\Unity\Hub\Editor\2022.3.62f3\Editor\Unity.exe" `
  -batchmode -nographics -quit `
  -projectPath "C:\Users\ducnq\Code\new-project\UnityProject" `
  -runTests -testPlatform EditMode `
  -testResults "C:\Users\ducnq\Code\new-project\TestResults\meso-EditMode.xml" `
  -logFile "C:\Users\ducnq\Code\new-project\TestResults\meso-EditMode.log"

# Hoặc qua wrapper script có sẵn của repo:
.\scripts\run-tests.ps1 -TestPlatform EditMode -UnityPath "C:\Program Files\Unity\Hub\Editor\2022.3.62f3\Editor\Unity.exe"
```

Nếu Unity Editor đang mở cùng `UnityProject` (giữ khóa `Temp/UnityLockfile`), cần đóng Editor trước hoặc chạy trên bản sao cô lập (chỉ chép `Assets`, `Packages`, `ProjectSettings`; không chép `Library`, `Temp`, lockfile).
