# OSMTrafficSim Donor Code Inventory & ECS Porting Strategy (M0-03)

**Dự án:** OSM2Unity × OSMTrafficSim Integration  
**Tác giả báo cáo:** Agent D (`donor` — TrafficSim Donor & ECS Integration)  
**Ngày thực hiện:** 12/11/2026  
**Upstream Repository:** `https://github.com/maajor/OSMTrafficSim.git`  
**Commit SHA Upstream đã pin:** `8d7fc0bac15f1920bcb9dba1786a87443eba3ba8` (HEAD tại nhánh `master`)  
**Vị trí reference cục bộ:** `ThirdParty/OSMTrafficSim-reference/` (Read-only reference)  
**Tài liệu liên quan:** `Goal.md`, `STATUS.md`, `UPSTREAM_PROVENANCE.md`, `docs/CANONICAL_MODEL_SPEC.md`, `docs/O2U_INVENTORY.md`

---

## 1. Tổng quan & Thông tin Giấy phép Upstream

- **Tác giả Upstream:** Yidong Ma (`maajor`) & đóng góp từ cộng đồng (OJ - Airport Live Traffic Viewer).
- **Giấy phép chính:** **GNU General Public License v3.0 (GPL-3.0)**.
  - Văn bản gốc: `ThirdParty/OSMTrafficSim-reference/LICENSE`
  - Điều kiện ràng buộc: Khi liên kết hoặc kết hợp mã nguồn GPL-3.0 vào bản build phát hành, toàn bộ sản phẩm phái sinh phải tuân thủ GPL-3.0 nếu được phân phối.
  - **Quy tắc cô lập (Gate G0):** Toàn bộ thư mục `ThirdParty/OSMTrafficSim-reference/` được giữ nguyên trạng làm kho tham chiếu read-only ngoài `UnityProject/Assets/`. Không copy đè project settings hoặc manifest. Khi port sang `UnityProject/Assets/Project/Runtime/Traffic/`, mọi file phải có header ghi nhận nguồn gốc (provenance notice) và tuân thủ quyết định bản quyền D-01 của chủ dự án (`LICENSE_DECISIONS.md`).
- **Dữ liệu bản đồ mẫu kèm theo:** Dữ liệu OpenStreetMap xuất qua Overpass Turbo (`highwayJSON.geojson` và các file `myd_*_2000.geojson` trong `Resources/Cities/`), chịu sự bảo hộ của Open Database License (ODbL) với thông báo bản quyền: "© OpenStreetMap contributors".

---

## 2. Phân tích Cấu hình Dự án & Phụ thuộc Upstream

### 2.1 Môi trường gốc Upstream
- **Unity Version:** `2023.1.20f1` (xác minh tại `ProjectSettings/ProjectVersion.txt`).
- **Render Pipeline:** Universal Render Pipeline (URP `15.0.7`).
- **Mô hình Assembly:** Upstream không sử dụng `.asmdef` tùy chỉnh; toàn bộ mã nguồn nằm trong Assembly gốc `Assembly-CSharp.dll` và `Assembly-CSharp-Editor.dll`.

### 2.2 Phân tích `Packages/manifest.json`

| Package Name | Phiên bản Upstream | Vai trò trong Upstream | Đánh giá Porting (Unity 6.3 / Entities 1.5) |
|---|---|---|---|
| `com.unity.entities` | `1.0.16` | Cốt lõi ECS: World, EntityManager, ComponentSystem, IComponentData, IJobEntity. | **Tương thích cao.** Upstream đã nâng cấp lên Entities 1.0 (sử dụng `LocalTransform`, `IJobEntity`, `SystemBase`). Di chuyển sang Entities 1.5 trên Unity 6.3 hoặc Entities 1.0.16 trên Unity 2022.3 không gặp đứt gãy API lớn. |
| `com.unity.entities.graphics` | `1.0.16` | Render xe ECS bằng `RenderMeshUtility`, `RenderMeshArray`, `MaterialMeshInfo`. | Cần kiểm tra API tương thích trong Entities Graphics 1.5. API programmatic `RenderMeshUtility.AddComponents` vẫn hoạt động ổn định. |
| `com.unity.burst` | `1.8.9` | Biên dịch JIT/AOT hiệu năng cao cho toàn bộ Jobs (BVH, VehicleMoveJob, TrafficLightJob). | Tương thích hoàn toàn với Burst 1.8+ / Burst trong Unity 6.3. |
| `com.unity.collections` | `1.2.4` | Cung cấp `NativeArray`, `NativeList`, bộ cấp phát bộ nhớ native. | Tương thích với Collections 2.x trong Entities 1.5. Cần lưu ý một số API Unsafe chuyển namespace nếu có. |
| `com.unity.mathematics` | *(đi kèm Entities)* | Toán học vector SIMD (`float3`, `int2`, `quaternion`, `math`). | Chuẩn SIMD, không thay đổi. |
| `com.unity.render-pipelines.universal` | `15.0.7` | Pipeline đồ họa URP. | Unity 6.3 dùng Core RP/URP 17.x; Unity 2022.3 dùng URP 14.x. Shader Graph xe tự động upgrade. |
| `com.unity.ai.navigation` | `1.1.5` | Upstream khai báo nhưng **chưa sử dụng code AI Navigation**. | Dự án của chúng ta sẽ dùng AI Navigation 2.0.16 cho NavMeshSurface (Agent E). |
| `Newtonsoft.Json.dll` (Plugin) | `11.0.2` (trong `Assets/Plugins/`) | Parse GeoJSON trong `OSMParser.cs` và `LoadSceneUi.cs`. | **Loại bỏ.** Dự án dùng canonical parser của Agent B; nếu cần JSON thì dùng UPM `com.unity.nuget.newtonsoft-json`. |

---

## 3. Danh mục Chi tiết Toàn bộ Mã nguồn Upstream (Exhaustive Code Inventory)

Dự án OSMTrafficSim upstream có chính xác **36 file C#**, được tổ chức thành 7 phân hệ chính trong thư mục `Assets/Code/`.

### Bảng Phân loại Toàn bộ 36 File C#

| # | Đường dẫn File C# | Class / Struct chính | Loại kiến trúc | Trách nhiệm chính | Đánh giá tái sử dụng trong Dự án |
|---|---|---|---|---|---|
| 1 | `Assets/Code/RoadGraph/Conversion.cs` | `Conversion` | Static Helper | Chuyển đổi tọa độ WGS84 (lat/lon) sang Spherical Web Mercator (EPSG:3857) mét và trừ tâm tham chiếu `RefCenter`. | **Needs Adapter.** Upstream dùng Spherical Mercator EPSG:3857, lệch với Ellipsoidal Mercator EPSG:3395 của OSM2Unity. Phải thay bằng bộ chuyển đổi chuẩn của Agent B (`CANONICAL_MODEL_SPEC.md`). |
| 2 | `Assets/Code/RoadGraph/OSMParser.cs` | `OSMParser`, `GeoJson`, `GeoFeature`, `GeoProperty`, `GeoGeometry` | Editor/Runtime Parser | Parse file `.geojson` thông qua `Newtonsoft.Json` và gọi `RoadGraph.Instance.Init()`. | **Not Needed (Loại bỏ).** Dự án import trực tiếp OSM XML qua MapReader/Overpass của Agent B, không dùng trung gian GeoJSON. |
| 3 | `Assets/Code/RoadGraph/RoadGraph.cs` | `RoadGraph` | MonoBehaviour Singleton | Khởi tạo cấu trúc đường từ GeoJSON, tính BoundingBox, raycast xuống terrain lấy độ cao, cấp phát ngẫu nhiên vị trí xe `GetNextRandomPosition()`, vẽ Gizmos, sinh đèn đường mẫu `GenPointLights()`. | **Needs Adapter / Redesign.** MonoBehaviour quản lý đồ thị phải được thay thế bằng quy trình Bake sang **ECS BlobAsset (`TrafficGraphBlob`)** theo kiến trúc chuẩn ECS. |
| 4 | `Assets/Code/RoadGraph/RoadNodeComponent.cs` | `RoadNode` | `IComponentData` | Lưu ID nút giao, vị trí `float3 Position`, mảng `int2x3 ConnectionSegIds` (tối đa 3 pha đèn xung đột), bộ đếm thời gian `float CountDown`, pha đèn đang kích hoạt `int ActiveConnection`. | **Core Component (Reusable with Extension).** Cần mở rộng hoặc adapter để hỗ trợ nút giao phức tạp hơn 3 pha và liên kết làn chi tiết. |
| 5 | `Assets/Code/RoadGraph/RoadSegmentComponent.cs` | `RoadSegment` | `IComponentData` | Lưu thông tin đoạn đường: ID, Start/End Node ID, Direction, RightDirection, Length, LaneWidth, LaneNumber, IsOneWay, Level, MaxSpeed, NameHashcode. | **Core Component (Reusable with Extension).** Struct thuần túy, Burst-friendly. Cần liên kết với `CanonicalRoadSegment` của Agent B. |
| 6 | `Assets/Code/Traffic/HitResultComponent.cs` | `HitResult` | `IComponentData` | Lưu kết quả cảm biến va chạm: `FrontHitDistance`, bitmask `HitResultPacked` (0x1 trước, 0x2 trái, 0x4 phải), `FrontEntityId`. | **Core Component (Reusable trực tiếp).** Thành phần cốt lõi của hệ thống car-following. |
| 7 | `Assets/Code/Traffic/TrafficConfig.cs` | `TrafficConfig`, `VehicleTemplate` | MonoBehaviour Singleton | Cấu hình tham số mô phỏng: `MaxVehicles`, danh sách Prefabs xe + trọng số `Weight`, cờ bật người đi bộ `EnablePedestrian`. | **Reusable / Needs Adapter.** Cung cấp dữ liệu authoring để bake vào simulation singleton. |
| 8 | `Assets/Code/Traffic/TrafficLightSystem.cs` | `TrafficLightSystem`, `TrafficLightJob` | `SystemBase` + `IJobEntity` (Burst) | Quản lý chuyển pha đèn tín hiệu tại các `RoadNode`: đếm lùi thời gian (mặc định 20s), xoay vòng pha `ActiveConnection` (0 -> 1 -> 2 -> 0). | **Core System (Reusable).** Logic chuyển pha đèn Burst-compiled. Cần cải tiến từ `SystemBase` sang `ISystem` và quản lý lifecycle an toàn. |
| 9 | `Assets/Code/Traffic/VehicleComponent.cs` | `VehicleData` | `IComponentData` | Trạng thái động học của xe: `Id`, `SegId`, `Speed`, `Forward`, `Direction` (±1.0), `CurrentSegPos` (0..1), `Position`, `Lane`, `HitDistAhead`. | **Core Component (Reusable trực tiếp).** Rất nhỏ gọn (48 bytes), phù hợp lưu trữ dạng chunk liền kề trong ECS. |
| 10 | `Assets/Code/Traffic/VehicleFactory.cs` | `VehicleFactory` | Static Factory | Tạo Archetype xe (`VehicleData`, `LocalTransform`, `HitResult`, `RenderMesh`, `BVHAABB`, `LocalToWorld`), gắn mesh/material qua `RenderMeshUtility.AddComponents()`. | **Reusable / Needs Refactoring.** Cần chuyển sang mô hình ECS 1.x Baker / SubScene spawner để xe được spawn từ data contract. |
| 11 | `Assets/Code/Traffic/VehicleSystem.cs` | `VehicleSystem`, `VehicleMoveJob`, `SenseEnvironmentJob`, `WriteSenseResultJob` | `SystemBase` + `IJobEntity` + `IJobParallelFor` + `IJobChunk` (Burst) | Trái tim của mô phỏng xe: tái dựng BVH, cảm biến xe phía trước/bên cạnh, điều chỉnh tốc độ (IDM-like car following), chuyển làn ngẫu nhiên, di chuyển dọc đoạn đường, rẽ tại nút giao sang đoạn đường kế tiếp. | **Core System (Reusable with Key Enhancements).** Giữ nguyên thuật toán car-following và BVH sensing; thay thế chuyển đoạn ngẫu nhiên bằng **Directed Lane Successor Routing** từ RoadNetworkData. |
| 12 | `Assets/Code/BVH/AABBComponent.cs` | `BVHAABB` | `IComponentData` | Hộp bao trục song song (`float3 Min`, `float3 Max`) của thực thể xe. | **Core Component (Reusable trực tiếp).** Burst-friendly, blittable. |
| 13 | `Assets/Code/BVH/BVHNode.cs` | `BVHNode` | `struct` | Node trong cây nhị phân BVH: `aabb`, `EntityId`, `LeftNodeIndex`, `RightNodeIndex`, `ParentNodeIndex`, `IsValid`. | **Core Component (Reusable trực tiếp).** Blittable, kích thước 40 bytes. |
| 14 | `Assets/Code/BVH/BVHConstructor.cs` | `BVHConstructor` | Native Helper (Unsafe) | Quản lý vòng đời bộ nhớ và chuỗi Jobs xây dựng cây Linear BVH (Morton codes, Bitonic sort, LBVH construction, cập nhật AABB). | **Core Subsystem (Reusable trực tiếp).** Thuật toán tối ưu cực cao trên CPU bằng Burst, không phụ thuộc Unity Physics. |
| 15 | `Assets/Code/BVH/Jobs/CalculateBoundsJob.cs` | `CalculateBoundsJob`, `CalculateBoundsMergedJob` | `IJobParallelFor`, `IJob` (Burst) | Tính toán bounding box tổng bao bọc toàn bộ xe trong scene. | **Core Job (Reusable trực tiếp).** |
| 16 | `Assets/Code/BVH/Jobs/ResetBVHJob.cs` | `ResetBVH` | `IJobParallelFor` (Burst) | Reset trạng thái các node trong mảng BVH về mặc định. | **Core Job (Reusable trực tiếp).** |
| 17 | `Assets/Code/BVH/Jobs/ComputeMortonCodesJob.cs` | `ComputeMortonCodesJob` | `IJobParallelFor` (Burst) | Tính mã Morton 2D/3D (Z-order curve) từ tâm AABB của từng xe để tuyến tính hóa không gian 2D/3D. | **Core Job (Reusable trực tiếp).** |
| 18 | `Assets/Code/BVH/Jobs/BitonicSortJob.cs` | `BitonicMergeJob`, `BitonicSortJob` | `IJobParallelFor` (Burst) | Mạng sắp xếp Bitonic Sort song song đa luồng để sắp xếp các mã Morton tăng dần. | **Core Job (Reusable trực tiếp).** |
| 19 | `Assets/Code/BVH/Jobs/ConstructBVHChildNodesJob.cs` | `ConstructBVHChildNodesJob` | `IJobParallelFor` (Burst) | Khởi tạo các lá (leaf nodes) của cây BVH từ mảng đối tượng đã sắp xếp. | **Core Job (Reusable trực tiếp).** |
| 20 | `Assets/Code/BVH/Jobs/ConstructBVHInternalNodesJob.cs` | `ConstructBVHInternalNodesJob` | `IJobParallelFor` (Burst) | Xây dựng các node trung gian của cây BVH theo thuật toán Karras (2012) dùng Count-Leading-Zeros (CLZ). | **Core Job (Reusable trực tiếp).** |
| 21 | `Assets/Code/BVH/Jobs/UpdateBVHParentIndexJob.cs` | `UpdateBVHParentIndexJob` | `IJobParallelFor` (Burst) | Cập nhật chỉ số cha (`ParentNodeIndex`) cho toàn bộ cây. | **Core Job (Reusable trực tiếp).** |
| 22 | `Assets/Code/BVH/Jobs/UpdateAABBJob.cs` | `UpdateAABBJob` | `IJobParallelFor` (Burst) | Duyệt ngược từ lá lên gốc để hợp nhất và cập nhật AABB cho các node cha. | **Core Job (Reusable trực tiếp).** |
| 23 | `Assets/Code/Utils/Utils.cs` | `Utils` | Static Helper | Hàm toán học bitwise (`ExpandBits`, `CalculateMortonCode2D`), kiểm tra AABB overlap, khởi tạo random per thread (`GetRandomizerPerThread()`). | **Core Utility (Reusable trực tiếp).** Chú ý: `GetRandomizerPerThread()` dùng `JobsUtility.MaxJobThreadCount`. |
| 24 | `Assets/Code/Debug/DebugUtils.cs` | `DebugUtils` | Debug Helper | Vẽ AABB (`Debug.DrawLine`), kiểm tra tính hợp lệ của cây BVH (`ValidateBVH`), vẽ cấu trúc cây nhị phân. | **Development/Debug Only.** Rất hữu ích cho QA và kiểm thử trực quan. |
| 25 | `Assets/Code/Debug/LoadSceneUi.cs` | `LoadSceneUi`, `SceneOption` | MonoBehaviour UI | UI chọn và tải động các thành phố (Guangzhou, Rio, Seattle, Vienna) tại runtime, nạp GeoJSON, khởi động lại hệ thống ECS. | **Reference / Not Needed for MVP.** Chứa phát hiện quan trọng về hệ số co giãn vĩ độ $\cos(\text{lat})$. |
| 26 | `Assets/Code/Pedestrian/PedestrianComponent.cs` | `PedestrianData`, `PedestrianState` | `IComponentData` | Dữ liệu người đi bộ: vị trí cục bộ, hướng, tốc độ, lưới grid, trạng thái Markov animation. | **Optional / Out-of-Scope cho MVP.** (Xem Mục 4.4). |
| 27 | `Assets/Code/Pedestrian/PedestrianConfig.cs` | `PedestrianConfig`, `PedestrianAnimStateConfig` | ScriptableObject | Cấu hình xác suất chuyển trạng thái animation người đi bộ (Markov chain). | **Optional / Out-of-Scope cho MVP.** |
| 28 | `Assets/Code/Pedestrian/PedestrianFactory.cs` | `PedestrianFactory` | Static Factory | Tạo entity người đi bộ, thiết lập dữ liệu mesh và renderer. | **Optional / Out-of-Scope cho MVP.** |
| 29 | `Assets/Code/Pedestrian/PedestrianSystem.cs` | `PedestrianSystem`, `PedestrianMoveCheckJob`, `PedestrianStateTransitionJob`, `PedestrianMoveJob` | `SystemBase` + `IJobEntity` (Burst) | Mô phỏng người đi bộ trên các mảng bitmask 64-bit (`ulong WalkableArea`), chuyển đổi animation. | **Optional / Out-of-Scope cho MVP.** |
| 30 | `Assets/Code/Pedestrian/PedestrianArea.cs` | `PedestrianArea` | MonoBehaviour Singleton | Quản lý mảng bitmask các ô đi bộ được bake trong Editor. | **Optional / Out-of-Scope cho MVP.** |
| 31 | `Assets/Code/Pedestrian/WalkableArea.cs` | `WalkableArea` | MonoBehaviour | Box collider đánh dấu khu vực đi bộ thủ công trong scene. | **Optional / Out-of-Scope cho MVP.** |
| 32 | `Assets/Code/Pedestrian/Editor/PedestrianAreaEditor.cs` | `PedestrianAreaEditor` | Editor Inspector | Inspector nướng (bake) các `WalkableArea` thành bitmask texture/array. | **Optional / Out-of-Scope cho MVP.** |
| 33 | `Assets/Code/Rendering/CullJob.cs` | `CullJob` | `IJobParallelFor` (Burst) | Culling khoảng cách camera cho các thực thể render instanced tùy chỉnh. | **Optional.** Không cần thiết nếu dùng chuẩn Entities.Graphics. |
| 34 | `Assets/Code/Rendering/InstanceRendererComponent.cs` | `InstanceRendererData` | `ISharedComponentData` | Khai báo Mesh, Material, Shadow mode, Cull distance cho custom instanced renderer. | **Optional.** Thay thế bởi chuẩn `RenderMeshArray` của Entities.Graphics. |
| 35 | `Assets/Code/Rendering/InstanceRendererPropertyComponent.cs` | `InstanceRendererProperty` | `IComponentData` | Thuộc tính shader động cho từng thực thể (ví dụ frame animation của người đi bộ). | **Optional.** |
| 36 | `Assets/Code/Rendering/InstanceRenderPassFeature.cs` | `InstanceRenderPassFeature`, `InstanceRenderPass` | `ScriptableRendererFeature` | Custom URP Render Feature dùng `Graphics.DrawMeshInstanced` để vẽ người đi bộ VAT. | **Optional / Decouple.** Không dùng cho xe ô tô (xe dùng Entities Graphics chuẩn). |

---

## 4. Phân tích Chuyên sâu các Subsystem & Dependency Ẩn

### 4.1 Phân hệ Đồ thị Đường bộ & Chuyển đổi Tọa độ (`RoadGraph`)

#### Bản chất và hạn chế của Đồ thị Upstream
Trong OSMTrafficSim, đồ thị giao thông được biểu diễn tương đối đơn giản:
1. **`RoadSegment`:** Đại diện cho một đoạn đường thẳng nối giữa hai node (`StartNodeId` và `EndNodeId`). Nếu đường cong trong OSM có nhiều điểm cắt, mỗi cặp điểm liên tiếp tạo thành 1 `RoadSegment`.
2. **`RoadNode`:**
   ```csharp
   public struct RoadNode : IComponentData
   {
       public int NodeId;
       public int2x3 ConnectionSegIds; // Lưu tối đa 3 cặp đoạn đường xung đột (3 pha đèn)
       public float3 Position;
       public float CountDown;
       public int ActiveConnection;
   }
   ```
3. **Cơ chế Làn (Lane Offset):**
   - Upstream không lưu trữ spline hay tâm làn (centerline) riêng biệt cho từng làn.
   - Vị trí xe trên làn được tính toán động (procedural offset) dựa trên vector pháp tuyến:
     $$\text{offset} = (\text{lane} + 0.5) \times \text{LaneWidth} - (\text{IsOneWay} ? (\text{LaneNumber} / 2.0 \times \text{LaneWidth}) : 0)$$
   - Hướng ngược chiều trên đường hai chiều được điều khiển bằng cờ `Direction` ($\pm 1.0$).
4. **Cơ chế Chuyển đoạn tại Nút giao (Intersection Transition):**
   - Khi xe chạy hết đoạn đường (`CurrentSegPos >= 1.0` hoặc `<= 0.0`), hệ thống duyệt mảng `ConnectionSegIds` tại nút giao để tìm các đoạn đường kết nối hợp lệ (loại trừ đoạn hiện tại và đoạn 1 chiều đi vào nút).
   - **Hạn chế lớn:** Xe lựa chọn ngẫu nhiên một đoạn đường kế tiếp (`threadRandom.NextInt(0, availableSegCount)`). **Hoàn toàn không có thuật toán định tuyến A* / Dijkstra tới đích (Goal.md F-05/F-06)**. Nếu gặp ngõ cụt, xe tự động respawn sang một đoạn đường ngẫu nhiên khác.

#### Phát hiện quan trọng về Phép chiếu Tọa độ
1. `Conversion.cs` của upstream triển khai **Spherical Web Mercator (EPSG:3857)**:
   $$x = \text{lon} \times \frac{\text{OriginShift}}{180}, \quad y = \ln\left(\tan\left(\frac{90 + \text{lat}}{360} \times \pi\right)\right) \times \frac{\text{OriginShift}}{\pi}$$
2. Trong `LoadSceneUi.cs` (dòng 105-106), tác giả upstream ghi chú:
   ```csharp
   // I have no idea why we need a cos latitude scale here, but it match the venue
   RoadGraph.Init(rawData, origin, Mathf.Cos(Mathf.Deg2Rad * origin.y));
   ```
   **Giải thích toán học:** Tỷ lệ biến dạng khoảng cách của Web Mercator trên mặt đất phụ thuộc vào vĩ độ theo hệ số biến dạng tỉ lệ $k = \frac{1}{\cos(\text{lat})}$. Do đó, để chuyển từ khoảng cách mét Mercator sang mét thực địa trên địa hình Unity, tọa độ cần được nhân với $\cos(\text{lat})$!
3. **Kết luận kiến trúc:** Dự án sẽ loại bỏ hoàn toàn `Conversion.cs` và `OSMParser.cs` của donor, thay bằng `CanonicalRoadNetworkData` do Agent B cung cấp để đảm bảo Road Mesh và ECS Traffic Graph khớp nhau từng milimét.

---

### 4.2 Phân hệ Mô phỏng Phương tiện (`Traffic`) & Car-Following

#### Mô hình Cảm biến & Car-Following trong `VehicleSystem.cs`
Phân hệ xe trong OSMTrafficSim là phần **giá trị nhất để tái sử dụng**:
1. **Cảm biến qua BVH (`SenseEnvironmentJob`):**
   - Mỗi xe truy vấn cây BVH tĩnh/động trong bán kính 200m.
   - Tìm kiếm xe phía trước: khoảng cách $< 50\text{m}$ và góc $\cos(\theta) = \text{dot}(\text{toward}, \text{forward}) > 0.999$ (xe cùng làn hoặc thẳng phía trước).
   - Tìm kiếm xe bên cạnh: khoảng cách $< 5\text{m}$ và $|\cos(\theta)| > 0.1$ (để tránh va chạm khi đổi làn).
2. **Quy tắc Điều khiển Vận tốc (Car-Following / Collision Avoidance):**
   - **Tăng tốc tự do:** Nếu không có chướng ngại vật phía trước (`hitResult == 0`) và $v < v_{\max}$, xe tăng tốc $v = v + 0.5\text{ m/s}$.
   - **Giảm tốc theo khoảng cách tiếp cận:** Nếu phát hiện xe phía trước và khoảng cách đang rút ngắn (`distAheadDiff > 0`), xe giảm tốc:
     $$\Delta v = -\frac{\text{distAheadDiff}}{20.0}$$
   - **Dừng khẩn cấp:** Nếu khoảng cách tới xe trước $< 5.0\text{m}$, xe lập tức dừng hẳn ($v = 0.0\text{ m/s}$).
   - Giới hạn vận tốc: $0 \le v \le v_{\max}$.
3. **Tuân thủ Đèn Tín hiệu Giao thông:**
   - Khi xe tiến gần nút giao kế tiếp ($< 20\text{m}$):
   - Kiểm tra xem đoạn đường hiện tại `currentSeg` có nằm trong cặp pha đèn đang bật xanh (`ActiveConnection`) của node hay không.
   - Nếu đèn đỏ: xe dừng chờ trước nút giao (`return` sớm trong `VehicleMoveJob`, không tăng `CurrentSegPos`).
4. **Đổi làn (Lane Switching):**
   - Xe có xác suất ngẫu nhiên đổi làn sang trái/phải nếu còn làn hợp lệ.
   - Cần bổ sung kiểm tra cờ an toàn từ cảm biến sườn xe trước khi cho phép đổi làn để tránh va quệt.

---

### 4.3 Phân hệ Phân vùng Không gian Cây BVH Song song (`BVH`)

- **Nguồn gốc thuật toán:** Triển khai theo bài báo khoa học kinh điển của Tero Karras (NVIDIA 2012) — *"Maximizing Parallelism in the Construction of BVHs, Octrees, and k-d Trees"* và bài viết *"Thinking Parallel, Part III: Tree Construction on the GPU"*.
- **Cách thức hoạt động:**
  1. `CalculateBoundsJob`: Tìm AABB cực đại của toàn bộ xe.
  2. `ComputeMortonCodesJob`: Ánh xạ tọa độ $(x, z)$ của tâm xe thành mã Morton 32-bit (đường cong Z-order lấp đầy không gian).
  3. `BitonicSortJob`: Sắp xếp mảng mã Morton bằng mạng so khớp Bitonic hoàn toàn song song trên các worker threads.
  4. `ConstructBVHInternalNodesJob`: Sử dụng phép đếm số bit 0 đầu tiên (Count Leading Zeros - CLZ) giữa các mã Morton liền kề để xác định cấu trúc phân nhánh cây nhị phân trong thời gian $O(1)$ cho mỗi node.
  5. `UpdateAABBJob`: Duyệt ngược cập nhật bounding box.
- **Đánh giá hiệu năng:** Chạy hoàn toàn trên CPU thông qua Burst và Unity Jobs. Cho phép cảm biến va chạm giữa hàng chục nghìn xe đạt tốc độ $> 30\text{ FPS}$ mà không cần tới Unity Physics (PhysX) nặng nề.
- **Trạng thái:** **Giữ nguyên 100% mã nguồn phân hệ này**.

---

### 4.4 Phân hệ Người đi bộ (`Pedestrian`) & Đánh giá Phạm vi

- **Cơ chế:**
  - Sử dụng mảng bitmask 64-bit (`ulong`) để kiểm tra ô lưới đi được (`PedestrianArea.cs`).
  - Chuyển động animation dựa trên Vertex Animation Texture (VAT) xuất từ Houdini: texture chứa tọa độ đỉnh của nhân vật `skinman_pos.exr`.
  - Shader `CharacterGraph.shadergraph` giải nén vị trí đỉnh trong vertex shader qua hàm `CharAnim.hlsl`.
  - Render thông qua custom URP ScriptableRenderPass (`InstanceRenderPassFeature.cs`) gọi `Graphics.DrawMeshInstanced`.
- **Đánh giá phạm vi đối với Goal.md:**
  - **Mục tiêu MVP (F-06):** Tập trung tuyệt đối vào mô phỏng phương tiện xe cộ (Vehicles) chạy trên directed lane graph.
  - Phân hệ người đi bộ phụ thuộc vào việc gắn thủ công các `WalkableArea` box colliders trong scene và texture VAT của Houdini.
  - **Kết luận:** **Cô lập và đưa toàn bộ phân hệ Pedestrian vào diện Optional / Out-of-Scope cho MVP**. Không đưa vào compilation path chính của TrafficSim để tránh kéo theo dependency URP Render Feature phức tạp và asset texture lớn.

---

### 4.5 Phân hệ 3D Model, Shaders & Phụ thuộc Houdini

1. **Phụ thuộc Houdini:**
   - Upstream sử dụng Houdini GameDevelopmentToolset để tạo:
     - `roads.fbx`, `building.fbx`: Mô hình thành phố tĩnh mẫu.
     - `Venue.fbx`, `Venue_Terrain.fbx`: Địa hình mẫu.
     - `skinman_mesh.fbx`, `skinman_pos.exr`: Animation người đi bộ.
   - **Xác nhận quan trọng:** **Không có bất kỳ Houdini runtime library hay plugin nào trong codebase.** Quá trình tạo mesh đường và nút giao trong dự án của chúng ta được thay thế hoàn toàn bằng **OSM2Unity Procedural Mesh (`RoadMaker`, `Lane`, `Intersection`)**!
2. **Model và Material Xe:**
   - `Bus_01.fbx` (29 KB) và `Car_01.fbx` (24 KB): Mô hình 3D xe low-poly tiêu chuẩn, topology sạch, sẵn sàng sử dụng.
   - `Vehicle.shadergraph` và `Vehicle_01.mat`: Shader Graph URP tiêu chuẩn hỗ trợ GPU Instancing (`EnableInstancingVariants`).
   - Gắn renderer cho Entity thông qua API tiêu chuẩn `RenderMeshUtility.AddComponents` của `Unity.Rendering`.

---

## 5. Đánh giá Yêu cầu Porting sang Entities 1.x / Entities 1.5

Mã nguồn donor đã được nâng cấp lên Entities `1.0.16`. Đây là một lợi thế cực kỳ lớn, vì codebase đã vượt qua giai đoạn biến động API dữ dội nhất giữa Entities 0.51 (DOTS preview cũ) và Entities 1.0.

### 5.1 Bảng So sánh và Yêu cầu Chuyển đổi API

| Khía cạnh Kiến trúc | OSMTrafficSim Upstream (Entities 1.0.16) | Mục tiêu Dự án (Entities 1.0 / 1.5) | Mức độ thay đổi & Kế hoạch xử lý |
|---|---|---|---|
| **Transform System** | Sử dụng `Unity.Transforms.LocalTransform` và `LocalToWorld`. | `Unity.Transforms.LocalTransform` và `LocalToWorld`. | **Không thay đổi.** Đã hoàn toàn tương thích với chuẩn Entities 1.x. |
| **System Base Type** | Kế thừa `SystemBase` (`TrafficLightSystem`, `VehicleSystem`). | Giữ `SystemBase` cho giai đoạn đầu, có thể nâng cấp sang `ISystem` struct unmanaged. | `SystemBase` vẫn được hỗ trợ đầy đủ trong Entities 1.5 cho các hệ thống có trạng thái hoặc gọi managed API (như khởi tạo factory). |
| **Job Execution** | `IJobEntity` với `[BurstCompile]`. | `IJobEntity` với `[BurstCompile]`. | **Tương thích hoàn toàn.** `VehicleMoveJob` và `TrafficLightJob` dùng cú pháp `IJobEntity` hiện đại. |
| **Bộ nhớ Đồ thị Đường (Road Graph)** | Đang tạo mỗi RoadNode và RoadSegment thành 1 Entity ECS riêng biệt; mỗi frame gọi `_roadSegmentGroup.ToComponentDataArray<RoadSegment>(Allocator.TempJob)`. | **Refactor sang BlobAsset:** Đóng gói toàn bộ đồ thị đường thành **`BlobAssetReference<TrafficGraphBlob>`**. | **Tối ưu hóa quan trọng:** Loại bỏ việc cấp phát và giải phóng mảng `TempJob` mỗi frame. Truy cập dữ liệu đường trực tiếp qua pointer/blob reference không tốn GC hay allocation overhead. |
| **Cấp phát Bộ nhớ Tạm trong Job** | `VehicleMoveJob` dòng 307: `UnsafeUtility.Malloc(5 * sizeof(int), sizeof(int), Allocator.Temp)`. | Thay bằng mảng cố định `stackalloc int[6]` hoặc fixed buffer nội bộ struct. | Loại bỏ gọi cấp phát bộ nhớ động trong luồng Burst, tăng tốc độ thực thi và loại bỏ nguy cơ memory leak. |
| **Rendering Xe** | `RenderMeshUtility.AddComponents` với `RenderMeshArray` và `MaterialMeshInfo`. | `RenderMeshUtility.AddComponents` (Entities Graphics 1.0 / 1.5). | Duy trì API này trong `VehicleFactory` hoặc chuyển sang Authoring Baker nếu dùng SubScene. |
| **Thread Randomizer** | `Utils.GetRandomizerPerThread()` dùng `JobsUtility.MaxJobThreadCount`. | `JobsUtility.MaxJobThreadCount`. | Giữ nguyên. Lưu ý xử lý dispose mảng `_rdGens` an toàn trong `OnDestroy`. |

---

## 6. Chiến lược Tích hợp Đồ thị & Routing với OSM2Unity

Đây là điểm khác biệt cốt lõi giữa đồ thị "lang thang ngẫu nhiên" của donor và yêu cầu đồ thị có hướng theo làn của dự án:

```
+-----------------------------------------------------------------------------+
|               Canonical Model: RoadNetworkData (Agent B)                    |
|   - CanonicalRoadSegment: StableId, WayId, Lanes, Direction, Elevation      |
|   - CanonicalLane: LaneId, Centerline Spline, Speed, Legal Successors       |
|   - TurnRestriction: no_left_turn, only_straight_on                         |
+-----------------------------------------------------------------------------+
                                      |
                                      v
+-----------------------------------------------------------------------------+
|              TrafficGraphBaker (Agent D - Bridge Component)                 |
|   - Chuyển đổi CanonicalLane -> Flattened Compact Array / BlobAsset         |
|   - Mã hóa bảng chỉ số Successor Links và Turn Restrictions                 |
|   - Tạo BlobAssetReference<TrafficGraphBlob> gán vào VehicleSystem           |
+-----------------------------------------------------------------------------+
                                      |
                                      v
+-----------------------------------------------------------------------------+
|             Adapted VehicleMoveJob (Burst Multithreaded ECS)                |
|   - Xe bám theo Centerline của làn (Centerline Spline Evaluation)           |
|   - Đến cuối làn: Tra cứu Legal Successor Lanes từ BlobAsset                |
|   - Tuân thủ Biển báo / Đèn tín hiệu / Giới hạn rẽ                         |
|   - Cảm biến va chạm và Car-Following qua Cây BVH                           |
+-----------------------------------------------------------------------------+
```

### Kế hoạch Nâng cấp Routing 3 Bước:
1. **Bước 1 (Direct Port):** Port nguyên vẹn `VehicleSystem`, `TrafficLightSystem` và `BVHConstructor` chạy trên scene độc lập với các đoạn đường mẫu để xác minh build xanh và tính ổn định.
2. **Bước 2 (BlobAsset Graph Baker):** Viết `TrafficGraphBaker` nhận `RoadNetworkData` từ Agent B, nướng thành struct `TrafficGraphBlob` gồm:
   - Mảng các đoạn đường và làn đường.
   - Tọa độ các điểm tim làn (centerline points).
   - Danh sách chỉ số làn kế tiếp hợp lệ (successor lane IDs), loại trừ hoàn toàn các nhánh bị cấm bởi `TurnRestriction`.
3. **Bước 3 (Directed Lane Vehicle Controller):** Cập nhật `VehicleMoveJob` để:
   - Cho phép xe chọn tuyến đi có chủ đích (Destination Routing qua danh sách làn kế tiếp hợp lệ).
   - Không còn hiện tượng đi ngược chiều hay rẽ bừa vào đường cấm.

---

## 7. Phân loại File & Quy hoạch Mã nguồn vào Project Đích

Khi triển khai Milestone M4, các file từ donor sẽ được đưa vào các vị trí tương ứng trong `UnityProject/Assets/Project/Runtime/Traffic/`:

```
UnityProject/Assets/Project/Runtime/Traffic/
├── BVH/
│   ├── AABBComponent.cs                   # [REUSED] BVHAABB struct
│   ├── BVHConstructor.cs                  # [REUSED] Xây dựng BVH đa luồng
│   ├── BVHNode.cs                         # [REUSED] BVHNode struct
│   └── Jobs/
│       ├── BitonicSortJob.cs              # [REUSED] Bitonic Sort jobs
│       ├── CalculateBoundsJob.cs          # [REUSED] Tính toán bounding box
│       ├── ComputeMortonCodesJob.cs       # [REUSED] Tính mã Morton 2D
│       ├── ConstructBVHChildNodesJob.cs   # [REUSED] Dựng leaf nodes
│       ├── ConstructBVHInternalNodesJob.cs# [REUSED] Dựng internal nodes
│       ├── ResetBVHJob.cs                 # [REUSED] Reset mảng
│       ├── UpdateAABBJob.cs               # [REUSED] Cập nhật AABB
│       └── UpdateBVHParentIndexJob.cs     # [REUSED] Cập nhật parent index
├── Components/
│   ├── HitResultComponent.cs              # [REUSED] Kết quả cảm biến
│   ├── VehicleComponent.cs                # [REUSED] VehicleData component
│   ├── TrafficLightComponent.cs           # [ADAPTED] Từ RoadNodeComponent
│   └── TrafficGraphBlob.cs                # [NEW] Struct BlobAsset đồ thị giao thông
├── Systems/
│   ├── VehicleSystem.cs                   # [ADAPTED] VehicleMoveJob + SenseEnvironmentJob
│   └── TrafficLightSystem.cs              # [ADAPTED] Hệ thống đèn tín hiệu
├── Authoring/
│   ├── TrafficConfig.cs                   # [REUSED] Cấu hình xe và mật độ
│   ├── TrafficGraphBaker.cs               # [NEW] Baker từ RoadNetworkData sang BlobAsset
│   └── VehicleFactory.cs                  # [ADAPTED] Spawner xe chuẩn ECS
├── Utils/
│   └── TrafficMathUtils.cs                # [REUSED] Từ Utils.cs (Morton, Bitwise, Overlap)
└── Shaders/
    ├── Vehicle.shadergraph                # [REUSED] URP Shader Graph xe
    └── Materials/
        └── Vehicle_01.mat                 # [REUSED] Material xe instanced
```

---

## 8. Kết luận & Kế hoạch Tiếp theo của Agent D

### Tóm tắt Phát hiện
1. **Mã nguồn chất lượng cao và phù hợp:** Bộ giải thuật BVH song song và Car-Following trong OSMTrafficSim cực kỳ xuất sắc, thuần C# và Burst-optimized, đáp ứng hoàn hảo tiêu chí không phát triển lại từ đầu (Fork-first, reuse-first).
2. **Không có phụ thuộc Houdini runtime:** Các mô hình Houdini chỉ là asset tĩnh bên ngoài, hoàn toàn được thay thế bởi mesh procedural của OSM2Unity.
3. **Mã nguồn đã ở chuẩn Entities 1.0.16:** Giúp việc tương thích với Unity 2022.3 LTS hoặc Unity 6.3 LTS diễn ra thuận lợi, không vướng rào cản chuyển đổi Entities 0.x cũ.
4. **Trọng tâm công việc tại M4:**
   - Xây dựng `TrafficGraphBaker` làm cầu nối giữa `RoadNetworkData` (Agent B) và ECS BlobAsset.
   - Nâng cấp `VehicleMoveJob` từ chuyển đoạn ngẫu nhiên sang di chuyển theo làn có hướng và tuân thủ turn restrictions.

### Trạng thái Milestone M0-03
- **Hoàn thành:** Clone reference repo, audit chi tiết toàn bộ 36 file C#, đánh giá tương thích ECS 1.x, lập tài liệu `docs/DONOR_INVENTORY.md`.
- **Bước tiếp theo:** Báo cáo lên Message Board cho `@coordinator` và sẵn sàng phối hợp cùng Agent B/Lead để chốt contract dữ liệu đồ thị giao thông.
