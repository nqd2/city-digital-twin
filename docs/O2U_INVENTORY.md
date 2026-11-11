# OSM2Unity (O2U) Code Inventory & Audit Report (M0-02)

**Dự án:** OSM2Unity × OSMTrafficSim Integration  
**Agent thực hiện:** Agent A (`port` - Platform & Upstream Port)  
**Ngày thực hiện:** 12/11/2026  
**Commit SHA Upstream đã pin:** `3133a62403c399b3e5f32836c5749dc390fe8483` (rwth-irt/osm2unity:main)  
**Vị trí package cục bộ:** `UnityProject/Packages/com.irt.osm2unity`

---

## 1. Tổng quan & Thông tin bản quyền Upstream

- **Repository:** https://github.com/rwth-irt/osm2unity.git
- **Giấy phép chính:** BSD 3-Clause License (Copyright (c) 2026 Institute of Automatic Control - RWTH Aachen University). Cho phép tự do sử dụng, chỉnh sửa và phân phối lại cả ở dạng mã nguồn và nhị phân.
- **Mã nguồn bên thứ ba tích hợp sẵn trong upstream:**
  1. `real-world-map-data` bởi Sloan Kelly (MIT License) — Nền tảng ban đầu cho `MapReader`, `BaseOsm`, `OsmNode`, `OsmWay`, `MercatorProjection`.
  2. `Poly2Tri` bởi Poly2Tri Contributors (New BSD License) — Thư viện Constrained Delaunay Triangulation 2D pure C# đặt tại `Editor/Poly2Tri/`, dùng để triangulate đa giác tòa nhà và nút giao.
- **Dữ liệu bản đồ:** OpenStreetMap data theo Open Database License (ODbL).

---

## 2. Phân tích `package.json` & Phụ thuộc Upstream

### 2.1 Nội dung gốc `package.json`
```json
{
    "name": "com.irt.osm2unity",
    "version": "1.0.0",
    "displayName": "OSM2Unity",
    "description": "Toolkit to procedurally generate 3D Scene from OSM file.",
    "unity": "2021.3",
    "unityRelease": "0b5",
    "dependencies": {
        "com.unity.xr.openxr": "1.8.2",
        "com.unity.render-pipelines.universal": "12.1.15"
    },
    "keywords": ["osm", "real-world", "simulator"],
    "author": {
        "name": "Institute of Automatic Control - RWTH Aachen University",
        "email": "secretary@irt.rwth-aachen.de",
        "url": "https://www.irt.rwth-aachen.de"
    }
}
```

### 2.2 Đánh giá tương thích & Rủi ro
1. **`"unity": "2021.3"`:** Upstream được phát triển trên Unity 2021.3 LTS. Khi đưa vào Unity 2022.3 LTS hoặc Unity 6.3 LTS, Unity Package Manager (UPM) sẽ cảnh báo hoặc từ chối giải quyết nếu dependencies bị ghim cứng phiên bản cũ.
2. **`"com.unity.render-pipelines.universal": "12.1.15"`:**
   - Phiên bản 12.1.15 là của Unity 2021.3.
   - Unity 2022.3 LTS sử dụng URP 14.x (cụ thể `14.0.12`).
   - Unity 6.3 LTS sử dụng URP 17.x (Core RP 17.x).
   - Nếu giữ nguyên ghim `"12.1.15"`, UPM sẽ xung đột phiên bản package (package version conflict). Thêm vào đó, toàn bộ material trong `Editor/Resources/` thực chất chỉ dùng shader chuẩn Standard/Skybox (`fileID: 46` và `fileID: 103`), không có custom shader phụ thuộc URP 12.
3. **`"com.unity.xr.openxr": "1.8.2"`:**
   - Chỉ được sử dụng bởi duy nhất 1 file: `Runtime/ViveController.cs` (điều khiển xe đạp VR bằng HTC Vive).
   - Lõi sinh mesh bản đồ, đường sá, tòa nhà HOÀN TOÀN KHÔNG phụ thuộc OpenXR.
   - Việc ghim cứng OpenXR làm package phụ thuộc vào phần cứng VR và Input System action maps không liên quan đến traffic simulator, gây lỗi biên dịch nếu project không bật OpenXR.

---

## 3. Phân tích Assembly Definitions (`.asmdef`)

Trong upstream hiện chỉ có đúng **2** file `.asmdef`:

| File Asmdef | Vị trí | References hiện tại | Đánh giá & Rủi ro kiến trúc |
|---|---|---|---|
| `OSM2Unity.Editor.asmdef` | `Editor/` | *(trống)* | **Vấn đề kiến trúc nghiêm trọng:** Thiếu `"includePlatforms": ["Editor"]`. Quan trọng hơn, upstream đặt TOÀN BỘ mã nguồn sinh bản đồ (`MapReader`, `MercatorProjection`, `OsmWay`, `RoadMaker`, `Lane`, `Intersection`, `Poly2Tri`) bên trong thư mục `Editor/`. Do đó, code Runtime (như Traffic ECS hay PlayMode tests) không thể truy cập trực tiếp các struct/class này trừ khi tách canonical DTO hoặc chuyển sang Runtime assembly. |
| `OSM2Unity.asmdef` | `Runtime/` | `Unity.InputSystem`, `Unity.XR.OpenXR` | Assembly Runtime chỉ chứa đúng 2 file: `FreeRoam.cs` và `ViveController.cs`. References tới OpenXR/InputSystem bị kéo theo chỉ vì `ViveController.cs`. |

---

## 4. Chi tiết Bảng phân loại Class & File Inventory

### 4.1 Nhóm Đọc & Phân tích Dữ liệu OSM (Data & Deserialization)

| Class / File | Namespace / Vị trí | Trách nhiệm | Đánh giá tái sử dụng | Ghi chú & Rào cản |
|---|---|---|---|---|
| `BaseOsm.cs` | `Editor/OpenStreetMapImporter/Deserialization/` | Lớp cơ sở chứa thuộc tính OSM chung: `id`, `visible`, `timestamp`, `version`, `changeset`, `user`, `uid`. | **Reusable (Tái sử dụng trực tiếp)** | Cần đưa ra Runtime/Shared namespace khi Agent B thiết kế Canonical Model. |
| `OsmBounds.cs` | `Editor/OpenStreetMapImporter/Deserialization/` | Parse `<bounds minlat="..." minlon="..." maxlat="..." maxlon="...">`. Tính `Centre`. | **Reusable** | Tính toán `Centre` hữu ích cho việc xác định local origin (0,0,0). |
| `OsmNode.cs` | `Editor/OpenStreetMapImporter/Deserialization/` | Parse `<node id="..." lat="..." lon="...">`, đọc tags, lưu tọa độ projected `X`, `Y`. | **Reusable** | Cần đảm bảo projection đồng bộ với Agent B và Agent D. |
| `OsmWay.cs` | `Editor/OpenStreetMapImporter/Deserialization/` | Parse `<way id="...">`, danh sách `NodeIDs`, phân loại `highway`, `building`, `lanes`, `oneway`, `width`. | **Needs Adapter / Mở rộng** | **Khiếm khuyết lớn:** Chỉ nhận diện `oneway="yes"`, bỏ qua `oneway="-1"` (ngược chiều) và `oneway="no"`. Bỏ qua `lanes:forward/backward`, `turn:lanes`. Công thức tính width cứng nhắc `3.75f * Lanes / 2`. Bỏ qua `bridge/tunnel/layer`. |
| `OsmRelation.cs` | `Editor/OpenStreetMapImporter/Deserialization/` | Parse `<relation>`, đọc `member` type, ref, role. | **Needs Adapter / Mở rộng** | **Khiếm khuyết lớn:** Hiện chỉ đọc relation của `building` (`outerWayID`). Bỏ qua hoàn toàn quan hệ hạn chế rẽ (`type=restriction`, `restriction=no_left_turn`, `from`, `to`, `via`). |
| `MapReader.cs` | `Editor/OpenStreetMapImporter/` | Đọc file OSM XML qua `XmlDocument`, điền vào Dictionary nodes, ways, relations, tính bounds. | **Reusable / Needs Adapter** | Hiện đọc trực tiếp từ file path cố định. Cần mở rộng nhận `TextReader` / XML string từ Overpass API cache (Agent B). |
| `MercatorProjection.cs` | `Editor/OpenStreetMapImporter/` | Chuyển đổi WGS84 (lat/lon) sang Web Mercator (EPSG:3857) dạng mét và ngược lại. | **Reusable** | Thuật toán chuẩn toán học. Cần freeze làm Single Source of Truth cho toàn bộ dự án để mesh và traffic graph không bị lệch tọa độ. |

### 4.2 Nhóm Tạo Hình học Đường sá & Nút giao (Road Geometry & Infrastructure)

| Class / File | Vị trí | Trách nhiệm | Đánh giá tái sử dụng | Ghi chú & Rào cản |
|---|---|---|---|---|
| `BaseInfrastructureMaker.cs` | `Editor/.../Infrastructure/` | Lớp cơ sở trừu tượng cho procedural mesh generation, quản lý tiến trình `Process()` qua coroutine/IEnumerable. | **Reusable** | Pattern tốt cho progress bar trong Editor. |
| `RoadMaker.cs` | `Editor/.../Roads/` | Duyệt các `OsmWay` là road, tính toán profile bề rộng, tạo GameObjects, gắn Mesh, MeshCollider, sinh Lane markings, gọi Intersection. | **Reusable / Needs Adapter** | Phụ thuộc vào `Bicycle.InitializeRandomPos()` ở cuối hàm (dòng 122). Cần gỡ bỏ hoặc bọc điều kiện. |
| `Lane.cs` | `Editor/.../Roads/` | Tính offset làn, vẽ vạch kẻ đường (`LineRenderer`), vạch liền/đứt, vạch xe đạp. | **Visual Only / Needs Adapter** | **Lưu ý:** Không xuất ra cấu trúc đồ thị làn (directed lane graph). Chỉ tạo visual LineRenderer. Tải prefab `"Bicycle Road Marking"` qua Resources. |
| `Intersection.cs` | `Editor/.../Roads/` | Phát hiện các đoạn đường giao cắt dựa trên chung `nodeID`, cắt đoạn, tạo bề mặt nút giao bằng Delaunay triangulation (`Poly2Tri`). | **Reusable / Needs Refinement** | Chưa kiểm tra `layer` hoặc `bridge` giữa các đường giao cắt (nguy cơ nối dính cầu vượt với đường dưới đất). |
| `Sidewalk.cs` | `Editor/.../Roads/` | Tạo mesh vỉa hè chạy dọc theo mép đường. | **Reusable (Optional)** | Có thể bật/tắt để tối ưu hiệu năng. |
| `Utils.cs` | `Editor/.../Infrastructure/` | Tính toán góc, vector pháp tuyến, tìm điểm giao nhau giữa 2 đoạn thẳng 2D/3D. | **Reusable** | Tiện ích hình học thuần túy. |

### 4.3 Nhóm Công trình phụ & Môi trường (Secondary Infrastructure)

| Class / File | Vị trí | Trách nhiệm | Đánh giá tái sử dụng | Ghi chú |
|---|---|---|---|---|
| `BuildingMaker.cs` | `Editor/.../Buildings/` | Đùn (extrude) tường và mái tòa nhà 3D từ các way building khép kín. | **Optional** | Nên cho phép toggle tắt trong Import Window để tập trung traffic sim. |
| `Roof.cs`, `Window.cs` | `Editor/.../Buildings/` | Tạo hình mái và texture cửa sổ cho tòa nhà. | **Optional** | Phục vụ hiển thị cảnh quan. |
| `TerrainMaker.cs` | `Editor/.../Terrain/` | Khởi tạo Unity Terrain dựa trên OSM bounds hoặc độ cao. | **Reusable** | Hoạt động độc lập. |
| `ObjectPlacer.cs` | `Editor/.../Semantic/` | Đặt GameObject dọc theo đường hoặc tại tọa độ node. | **Reusable** | Dùng cho biển báo, đèn đường. |
| `TrafficSign.cs` | `Editor/.../Semantic/` | Tạo biển báo giao thông (stop, yield) từ tags OSM. | **Needs Adapter** | Sẽ phối hợp với Agent D để gắn semantics dừng cho xe. |
| `TrafficSignal.cs` | `Editor/.../Semantic/` | Đặt cột đèn tín hiệu tại các node có tag `traffic_signals`. | **Needs Adapter** | Upstream chỉ tạo prefab tĩnh, chưa có logic chuyển pha đèn. |

### 4.4 Thư viện Tam giác hóa Poly2Tri (Third-Party Core)

- **Vị trí:** `Editor/Poly2Tri/` (chứa `Poly2Mesh.cs` và toàn bộ namespace `Poly2Tri`).
- **Trách nhiệm:** Thuật toán Constrained Delaunay Triangulation 2D, dùng để sinh mesh nút giao (`Intersection.cs`) và mái tòa nhà (`BuildingMaker.cs`).
- **Đánh giá:** **Core Component — Hoàn toàn giữ lại**. Code thuần C#, không phụ thuộc thư viện ngoài.

### 4.5 Nhóm Mẫu Thử Nghiệm Cần Tách (Samples to Decouple)

| Thành phần | Vị trí | Lý do tách | Phương án xử lý |
|---|---|---|---|
| `Bicycle.cs` | `Editor/Bicycle/Bicycle.cs` | Gọi `GameObject.Find("Bicycle")` cứng; log `Debug.LogError` nếu scene không có GameObject xe đạp. | Bọc điều kiện kiểm tra tồn tại nhẹ nhàng; đưa nút "Reinitialize Bicycle" thành sample/debug tool. |
| `ViveController.cs` | `Runtime/ViveController.cs` | Dùng `UnityEngine.XR.OpenXR` và `UnityEngine.InputSystem`. Là nguyên nhân duy nhất khiến package đòi OpenXR. | Tách sang `Samples~/XR_BicycleSample` hoặc bọc directive `#if OSM2UNITY_OPENXR`. |
| `Bicycle Road Marking` | `Editor/Resources/` | Prefab đánh dấu làn xe đạp. | Giữ trong Resources nhưng không bắt buộc khởi tạo nếu không có tag `cycleway`. |
| `Skybox/` & `Tree9_5_Textures/` | `Editor/Resources/`, `Editor/Skybox/` | Tài nguyên HDR skybox và texture cây lớn (~60MB). | Giữ nguyên cho visualization, đảm bảo không rò rỉ vào runtime build nhẹ. |

---

## 5. Bảng Phân tích Khoảng cách Dữ liệu OSM (Tag Gap Analysis)

So sánh giữa khả năng đọc thẻ của OSM2Unity upstream với yêu cầu thực tế của Traffic Simulator (Goal.md F-03):

| Thẻ OSM | OSM2Unity Upstream hiện tại | Yêu cầu Mô phỏng Giao thông (F-03/F-05) | Hướng xử lý |
|---|---|---|---|
| `highway=*` | Có đọc (motorway, trunk, primary, secondary, tertiary, residential, dirt, pavement, crossing). | Phân cấp đường để gán tốc độ tối đa mặc định và ưu tiên quyền đi. | Agent B chuẩn hóa vào `RoadSegment.HighwayType`. |
| `oneway=yes` | Có đọc (`IsOneway = true`). | Làn đi 1 chiều theo thứ tự node. | Đã có cơ bản. |
| `oneway=-1` | **KHÔNG** đọc (coi như hai chiều hoặc false). | CỰC KỲ QUAN TRỌNG: Đường 1 chiều đi NGƯỢC thứ tự node. | Agent B bổ sung parse `oneway=-1` đảo chiều vector. |
| `oneway=no` | Không phân biệt (mặc định false). | Xác nhận đường 2 chiều. | Agent B xử lý rõ ràng. |
| `lanes=*` | Đọc số nguyên, mặc định 1. | Số làn tổng cộng. | Cần kết hợp với forward/backward. |
| `lanes:forward` / `lanes:backward` | **KHÔNG** đọc. | Phân chia số làn chính xác cho từng hướng đường 2 chiều. | Agent B bổ sung parse, Agent C tạo centerline từng làn. |
| `turn:lanes` | **KHÔNG** đọc. | Định hướng rẽ cho từng làn (left, through, right). | Agent B bổ sung parse, Agent D dùng cho routing. |
| `width=*` | Bỏ qua tag, tự tính theo công thức `3.75f * Lanes / 2`. | Bề rộng thực tế của đường (nếu có đo đạc). | Ưu tiên giá trị tag, fallback sang công thức có cờ `source_confidence=inferred`. |
| `bridge=*`, `tunnel=*`, `layer=*` | **KHÔNG** đọc. | Tránh kết nối nhầm đường trên cầu và đường bên dưới mặt đất tại điểm giao chiếu phẳng. | Agent B & C tách layer hình học và graph. |
| `type=restriction` | **KHÔNG** đọc. | Cấm rẽ trái (`no_left_turn`), cấm quay đầu (`no_u_turn`), chỉ đi thẳng. | Agent B & D bổ sung parse relation và cấm successor link. |
| `traffic_signals=*` | Có đọc node (`TrafficSignal.cs`). | Vị trí dừng đèn, nhóm pha đèn. | Agent B xuất node metadata, Agent D kết nối ECS TrafficLightSystem. |

---

## 6. Kế hoạch Port & Bootstrap M1

1. **Khởi tạo bộ khung UnityProject:**
   - Cấu trúc thư mục theo Goal.md Section 3.3.
   - Thiết lập `ProjectSettings/ProjectVersion.txt` với `2022.3.62f3` (đã xác minh trên hệ thống local).
   - Thiết lập `Packages/manifest.json` chứa URP 14.0.12, Test Framework, Input System và Mathematics.
2. **Gỡ bỏ ràng buộc URP 12 & OpenXR trong `com.irt.osm2unity`:**
   - Trong `package.json`: bỏ ghim cứng URP 12.1.15 để project host tự cung cấp URP tương thích.
   - Tách/cô lập `ViveController.cs` và gỡ bỏ reference cứng tới `Unity.XR.OpenXR` trong `Runtime/OSM2Unity.asmdef`.
   - Bổ sung `"includePlatforms": ["Editor"]` trong `OSM2Unity.Editor.asmdef`.
3. **Chạy kiểm thử biên dịch bằng Unity batchmode:**
   - Thực thi `"C:\Program Files\Unity\Hub\Editor\2022.3.62f3\Editor\Unity.exe" -batchmode -quit -projectPath UnityProject -logfile compile.log`.
   - Kiểm tra log biên dịch đạt Exit Code 0, không có lỗi biên dịch C#.
4. **Bàn giao cho Agent B (`mapdata`) và Agent C:**
   - Chia sẻ tài liệu inventory này để Agent B hiện thực hóa `docs/CANONICAL_MODEL_SPEC.md`.

---
*Báo cáo được lập bởi Agent A (Platform & Upstream Port).*
