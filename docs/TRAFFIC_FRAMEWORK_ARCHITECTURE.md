# Kiến trúc Khung Mô phỏng Giao thông Tách lớp & Tích hợp BrainFramework

> **Trạng thái**: Chuẩn kiến trúc triển khai (Unity 2022.3 LTS — `2022.3.62f3`, C# 9)  
> **Phạm vi**: Tách biệt hoàn toàn (Zero-Coupling) giữa Bản đồ OSM (`MapData`), Lõi Mô phỏng Giao thông Burst (`Project.Traffic.Framework`), Trình bày/Adapter (`Project.Runtime.Traffic`), và Khung AI `BrainFramework` (`NgoThao0111/BrainSelector@f90b73c`).

---

## 1. Tổng quan & Kiến trúc Zero-Coupling (Layer 0 → Layer 4)

Hệ thống được tổ chức thành các tầng có ranh giới biên dịch cứng bằng Unity Assembly Definitions (`.asmdef`). Nguyên tắc cốt lõi:

1. **Lõi giao thông (`Project.Traffic.Framework`) hoàn toàn độc lập (Standalone)**: không tham chiếu `Project.Runtime.MapData`, `OSM2Unity`, `BrainFramework`, hay `UnityEngine.UI`. Có thể mang sang bất kỳ dự án Unity nào khác chỉ với 3 package nền (`Unity.Burst`, `Unity.Collections`, `Unity.Mathematics`).
2. **Đường dẫn nóng 0 B GC/frame mặc định**: khi không gắn `ITrafficDecisionProvider`, `TrafficSimulationEngine` chạy thuần 5 giai đoạn Burst Jobs gốc với 0 byte cấp phát rác mỗi frame.
3. **Đảo ngược phụ thuộc tại Stage 2.5**: AI/BrainFramework không chọc trực tiếp vào `NativeArray` của Burst; thay vào đó, `TrafficSimulationEngine` gọi hook `ITrafficDecisionProvider` ở giữa Stage 2 và Stage 3, cung cấp góc nhìn chỉ-đọc `ITrafficObservationProvider` và nhận về struct blittable `VehicleControlOverride` để Burst thực thi an toàn.
4. **Giữ nguyên bản 100% `BrainFramework`**: thư mục `UnityProject/Assets/ThirdParty/BrainFramework/` pin nguyên văn commit `f90b73c` để đồng bộ ngược/xuôi sạch sẽ với upstream; mọi lớp mở rộng và khắc phục lỗi nằm gọn tại tầng Bridge (`Layer 4`).

### 1.1 Sơ đồ Kiến trúc Tổng thể (Mermaid Flowchart)

```mermaid
flowchart TB
    subgraph L0["Layer 0: Map Generation (Project.Runtime.MapData / OSM2Unity)"]
        OSM["OSM2Unity & OverpassClient"]
        RND["RoadNetworkData (Canonical Segments, Lanes, Junctions, Restrictions)"]
        RNA["RoadNetworkAsset / DemoRoadNetwork.asset"]
        OSM --> RND --> RNA
    end

    subgraph L1["Layer 1: Standalone Traffic Framework (Project.Traffic.Framework)"]
        direction TB
        MAP_IF["ITrafficMapSource & TrafficMapDescriptor"]
        MAP_BLD["TrafficMapBuilder (Pure C# Fluent Builder)"]
        ENGINE["TrafficSimulationEngine (Burst 5-Stage Pipeline + Stage 2.5 Hook)"]
        OBS_DTO["6 Observation DTOs (Ego, Lane, Leader, Junction, Route, Neighbors)"]
        CMD_DTO["3 Command DTOs -> VehicleControlOverride (Blittable)"]
        OBS_IF["ITrafficObservationProvider (TrafficWorldObservationProvider)"]
        DEC_IF["ITrafficDecisionProvider & TrafficDecisionOptions"]

        MAP_BLD --> MAP_IF
        MAP_IF --> ENGINE
        ENGINE --> OBS_IF
        OBS_IF --> OBS_DTO
        ENGINE -. "Stage 2.5 Hook" .-> DEC_IF
        DEC_IF --> CMD_DTO
        CMD_DTO --> ENGINE
    end

    subgraph L2["Layer 2: OSM Map Adapter & Presentation (Project.Runtime.Traffic)"]
        OSM_ADP["OsmRoadNetworkMapAdapter (implements ITrafficMapSource)"]
        MGR["TrafficSimulationManager (MonoBehaviour Host)"]
        VIS["TrafficVisualRenderer (Single-Mesh GPU Instancing)"]
        HUD["TrafficSimulationHud & TrafficDebugOverlay"]
        VIEW["MinecraftViewerController"]

        OSM_ADP --> MGR
        MGR --> VIS
        MGR --> HUD
        MGR --> VIEW
    end

    subgraph L3["Layer 3: Pinned Verbatim BrainFramework (ThirdParty/BrainFramework)"]
        BF_CORE["NgoThao0111/BrainSelector@f90b73c (100% Verbatim)"]
        BF_TYPES["IWorldSnapshot, WorldQuery, BrainContext, BrainScope, BrainRuntime, BrainReport"]
        BF_ED["Editor/BrainRuntimeEditor (Inspector UI)"]
        BF_CORE --- BF_TYPES
        BF_CORE --- BF_ED
    end

    subgraph L4["Layer 4: Brain Adapter Bridge (Project.Runtime.Traffic.BrainAdapter)"]
        QRY["TrafficQueries (6 Static WorldQuery Keys)"]
        SNAP["TrafficWorldSnapshot (Lazy Cached + Sealable IWorldSnapshot)"]
        SCOPES["3 ConfiguredBrainScopes (TrafficLongitudinalScope, TrafficLateralScope, TrafficRoutingScope)"]
        IMP["Improvements/ (SafeBrainScopeRunner, BrainRuntimeExtensions, KnowledgeVersionBridge, HysteresisBrainSelectorBase, BrainDecisionTelemetry)"]
        HOST["TrafficBrainHost & BrainFrameworkDecisionProvider (ITrafficDecisionProvider)"]
        SAMPLES["Samples/ (SampleLongitudinalBrains, SampleLateralBrains, SampleRoutingBrains, SampleTrafficBrainPresets)"]

        HOST --> SNAP
        SNAP --> QRY
        HOST --> IMP
        IMP --> SCOPES
        SAMPLES --> SCOPES
    end

    RNA --> OSM_ADP
    OSM_ADP --> MAP_IF
    MGR --> ENGINE
    HOST --> DEC_IF
    SNAP --> OBS_IF
    SNAP -. "implements" .-> BF_TYPES
    SCOPES --> BF_TYPES
    IMP --> BF_TYPES
```

### 1.2 Ma trận Ranh giới Assembly (`.asmdef` Dependency Matrix)

| Layer | Assembly Name | Thư mục gốc | Tham chiếu cho phép (`references`) | Bị cấm tham chiếu |
| :--- | :--- | :--- | :--- | :--- |
| **Layer 0** | `Project.Runtime.MapData` | `Assets/Project/Runtime/MapData/` | *(chỉ UnityEngine)* | `TrafficFramework`, `Traffic`, `BrainFramework`, `BrainAdapter` |
| **Layer 1** | `Project.Traffic.Framework` | `Assets/Project/Runtime/TrafficFramework/` | `Unity.Burst`, `Unity.Collections`, `Unity.Mathematics` | `Project.Runtime.MapData`, `BrainFramework`, `UnityEngine.UI` |
| **Layer 2** | `Project.Runtime.Traffic` | `Assets/Project/Runtime/Traffic/` | `Project.Traffic.Framework`, `Project.Runtime.MapData`, `Unity.Burst`, `Unity.Collections`, `Unity.Mathematics`, `UnityEngine.UI` | `BrainFramework`, `BrainAdapter` |
| **Layer 3** | `BrainFramework` (+ `.Editor`) | `Assets/ThirdParty/BrainFramework/` | `[]` (Editor chỉ tham chiếu `BrainFramework`) | Mọi assembly của `Project.*` |
| **Layer 4** | `Project.Runtime.Traffic.BrainAdapter` | `Assets/Project/Runtime/TrafficBrainAdapter/` | `Project.Traffic.Framework`, `BrainFramework`, `Project.Runtime.Traffic` | `Project.Runtime.MapData` *(không cần biết OSM)* |

### 1.3 Luồng thực thi 1 bước mô phỏng (`TrafficSimulationEngine.Step`)

```mermaid
sequenceDiagram
    participant Mgr as TrafficSimulationManager
    participant Eng as TrafficSimulationEngine
    participant Jobs as Burst Jobs (Stages 1-4)
    participant Host as TrafficBrainHost (Stage 2.5)
    participant Snap as TrafficWorldSnapshot (Lazy)
    participant BF as BrainFramework (3 Scopes)

    Mgr->>Eng: Step(fixedDt)
    Eng->>Jobs: Stage 1 BuildLaneOccupancyJob + Stage 2 UpdateTrafficLightsJob
    alt DecisionProvider == null (Pure Burst Mode)
        Eng->>Jobs: Stage 3 DynamicLaneSelectionJob + Stage 4 VehicleMicroSimJob (0 B GC)
        Jobs-->>Eng: deps.Complete()
    else DecisionProvider != null (Hybrid AI Mode)
        Jobs-->>Eng: Complete Stages 1-2
        loop Active controlled vehicles (respecting DecisionIntervalSec & Staggering)
            Eng->>Host: EvaluateVehicle(vehicleId, ObservationProvider)
            Host->>Snap: Bind(vehicleId, ObservationProvider, snapshotId)
            Host->>BF: StepSnapshot(traffic.longitudinal / lateral / routing)
            BF->>Snap: context.Read(TrafficQueries.*) [Lazy + Cached]
            Snap-->>BF: Immutable readonly struct Observation DTO
            BF-->>Host: BrainReport<Command> (with SelectorReads & BrainReads)
            Host-->>Eng: VehicleDecisionSet -> VehicleControlOverride (blittable)
        end
        Eng->>Jobs: Stage 3 DynamicLaneSelectionJob (honors Lateral override or falls back to DLS)
        Eng->>Jobs: Stage 4 VehicleMicroSimJob (honors Longitudinal & Routing override or falls back to IDM/TM:PE)
        Jobs-->>Eng: deps.Complete()
        Eng->>Host: OnStepCompleted(stepIndex, simTimeSec)
    end
    Eng->>Eng: Stage 5 O-D Trip Lifecycle & Budgeted Burst A* Pathfinding
```

---

## 2. Đặc tả 6 `TrafficQueries` và các Observation DTO (`readonly struct`)

Trong `Project.Runtime.Traffic.BrainAdapter`, toàn bộ thế giới giao thông được truy cập qua **6 nhóm truy vấn tĩnh** định nghĩa trong `TrafficQueries`. `TrafficWorldSnapshot` hiện thực cơ chế **lazy evaluation + per-step caching**: dữ liệu từ `TrafficWorldObservationProvider` chỉ được tính toán khi Selector hoặc Brain thực sự gọi `context.Read(query)`, và được cache lại nếu cả Selector và Brain cùng đọc một query trong cùng bước.

### 2.1 Tổng quan 6 `TrafficQueries`

| Static Field (`TrafficQueries.*`) | Query ID (`WorldQuery.Id`) | Kiểu trả về (`T`) | Chi phí & Chiến lược Lazy |
| :--- | :--- | :--- | :--- |
| `TrafficQueries.Ego` | `traffic.ego` | `EgoObservation` | $O(1)$ đọc trực tiếp mảng SoA (`Kinematics`, `Behavior`, `Types`) |
| `TrafficQueries.Lane` | `traffic.lane` | `LaneObservation` | $O(1)$ tra cứu `LaneData`, `LaneStats` và 2 làn kề trái/phải |
| `TrafficQueries.Leader` | `traffic.leader` | `LeaderObservation` | $O(k_{\text{lane}})$ tìm xe gần nhất cùng sub-lane hoặc ngay sau nút giao |
| `TrafficQueries.Junction` | `traffic.junction` | `JunctionObservation` | $O(1)$ tra cứu nút giao phía trước, màu đèn theo `ApproachGroup`, xung đột ưu tiên |
| `TrafficQueries.Route` | `traffic.route` | `RouteObservation` | $O(\text{deg})$ lấy bước lộ trình hiện tại, điểm nhìn trước và danh sách nhánh chuyển hợp lệ |
| `TrafficQueries.Neighbors` | `traffic.neighbors` | `IReadOnlyList<NeighborObservation>` | $O(k_{\text{local}})$ quét cục bộ (làn hiện tại, làn kề, làn kế tiếp, vùng nút giao trong bán kính `25m`) — chỉ chạy khi Brain cần |

### 2.2 Chi tiết các trường của 6 Observation DTO (`Project.Traffic.Framework`)

#### 1) `EgoObservation` (`traffic.ego`)

| Field | Kiểu C# | Ý nghĩa & Đơn vị |
| :--- | :--- | :--- |
| `VehicleId` | `int` | Chỉ số slot định danh xe đang hoạt động trong `TrafficSimulationState` |
| `TripId` | `uint` | Mã chuyến đi đơn điệu (tăng mỗi lần spawn/recycle slot, dùng phát hiện đổi xe) |
| `VehicleType` | `VehicleType` | Phân loại xe (`Motorbike`, `Car`, `Truck`, `Bus`) |
| `Position` | `Vector3` | Tọa độ thế giới cục bộ (m, `+X` Đông, `+Y` Cao, `+Z` Bắc) |
| `Forward` | `Vector3` | Vector hướng đơn vị của đầu xe |
| `Velocity` | `Vector3` | Vector vận tốc hiện tại (`Forward * Speed`, m/s) |
| `Speed` | `float` | Vận tốc dọc hiện tại (m/s) |
| `Acceleration` | `float` | Gia tốc bước trước (m/s²) |
| `Length` | `float` | Chiều dài vật lý theo `VehicleSpec` & `TrafficProfile` (m) |
| `Width` | `float` | Chiều rộng vật lý (m) |
| `Radius` | `float` | Bán kính bao xấp xỉ dùng cho né va chạm cục bộ (m) |
| `MaxSpeedMps` | `float` | Vận tốc tối đa vật lý của loại xe (m/s) |
| `DesiredSpeedMps` | `float` | Vận tốc mong muốn sau khi áp `SpeedLimit`, `GlobalMaxSpeedMps` và `SpeedPreference` (m/s) |
| `LateralOffset` | `float` | Độ lệch ngang hiện tại so với tim làn (m, dương về bên phải) |
| `SubLaneIndex` | `byte` | Chỉ số tiểu làn hiện tại (`0` trái, `1` giữa, `2` phải — dùng cho xe máy) |
| `TransitState` | `VehicleTransitState` | Trạng thái giao lộ (`Cruising`, `ApproachingJunction`, `WaitingSignal`, `WaitingPriority`, `BlockedJunction`, `TraversingJunction`) |
| `WaitTimer` | `float` | Thời gian chờ liên tục gần như đứng yên (s) |
| `BlockTimer` | `float` | Thời gian bị kẹt liên tục dùng cho anti-deadlock (s) |

#### 2) `LaneObservation` & `AdjacentLaneSummary` (`traffic.lane`)

| Field (`LaneObservation`) | Kiểu C# | Ý nghĩa & Đơn vị |
| :--- | :--- | :--- |
| `LaneIndex` | `int` | Chỉ số làn hiện tại trong `TrafficGraphData.Lanes` |
| `SegmentIndex` | `int` | Chỉ số đoạn đường cha |
| `Length` | `float` | Chiều dài tim làn (m) |
| `Width` | `float` | Bề rộng làn (m) |
| `SpeedLimitMps` | `float` | Tốc độ giới hạn của làn (m/s) |
| `DistanceAlongLane` | `float` | Quãng đường xe đã đi tính từ đầu làn (m) |
| `RemainingDistance` | `float` | Khoảng cách còn lại tới vạch dừng cuối làn (m) |
| `SubLaneCount` | `int` | Số tiểu làn khả dụng (`3` nếu $\ge 3.20\text{m}$, `2` nếu $\ge 2.40\text{m}$, ngược lại `1`) |
| `AllowsRightFiltering` | `bool` | Cho phép xe máy luồn lách sát lề phải cạnh ô tô (`Width >= 3.35f`) |
| `RelativeMeanSpeed` | `float` | Tốc độ trung bình tương đối EMA trong `[0..1]` (`1` = thông thoáng, `0` = tắc) |
| `VehicleCount` | `int` | Số xe hiện đang lưu thông trên làn |
| `HasLeftLane` | `bool` | Có làn cùng chiều kề bên trái hợp lệ hay không |
| `HasRightLane` | `bool` | Có làn cùng chiều kề bên phải hợp lệ hay không |
| `LeftLane` | `AdjacentLaneSummary` | Tóm tắt làn kề trái (`LaneIndex`, `Width`, `SpeedLimitMps`, `RelativeMeanSpeed`, `VehicleCount`, `TailClearance`) |
| `RightLane` | `AdjacentLaneSummary` | Tóm tắt làn kề phải (cùng cấu trúc `AdjacentLaneSummary`) |

#### 3) `LeaderObservation` (`traffic.leader`)

| Field | Kiểu C# | Ý nghĩa & Đơn vị |
| :--- | :--- | :--- |
| `HasLeader` | `bool` | Có phát hiện xe phía trước cản trực tiếp theo mặt nạ tiểu làn hay không |
| `GapMeters` | `float` | Khoảng cách sạch đầu-tới-đuôi (bumper-to-bumper) đến xe phía trước (m) |
| `LeaderSpeedMps` | `float` | Vận tốc hiện tại của xe phía trước (m/s) |
| `IsSameLane` | `bool` | `true` nếu xe phía trước nằm trên cùng làn hiện tại |
| `IsAheadAcrossJunction` | `bool` | `true` nếu xe phía trước nằm trên làn đích ngay sau nút giao |
| `LeaderVehicleId` | `int` | Slot ID của xe phía trước (`-1` nếu `HasLeader == false`) |

#### 4) `JunctionObservation` (`traffic.junction`)

| Field | Kiểu C# | Ý nghĩa & Đơn vị |
| :--- | :--- | :--- |
| `HasUpcomingJunction` | `bool` | Có nút giao phía trước ở cuối làn hiện tại hay không |
| `JunctionIndex` | `int` | Chỉ số nút giao trong `TrafficGraphData.Junctions` (`-1` nếu không có) |
| `DistanceToStopLine` | `float` | Khoảng cách từ đầu xe tới vạch dừng nút giao (m) |
| `ControlKind` | `TrafficControlKind` | Kiểu điều khiển (`None`, `TrafficSignal`, `Yield`, `Stop`, `Roundabout`) |
| `SignalColor` | `SignalColor` | Màu đèn hiện tại cho nhánh tiếp cận của xe (`Green`, `Yellow`, `Red`, `AllRed`) |
| `PhaseElapsed` | `float` | Thời gian đã trôi qua của pha đèn hiện tại (s) |
| `IsRedOrYellow` | `bool` | Cờ tiện ích cho biết tín hiệu đang yêu cầu dừng/giảm tốc |
| `TurnKind` | `TurnKind` | Hướng rẽ dự kiến qua nút giao (`Straight`, `Right`, `Left`, `UTurn`) |
| `PriorityRank` | `byte` | Bậc ưu tiên (`3` vòng xuyến, `2` đường chính/đi thẳng, `1` rẽ, `0` nhường/dừng) |
| `IsTargetLaneBlocked` | `bool` | Làn thoát sau nút giao có bị đầy (`TailClearance` không đủ chứa xe) hay không |
| `HasHigherPriorityConflict` | `bool` | Có xe xung đột theo `ConflictMask` có `PriorityRank` cao hơn đang cắt mặt hay không |

#### 5) `RouteObservation` & `TransitionOption` (`traffic.route`)

| Field (`RouteObservation`) | Kiểu C# | Ý nghĩa & Đơn vị |
| :--- | :--- | :--- |
| `CurrentStep` | `int` | Bước hiện tại trên mảng lộ trình A* |
| `RouteLength` | `int` | Tổng số làn trong lộ trình hiện tại |
| `DestinationLaneIndex` | `int` | Làn đích cuối chuyến đi |
| `DestinationPosition` | `Vector3` | Tọa độ điểm đích cuối lộ trình (m) |
| `LookaheadWaypoint` | `Vector3` | Điểm dẫn hướng nhìn trước trên làn/nhánh chuyển kế tiếp (m) |
| `PlannedTransitionIndex` | `int` | Chỉ số nhánh chuyển `LaneTransition` hiện đang dự kiến đi qua (`-1` nếu hết đường) |
| `NextLaneIndex` | `int` | Chỉ số làn kế tiếp theo lộ trình (`-1` nếu làn hiện tại là đích) |
| `AvailableTransitions` | `IReadOnlyList<TransitionOption>` | Danh sách các nhánh chuyển hợp lệ từ cuối làn hiện tại |

Mỗi phần tử `TransitionOption` gồm: `TransitionIndex` (`int`), `ToLaneIndex` (`int`), `TurnKind` (`TurnKind`), `PriorityRank` (`byte`), `TargetLaneRelativeSpeed` (`float`), `TargetLaneTailClearance` (`float`), `TargetLaneVehicleCount` (`int`).

#### 6) `NeighborObservation` (`traffic.neighbors`)

| Field | Kiểu C# | Ý nghĩa & Đơn vị |
| :--- | :--- | :--- |
| `VehicleId` | `int` | Slot ID của xe lân cận |
| `VehicleType` | `VehicleType` | Phân loại xe lân cận |
| `Position` | `Vector3` | Tọa độ thế giới cục bộ (m) |
| `Velocity` | `Vector3` | Vector vận tốc (m/s) |
| `Speed` | `float` | Độ lớn vận tốc (m/s) |
| `Radius` | `float` | Bán kính bao vật lý (m) |
| `RelativeOffset` | `Vector3` | Vector lệch tương đối trong hệ trục của xe Ego (`x`: phải/trái, `z`: trước/sau) |
| `LaneIndex` | `int` | Làn xe lân cận đang đứng |
| `IsSameLane` | `bool` | Có cùng làn với Ego hay không |
| `IsOncoming` | `bool` | Có đang đi ngược chiều với hướng `Forward` của Ego hay không |

---

## 3. Đặc tả 3 Scopes & 3 Command DTOs (Partial Override)

Mỗi phương tiện được điều phối bởi tối đa **3 `BrainScope` trực giao**. Từng scope có thể được đăng ký độc lập — nếu một scope không tồn tại trên `BrainRuntime`, hoặc selector của scope đó trả về `null`, hoặc brain trả về lệnh `.Default`, cờ bit tương ứng trong `VehicleControlOverride.OverrideFlags` sẽ bằng `0` và **Burst Engine tự động chạy thuật toán gốc cho riêng trục đó**.

| Scope ID | Configured Scope Class (Inspector) | Output Command DTO | Override Flag (Bit) | Stage tiêu thụ trong Burst | Hành vi khi không Override |
| :--- | :--- | :--- | :--- | :--- | :--- |
| `traffic.longitudinal` | `TrafficLongitudinalScope` (`ConfiguredBrainScope<BrainContext, LongitudinalCommand>`) | `LongitudinalCommand` | `1 << 0` (`1`) | Stage 4 — `VehicleMicroSimJob` | Chạy nguyên bản Burst **IDM Car-Following + TM:PE Signal/Priority/Blocked-Junction** |
| `traffic.lateral` | `TrafficLateralScope` (`ConfiguredBrainScope<BrainContext, LateralCommand>`) | `LateralCommand` | `1 << 1` (`2`) | Stage 3 — `DynamicLaneSelectionJob` | Chạy nguyên bản Burst **DLS Lookahead 2–4 bước + MOBIL gap check** |
| `traffic.routing` | `TrafficRoutingScope` (`ConfiguredBrainScope<BrainContext, RoutingCommand>`) | `RoutingCommand` | `1 << 2` (`4`) | Stage 4 — `VehicleMicroSimJob` | Đi theo `PlannedTransitionIndex` từ **Burst A* Pathfinding** |

### 3.1 Chi tiết Command DTO & Factory Methods

| Command DTO | Enum & Trường chính | Static Factory Methods | Ràng buộc an toàn phía Burst |
| :--- | :--- | :--- | :--- |
| `LongitudinalCommand` | `LongitudinalControlMode` (`UseDefault=0`, `TargetSpeed=1`, `Acceleration=2`, `Stop=3`), `JunctionControlIntent` (`RespectRules=0`, `ForceYield=1`, `ForceProceed=2`), `TargetSpeedMps`, `AccelerationMps2` | `.Default`, `.Cruise(targetSpeedMps, junctionIntent)`, `.Accelerate(accelMps2, junctionIntent)`, `.Stop(junctionIntent)` | Gia tốc luôn bị kẹp trong `[-spec.MaxBraking, spec.MaxAcceleration]`, tốc độ không vượt `speedCap`, `RespectRules` vẫn giữ nguyên luật đèn/nhường đường |
| `LateralCommand` | `LateralControlIntent` (`UseDefault=0`, `KeepLane=1`, `ChangeLeft=2`, `ChangeRight=3`, `SetSubLane=4`, `SetLateralOffset=5`), `TargetSubLaneIndex`, `TargetLateralOffset`, `RespectSafetyGap` | `.Default`, `.KeepLane()`, `.ChangeLeft(respectSafetyGap)`, `.ChangeRight(respectSafetyGap)`, `.SetSubLane(subLaneIndex)`, `.SetLateralOffset(offsetMeters)` | Khi `RespectSafetyGap == true`, `DynamicLaneSelectionJob` vẫn xác minh khe hở an toàn MOBIL trước khi chuyển làn |
| `RoutingCommand` | `HasOverride` (`bool`), `PreferredTransitionIndex` (`int`) | `.Default`, `.UseTransition(transitionIndex)` | `VehicleMicroSimJob` xác thực `PreferredTransitionIndex` nằm trong `[lane.TransitionStart, lane.TransitionStart + lane.TransitionCount)` trước khi đồng bộ `RouteLaneBuffer` |

Cả 3 lệnh được gộp vào `VehicleDecisionSet` rồi nén thành struct blittable `VehicleControlOverride` để truyền qua ranh giới managed $\rightarrow$ unmanaged (`NativeArray<VehicleControlOverride>`) mà không gây bất kỳ GC allocation nào trong Burst Jobs.

---

## 4. Tạo bản đồ: Standalone (`TrafficMapBuilder`) vs Tái sử dụng OSM (`OsmRoadNetworkMapAdapter`)

Nhờ hợp đồng `ITrafficMapSource` (`TrafficMapDescriptor BuildMapDescriptor()`), `TrafficSimulationEngine` không cần biết bản đồ đến từ OpenStreetMap hay được tạo bằng mã C# thuần.

| Tiêu chí | Standalone với `TrafficMapBuilder` | Tái sử dụng OSM với `OsmRoadNetworkMapAdapter` |
| :--- | :--- | :--- |
| **Assembly cần thiết** | Chỉ `Project.Traffic.Framework` | `Project.Runtime.Traffic` + `Project.Runtime.MapData` |
| **Nguồn dữ liệu** | Dựng trực tiếp trong C# (hành lang nhiều làn, đường 2 chiều, ngã tư có đèn) | `RoadNetworkData` / `RoadNetworkAsset` (ví dụ `DemoRoadNetwork.asset` từ OSM2Unity) |
| **Mục đích điển hình** | Unit test EditMode, benchmark kiểm soát kịch bản, tách framework sang repo khác | Digital Twin đô thị thực tế (Hà Nội, nút giao thực địa, đồng bộ với mesh đường/tòa nhà) |
| **API nạp vào Engine** | `new TrafficSimulationEngine(descriptor, ...)` hoặc truyền `ITrafficMapSource` | `new TrafficSimulationEngine(new OsmRoadNetworkMapAdapter(networkData), ...)` |

### 4.1 Ví dụ A — Tạo bản đồ Standalone bằng `TrafficMapBuilder` (không cần OSM/MapData)

```csharp
using Project.Traffic.Framework;

// Tạo ngã tư 4 nhánh có đèn tín hiệu thuần C# (0 dependency tới OSM2Unity/MapData)
// Ngoài CreateSignaledCrossroad còn có CreateTwoWayRoad(...) và CreateMultiLaneCorridor(...)
TrafficMapDescriptor map = TrafficMapBuilder.CreateSignaledCrossroad(
    armLength: 120f,
    lanesPerDirection: 2,
    laneWidth: 3.5f,
    speedLimitMps: 13.9f,
    controlKind: TrafficControlKind.TrafficSignal,
    signalCycleTime: 40f);

using (var engine = new TrafficSimulationEngine(
    map,
    targetVehicleCount: 60,
    globalMaxSpeedMps: 13.9f,
    config: TrafficConfig.Default))
{
    engine.Step(1f / 30f);
}
```

### 4.2 Ví dụ B — Tái sử dụng đầu ra OSM qua `OsmRoadNetworkMapAdapter`

```csharp
using Project.Runtime.MapData;
using Project.Runtime.Traffic;
using Project.Traffic.Framework;

// Tái sử dụng DemoRoadNetwork.asset đã được OSM2Unity / OsmToRoadNetworkParser sinh ra
RoadNetworkAsset asset = LoadDemoRoadNetworkAsset();
ITrafficMapSource mapSource = new OsmRoadNetworkMapAdapter(asset.Data);

using (var engine = new TrafficSimulationEngine(
    mapSource,
    targetVehicleCount: 200,
    globalMaxSpeedMps: 13.9f,
    config: TrafficConfig.Default))
{
    engine.Step(1f / 30f);
}
```

> Trong Scene runtime thông thường, `TrafficSimulationManager` (Layer 2) đã tự bọc sẵn `OsmRoadNetworkMapAdapter` bên trong `InitializeSimulation(RoadNetworkData)`.

---

## 5. Quickstart (~20 dòng): Viết Custom Brain + Hysteresis Selector và cắm vào `TrafficBrainHost`

Ví dụ dưới đây minh họa cách đồng đội viết một **Brain** điều khiển tốc độ dọc (`Brain<BrainContext, LongitudinalCommand>`) và một **Selector chống chattering** kế thừa `HysteresisBrainSelectorBase`, tuân thủ C# 9 / Unity 2022.3 LTS.

```csharp
using System;
using System.Collections.Generic;
using BrainFrameWork;
using Project.Runtime.Traffic.BrainAdapter;
using Project.Traffic.Framework;
using UnityEngine;

[Serializable]
public sealed class CustomYieldCruiseBrain : Brain<BrainContext, LongitudinalCommand>
{
    [SerializeField, Min(1f)] private float maxCruiseMps = 8.5f;
    public override LongitudinalCommand Evaluate(BrainContext ctx)
    {
        var leader = ctx.Read(TrafficQueries.Leader);
        if (leader.HasLeader && leader.GapMeters < 6f) return LongitudinalCommand.Stop();
        return LongitudinalCommand.Cruise(maxCruiseMps, JunctionControlIntent.RespectRules);
    }
}

[Serializable]
public sealed class CustomCautionSelector : HysteresisBrainSelectorBase
{
    [SerializeField] private float cautiousGapMeters = 15f;
    protected override string EvaluateDesiredBrain(
        BrainContext ctx, IReadOnlyList<string> brainIds, string currentBrainId, out bool isUrgent)
    {
        var leader = ctx.Read(TrafficQueries.Leader);
        isUrgent = leader.HasLeader && leader.GapMeters < 4f; // Bỏ qua minDwellSeconds nếu cần phanh khẩn
        string target = leader.HasLeader && leader.GapMeters <= cautiousGapMeters ? "cautious" : "normal";
        return PickIfRegistered(brainIds, target);
    }
}
```

### 5.1 Cách cắm vào `TrafficBrainHost` — Chế độ 1: Inspector (`BrainRuntimeEditor`)

1. Chọn **`TrafficFramework/Build Brain Demo Scene`** để dựng bản Brain từ `TrafficSimulationDemo.unity`, hoặc **`TrafficFramework/Build Boulevard Rush Hour Brain Demo Scene`** để dựng bản giờ cao điểm từ `NguyenTrai.unity`. Lệnh quay tự dựng bản còn thiếu. Hai bản này không nằm trong Build Settings; dựng lại sẽ thay bản cục bộ, không ghi đè scene nguồn. Với scene riêng, gắn **`TrafficBrainHost`** và gán `SimulationManager` trong Inspector; Unity tự thêm `BrainRuntime`.
2. Trong Inspector của **`BrainRuntime`** (được vẽ tự động bởi `BrainRuntimeEditor` nhờ thuộc tính `[Serializable]` và constructor rỗng):
   - Nhấn **Add Scope** $\rightarrow$ chọn `TrafficLongitudinalScope`, đặt **Scope Id** là `traffic.longitudinal`.
   - Nhấn **Add Brain** hai lần:
     - Brain 1: `CustomYieldCruiseBrain`, đặt **Brain Id** = `cautious`, `Max Cruise Mps` = `8.5`.
     - Brain 2: `NormalIdmBrain` (có sẵn trong `Samples/`), đặt **Brain Id** = `normal`.
   - Tại trường **Selector**, chọn `CustomCautionSelector`, đặt `Min Dwell Seconds` = `0.6`, `Cautious Gap Meters` = `15`.
3. Trên **`TrafficBrainHost`**, đặt `UseBuiltInDemoPreset = false` (nếu chỉ muốn dùng đúng các Scope bạn cấu hình trong Inspector), bật `EnableLongitudinalScope = true`, cấu hình `DecisionIntervalSec = 0.1f` (10 Hz, `EnableStaggeredUpdates = true`) rồi bấm **Play**.

### 5.2 Cách cắm vào `TrafficBrainHost` — Chế độ 2: Đăng ký bằng Code (Code Registration)

Phù hợp cho EditMode/PlayMode tests hoặc khi muốn hoán đổi Brain động bằng kịch bản:

```csharp
var runtime = brainHost.GetComponent<BrainRuntime>();
var scope = runtime.GetOrCreateScope<BrainContext, LongitudinalCommand>(TrafficScopeIds.Longitudinal);

scope.RegisterBrain("cautious", ctx =>
{
    var leader = ctx.Read(TrafficQueries.Leader);
    return leader.HasLeader && leader.GapMeters < 6f
        ? LongitudinalCommand.Stop()
        : LongitudinalCommand.Cruise(8.5f);
});
scope.RegisterBrain("normal", _ => LongitudinalCommand.Default);

var selector = new CustomCautionSelector { MinDwellSeconds = 0.6f };
scope.RegisterSelector(selector.Select);

// Khởi tạo provider và gắn vào TrafficSimulationManager (hoặc gọi engine.SetDecisionProvider trực tiếp)
brainHost.UseBuiltInDemoPreset = false;
brainHost.InitializeProvider();
brainHost.BindToSimulation();
```

---

## 6. Tài liệu liên quan

- [BRAIN_FRAMEWORK_IMPROVEMENTS.md](BRAIN_FRAMEWORK_IMPROVEMENTS.md) — Checklist đồng thuận tích hợp với Ngô Thanh Thảo & 5 đề xuất vá lỗi/cải tiến cho `NgoThao0111/BrainSelector@f90b73c`.
- [ADR-001-Architecture-Layout-and-Contracts.md](ADR/ADR-001-Architecture-Layout-and-Contracts.md) — Hợp đồng dữ liệu bản đồ chuẩn `RoadNetworkData` và hệ tọa độ Scaled Web Mercator.
- [ADR-002-Clean-Room-Jobs-Burst-Traffic-Simulation.md](ADR/ADR-002-Clean-Room-Jobs-Burst-Traffic-Simulation.md) — Thiết kế lõi mô phỏng Clean-Room Burst Jobs lấy cảm hứng từ TM:PE.
