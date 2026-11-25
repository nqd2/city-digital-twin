# OSM2Unity × OSMTrafficSim

Tích hợp procedural road generation từ **rwth-irt/osm2unity** và simulation traffic ECS từ **maajor/OSMTrafficSim** trong Unity. Dự án cho phép nhập tọa độ GPS + bán kính, tải dữ liệu OpenStreetMap (OSM), tạo hệ lưới đường bộ 3D có phân làn, sinh đồ thị giao thông có hướng (lane graph), bake NavMesh và vận hành các phương tiện giao thông tự hành (vehicle agents) tuân thủ luật đi đúng chiều, rẽ hợp lệ và dừng đèn tín hiệu.

---

## 1. Nguồn gốc & Bản quyền (Provenance & Licensing)

Dự án tuân thủ nghiêm ngặt nguyên tắc **Fork-first, Reuse-first**:
- **Base Repository:** [rwth-irt/osm2unity](https://github.com/rwth-irt/osm2unity) (Commit `3133a62403c399b3e5f32836c5749dc390fe8483`), Giấy phép **BSD-3-Clause**. Nhúng dưới dạng local package tại `UnityProject/Packages/com.irt.osm2unity/`.
- **Donor Repository:** [maajor/OSMTrafficSim](https://github.com/maajor/OSMTrafficSim) (Commit `8d7fc0bac15f1920bcb9dba1786a87443eba3ba8`), Giấy phép **GPL-3.0**. Kho tham chiếu đặt tại `ThirdParty/OSMTrafficSim-reference/` ngoài Assets; các module ECS ported đặt tại `UnityProject/Assets/Project/Runtime/Traffic/` kèm thông báo bản quyền GPL-3.0.
- **Dữ liệu Bản đồ:** OpenStreetMap © OpenStreetMap contributors ([ODbL](https://www.openstreetmap.org/copyright)).
- Xem chi tiết tại [UPSTREAM_PROVENANCE.md](file:///c:/Users/ducnq/Code/new-project/UPSTREAM_PROVENANCE.md) và [docs/LICENSE_DECISIONS.md](file:///c:/Users/ducnq/Code/new-project/docs/LICENSE_DECISIONS.md).

---

## 2. Kiến trúc Kỹ thuật

```
                       GeoAreaRequest (lat, lon, radius)
                                     │
                                     ▼
                      OverpassClient / LocalOsmCache
                                     │ (Raw OSM XML)
                                     ▼
                         OsmToRoadNetworkParser
               (EPSG:3857 Scaled Web Mercator, WGS84 -> Double Local)
                                     │
                                     ▼
                      Canonical RoadNetworkData Model
          (Segments, Lanes, Junctions, TurnRestrictions, Elevations)
                                     │
            ┌────────────────────────┼────────────────────────┐
            ▼                        ▼                        ▼
  RoadGeometryGenerator      TrafficGraphBaker          NavMeshRoadBaker
   (Meshes, Colliders,      (BlobAssetReference<       (NavMeshSurface &
   Markings, Poly2Tri)        TrafficGraphBlob>)         NavMeshData)
            │                        │                        │
            ▼                        ▼                        ▼
     Scene Geometry          VehicleSimulationSystem      NavMesh Walkable
                            (Parallel BVH, Car-Follow,         Layer
                              TrafficLightCycleSystem)
```

- **Hệ tọa độ duy nhất:** Scaled Web Mercator với tâm chiếu `(OriginLat, OriginLon)` tính toán bằng số thực 64-bit `double` trước khi chuyển sang local `float`, loại bỏ hoàn toàn sai số lượng tử hóa ($<0.12\text{mm}$).
- **Đồ thị làn đường có hướng:** Quản lý chiều đường (`oneway=yes`, `oneway=-1` đảo ngược tim đường), quan hệ cấm rẽ (`type=restriction`), và phân tầng cầu vượt (`layer` độc lập, không nối ảo).
- **Bộ nhớ Zero-Allocation:** Đồ thị giao thông biên dịch thành `BlobAssetReference<TrafficGraphBlob>` unmanaged; các hệ thống tìm kiếm không gian LBVH và tính toán động học xe chạy song song trên Unity Burst Jobs với $0.0\text{ KB}$ GC allocation mỗi frame.

---

## 3. Cấu trúc Thư mục

```
new-project/
├── UnityProject/
│   ├── Assets/Project/
│   │   ├── Editor/          # RoadNetworkEditorWindow, RoadGeometryGenerator, NavMeshRoadBaker
│   │   ├── Runtime/
│   │   │   ├── MapData/     # RoadNetworkData, OsmToRoadNetworkParser, CoordinateTransform
│   │   │   └── Traffic/     # ECS TrafficGraphBaker, BVHConstructor, VehicleSimulationSystem
│   │   ├── Scenes/          # TrafficSimulationDemo.unity
│   │   └── Tests/           # 20 EditMode + 3 PlayMode automated tests
│   ├── Packages/
│   │   ├── com.irt.osm2unity/ # Decoupled local package fork
│   │   └── manifest.json    # URP, Entities 1.0.16, Burst 1.8.18, Collections, Mathematics
│   └── ProjectSettings/
├── TestData/
│   └── Synthetic/           # 5 Golden OSM XML test fixtures
├── ThirdParty/
│   └── OSMTrafficSim-reference/ # Reference donor repository (GPL-3.0)
├── docs/
│   ├── ADR/                 # ADR-001 (Monorepo, Contracts, Layout)
│   ├── BENCHMARK_REPORT.md  # Detailed benchmark stats on 50/100/500 vehicles
│   ├── CANONICAL_MODEL_SPEC.md # Full DTO & coordinate math specifications
│   ├── DONOR_INVENTORY.md   # 36 donor classes audit & porting matrix
│   ├── MAP_DATA_LIMITATIONS.md # OSM limitations, fallbacks, recovery protocols
│   ├── O2U_INVENTORY.md     # 22 OSM2Unity classes audit & decoupling report
│   └── QA_TEST_PLAN.md      # Acceptance criteria matrix (T-01..T-20)
├── scripts/
│   └── run-tests.ps1        # Test automation runner for Unity batchmode
├── Goal.md                  # Project Master Goal specification
├── STATUS.md                # Real-time project milestone tracking
└── README.md
```

---

## 4. Hướng dẫn Bắt đầu Nhanh (Quick Start)

### Yêu cầu hệ thống
- **Unity Editor:** Unity 2022.3.62f3 LTS (đã xác thực trên máy) hoặc Unity 6.3 LTS dòng 6000.3.x.
- **Hệ điều hành:** Windows 10/11 64-bit, macOS hoặc Linux.
- **Packages:** com.unity.entities (1.0.16), com.unity.burst (1.8.18), com.unity.render-pipelines.universal (14.0.12).

### Mở và Chạy Demo Scene (5 phút)
1. Mở Unity Hub và chọn **Add project from disk** -> Trỏ tới thư mục `UnityProject/`.
2. Mở Scene: `Assets/Project/Scenes/TrafficSimulationDemo.unity`.
3. Nhấn nút **Play** trong Unity Editor:
   - Bản đồ mặc định dựng khu vực **334 Nguyễn Trãi — ĐH Khoa học Tự nhiên (Hà Nội, R=400m)** với hồ sơ bề rộng đường `VietnamUrbanRealistic`, lấp đầy nhà ống mặt tiền/ngõ nhỏ/lõi ô phố theo phân khu OSM (bảo vệ khuôn viên trường học, công viên, sân thể thao), và nền ảnh vệ tinh miễn phí **Esri World Imagery** (không cần API key, lưu cache cục bộ).
   - 200 xe hỗn hợp (xe máy, ô tô, xe tải, xe buýt) tự động spawn và chạy đúng chiều/làn, dừng đèn đỏ và giữ khoảng cách an toàn.
   - Nhấn `WASD` + giữ chuột phải (hoặc click vào khung hình) để bay tự do kiểu Minecraft Viewer, nhấn `H` để mở/đóng bảng điều khiển giao thông.

### Sử dụng Editor Tool để Sinh Bản đồ Mới
1. Trên thanh menu Unity, mở: `OSM2Unity` -> `Road Geometry Generator`.
2. Chọn preset (như **Hà Nội — Nguyễn Trãi (ĐH KHTN)**, **Hồ Hoàn Kiếm**, **Ngã Tư Sở**...) hoặc nhập tọa độ GPS (Latitude, Longitude, Bán kính mét).
3. Chọn **Road Width Profile** (`VietnamUrbanRealistic` hoặc `StrictOsm`), **Road Width Scale** (`0.8x–1.5x`) và **Ground Imagery** (`EsriWorldImagery` / `OsmStandardRaster` / `ProceduralOnly` — tất cả đều miễn phí không cần API key).
4. Nhấn **Fetch & Generate** để dựng lưới đường 3D, vỉa hè cân đối, nhà 3D, lấp đầy lô/lõi phố, cây xanh và nền ảnh vệ tinh.
5. Tích chọn **Bake NavMesh** & **Setup Traffic Simulation**, sau đó nhấn **Play** để chạy mô phỏng.

---

## 5. Chạy Kiểm thử Tự động (Automated Tests)

Chạy toàn bộ 23 bài test tự động qua PowerShell mà không cần mở GUI Unity:

```powershell
# Chạy cả EditMode và PlayMode tests
.\scripts\run-tests.ps1 -TestPlatform Both

# Chỉ chạy EditMode tests
.\scripts\run-tests.ps1 -TestPlatform EditMode

# Chỉ chạy PlayMode tests
.\scripts\run-tests.ps1 -TestPlatform PlayMode
```

### Kết quả kiểm thử thực tế (100% Green):
- **Tổng số bài test:** 23 / 23 PASSED (0 lỗi, 0 skipped).
- **EditMode (20 tests):**
  - T-04 (Oneway=yes), T-05 (Oneway=-1 đảo ngược tim đường), T-06 (Multi-lane split), T-07 (Bề rộng mét), T-08 (Profile fallback), T-09 (Quan hệ cấm rẽ `no_left_turn`), T-10 (Ngã tư 4 chiều), T-12 (Phân tầng cầu vượt không giao cắt ảo).
  - Procedural mesh generation, vạch kẻ đường, export MapReader legacy.
  - T-15 (NavMesh bake chính xác trên mặt đường).
  - T-16 (10 chu kỳ regenerate liên tiếp không rò rỉ bộ nhớ/GameObject).
  - Stress benchmark tests (50, 100, 500 agents).
- **PlayMode (3 tests):**
  - T-17 (20 xe spawn, di chuyển theo tim đường).
  - T-13 (Đèn tín hiệu giao thông đếm lùi và đổi pha).
  - T-16 (10 chu kỳ spawn/clear không rò rỉ BlobAsset hoặc ECS Entity).

---

## 6. Hiệu năng & Đo kiểm (Benchmarks)

Đo kiểm thực tế trên máy chủ AMD Ryzen 7 7840H (8C/16T), 40 GB DDR5 RAM, Unity 2022.3.62f3:

| Số lượng Xe | CPU Frame Time (Mean) | FPS Tương đương | Throughput (xe/giây) | GC Alloc / Frame | Ngân sách 60 FPS |
|:---:|:---:|:---:|:---:|:---:|:---:|
| **50 xe** | **0.376 ms** | **2,661 FPS** | 133,065 | **0.0 KB** | 2.25% (44x nhanh hơn) |
| **100 xe** | **0.356 ms** | **2,809 FPS** | 280,938 | **0.0 KB** | 2.14% (93x nhanh hơn) |
| **500 xe** | **0.409 ms** | **2,445 FPS** | 1,222,699 | **0.0 KB** | 2.45% (122x nhanh hơn ngưỡng 20 FPS) |

Xem báo cáo chi tiết tại [docs/BENCHMARK_REPORT.md](file:///c:/Users/ducnq/Code/new-project/docs/BENCHMARK_REPORT.md).

---

## 7. Giới hạn Dữ liệu & Xử lý Ngoại lệ
Xem tài liệu [docs/MAP_DATA_LIMITATIONS.md](file:///c:/Users/ducnq/Code/new-project/docs/MAP_DATA_LIMITATIONS.md) để biết chi tiết về:
- Chính sách đệm Overpass $+20\%$ (tối thiểu $+150\text{m}$) ngăn chặn cụt đường ở mép bản đồ.
- Ma trận phân loại fallback `RoadClass` khi OSM thiếu tag số làn hoặc bề rộng.
- Cơ chế cách ly cao độ cầu vượt và hầm chui (`layer` $-5$ đến $+5$).
- Ma trận xử lý lỗi mất mạng, timeout, dữ liệu XML lỗi hoặc vùng không có đường.
