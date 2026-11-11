# ADR-001: Architecture, Monorepo Layout, and Canonical Data Contract

## 1. Trạng thái (Status)
**ĐÃ DUYỆT (APPROVED)** — Ngày: 2026-11-12

## 2. Bối cảnh (Context)
Dự án tích hợp `rwth-irt/osm2unity` (Base) và `maajor/OSMTrafficSim` (Donor) nhằm tạo giải pháp nhập tọa độ GPS + bán kính, tải dữ liệu OpenStreetMap, dựng road mesh có bề rộng/làn/chiều, tạo đồ thị giao thông có hướng và vận hành vehicle agents trên Unity.
Theo Goal.md, dự án phải tuân thủ các nguyên tắc:
1. Fork-first, reuse-first; không rewrite từ đầu.
2. OSM2Unity là source of truth cho import + visualization; OSMTrafficSim là nguồn cho traffic graph/ECS/agent logic.
3. Cả hai phải sử dụng chung một local coordinate system và projection; không duy trì hai bản đồ chạy song song.
4. Road graph có hướng là source of truth cho vehicle navigation.
5. Cách ly bản quyền GPL-3.0 an toàn.

## 3. Quyết định kiến trúc (Decisions)

### 3.1 Cấu trúc Repository (Monorepo Layout)
Áp dụng cấu trúc thư mục được quy định tại Goal.md Section 3.3:
```
project-root/
  UnityProject/
    Assets/
      Project/
        Editor/          # Import orchestration, Overpass cache, custom inspectors
        Runtime/
          MapData/       # Canonical DTOs (RoadNetworkData, CanonicalLane, CoordinateTransform)
          Traffic/       # Ported/adapted OSMTrafficSim ECS (BVH, VehicleSystem, TrafficLightSystem)
          Navigation/    # Graph routing queries (A*/Dijkstra), NavMesh bridge
        Tests/
          EditMode/
          PlayMode/
        Scenes/
          IntegrationTest.unity
        Resources/
    Packages/
      com.irt.osm2unity/  # Embedded local UPM package (decoupled from XR/URP 12)
      manifest.json
    ProjectSettings/
  ThirdParty/
    OSMTrafficSim-reference/  # Submodule / read-only reference ngoài Unity Assets
  TestData/
    Synthetic/          # Golden OSM XML fixtures (crossroads, oneway, banned turn, etc.)
    OSM/                # Real-world cached OSM extracts
  docs/
    ADR/
    UPSTREAM_PROVENANCE.md
    LICENSE_DECISIONS.md
    CANONICAL_MODEL_SPEC.md
    DONOR_INVENTORY.md
    O2U_INVENTORY.md
    QA_TEST_PLAN.md
  scripts/              # CI & test automation scripts
  README.md
  Goal.md
  STATUS.md
```

### 3.2 Hợp đồng hệ tọa độ duy nhất (Single Coordinate Transform)
- Loại bỏ sai lệch giữa Ellipsoidal Mercator (EPSG:3395 của OSM2Unity) và Spherical Web Mercator (EPSG:3857 của OSMTrafficSim).
- Sử dụng **Scaled Web Mercator** với gốc tọa độ tham chiếu `geoOrigin` (lat, lon) được trừ trực tiếp trong phép tính số thực 64-bit `double` trước khi chuyển đổi thành tọa độ `float` trong Unity local space.
- Tỉ lệ: `cos(OriginLatitude)` chuẩn hóa khoảng cách mặt đất thực tế; sai số biến dạng < 0.05% trong phạm vi bán kính 2km; sai số lượng tử hóa < 0.12mm.
- Trục tọa độ Unity: +X = Đông (East), +Y = Cao độ (Up), +Z = Bắc (North).

### 3.3 Hợp đồng DTO chuẩn: `RoadNetworkData`
- Module `Project.Runtime.MapData` định nghĩa các DTO thuần C# độc lập với Editor API:
  - `CanonicalRoadSegment`: Stable ID, polyline, highway class, bề rộng, tốc độ, phân tầng layer.
  - `CanonicalLane`: Điểm tim đường (centerline) sắp xếp strictly theo chiều lưu thông, bề rộng, loại phương tiện cho phép, turn mask, liên kết làn kế tiếp/trước đó.
  - `CanonicalJunction`: Danh sách node, liên kết rẽ hợp lệ (`LaneTurnConnection`), phân tầng layer ngăn cản giao cắt ảo giữa cầu vượt và đường dưới đất.
  - `TurnRestriction`: Mô hình hóa quan hệ cấm rẽ của OSM (`no_left_turn`, `only_straight_on`, v.v.).
  - `SourceConfidence`: Explicit / Inferred / Overridden.

### 3.4 Chiến lược Porting ECS OSMTrafficSim
- Giữ nguyên các thuật toán lõi đã tối ưu Burst/Jobs: Parallel Morton-code LBVH (`BVHConstructor.cs`), Car-Following & Collision Avoidance (`VehicleSystem.cs`), và đèn giao thông (`TrafficLightSystem.cs`).
- Thay thế hoàn toàn `OSMParser.cs` và `GeoJson` bằng Baker chuyển đổi từ `RoadNetworkData` sang `BlobAssetReference<TrafficGraphBlob>`.
- Chuyển `RoadGraph.cs` từ MonoBehaviour sang ECS BlobAsset tĩnh để loại bỏ garbage collection và đảm bảo tính bất biến đa luồng trong Burst Jobs.

## 4. Hệ quả & Giảm thiểu rủi ro (Consequences & Mitigations)
- Đảm bảo road mesh do OSM2Unity tạo ra và vehicle agents do ECS điều khiển có tọa độ khớp 100%.
- Không có hiện tượng xe đi ngược chiều hay quay đầu phi lý nhờ đồ thị làn đường có hướng và quan hệ cấm rẽ.
- Bản quyền GPL-3.0 được cô lập an toàn trong `ThirdParty/` và ghi nhận rõ ràng khi tích hợp vào `Project.Runtime.Traffic`.
