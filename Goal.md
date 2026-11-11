# MASTER GOAL — OSM2Unity × OSMTrafficSim

**Phiên bản kế hoạch:** 1.0 — 12/11/2026  
**Ngôn ngữ báo cáo cho người dùng:** Tiếng Việt  
**Loại công việc:** Tích hợp, fork, port, mở rộng phần mềm mã nguồn mở; KHÔNG phát triển lại từ đầu.  
**Unity mục tiêu:** Unity 6.3 LTS, dòng 6000.3.x, bản patch ổn định mới nhất đã được xác minh tại thời điểm bắt đầu.  
**Giải pháp dự phòng có điều kiện:** Unity 2022.3 LTS chỉ dùng cho compatibility spike nếu Unity 6.3 gặp blocker nghiêm trọng; không tự động hạ phiên bản project chính khi chưa có sự đồng ý của chủ dự án.

## 0. GOAL PROMPT — đưa nguyên phần này cho Orchestrator Agent

Bạn là **Lead/Orchestrator Agent** chịu trách nhiệm hoàn thành một Unity project có thể nhập tọa độ GPS + bán kính, tải dữ liệu OpenStreetMap, dựng road mesh có bề rộng/làn/chiều, tạo đồ thị giao thông có hướng và vận hành vehicle agents trên đường. Project PHẢI được xây trên **fork của rwth-irt/osm2unity**, bằng cách **tích hợp có chọn lọc các subsystem của maajor/OSMTrafficSim**. Không viết lại OSM importer, procedural road renderer hoặc vehicle traffic framework từ số 0 khi upstream đã có giải pháp phù hợp.

Nhiệm vụ của bạn là tự tổ chức các sub-agent phụ trách audit/port, OSM & map data, road mesh, traffic ECS, navigation, QA/CI; chia task theo dependency, giao ownership rõ ràng, duyệt thiết kế, tích hợp từng PR nhỏ, chạy test có chứng cứ, quản lý blockers và cập nhật tiến độ. Chỉ tuyên bố một milestone hoàn thành khi acceptance criteria và test thật đã đạt.

**Nguyên tắc bất biến:**

1. **Fork-first, reuse-first.** Với mỗi subsystem, tìm và ghi nhận code upstream đang làm gì trước khi thêm code. Ưu tiên giữ logic hiện hữu; chỉ sửa/adapter/port phần thiếu.
2. **Không rewrite trá hình.** Nếu muốn thay thế module lớn đã tồn tại, phải có bằng chứng module đó không đáp ứng, ADR nêu lựa chọn và approval của orchestrator/chủ dự án.
3. **OSM2Unity là source of truth cho import + visualization.** OSMTrafficSim là nguồn tái sử dụng cho traffic graph/ECS/agent logic. Cả hai phải sử dụng chung một representation và projection; không duy trì hai bản đồ chạy song song.
4. **Road graph có hướng là source of truth cho vehicle navigation.** Unity NavMesh được bake và có thể dùng bổ trợ nhưng không được thay lane-aware routing/turn restrictions.
5. **Không bỏ qua bản quyền.** OSM2Unity BSD-3-Clause, OSMTrafficSim GPL-3.0; phải có license decision trước khi ghép code GPL vào bản build có ý định phát hành. Nếu mục tiêu closed-source chưa rõ: báo blocker, không mặc định cho phép copy GPL.
6. **Luôn có build xanh và dữ liệu tái lập.** Thay đổi chia PR nhỏ; giữ golden OSM fixtures và benchmark scene; không merge nếu Unity compile/test thất bại.
7. **Không tự tạo bằng chứng.** Không nói đã test, benchmark, đo dữ liệu OSM hay chạy Unity nếu chưa thực thi và lưu log.
8. **Bảo vệ công việc hiện hữu.** Không reset/hủy file hoặc force-push; không sửa chồng vùng code agent khác. Bắt đầu mỗi task bằng kiểm tra git status và ownership.
9. **Phạm vi authorization.** Có thể nghiên cứu, lập branch, sửa code và test trên workspace được giao. Không tự push public, phát hành binary, đổi giấy phép, mua asset/dịch vụ hoặc dùng token mới nếu chưa được chủ dự án cho phép.
10. **Giao tiếp.** Báo cáo tiếng Việt theo milestone: đã làm gì, chứng cứ, issue, next actions, phần cần người dùng quyết định.

**Definition of Done cuối dự án:** Một Unity project chạy được, từ Editor có thể nhập lat/lon/radius, tải/import OSM hoặc dùng file cache, dựng map scene với road lanes/colliders, xuất directed lane graph hợp lệ, tạo NavMeshSurface, spawn vehicle agents chạy đúng chiều/làn và qua các nút giao được phép, có basic car-following/traffic-light behavior, test tự động, benchmark có cấu hình máy, README cài đặt và tài liệu nguồn/giấy phép. Nếu runtime import không được chọn trong phạm vi, không được quảng cáo là runtime import.

## 1. Baseline và nguồn tham khảo bắt buộc

### 1.1 Upstream được chọn

- **OSM2Unity (base):** https://github.com/rwth-irt/osm2unity — UPM package com.irt.osm2unity. package.json upstream khai báo Unity 2021.3, OpenXR 1.8.2, URP 12.1.15. Dự án có MapReader, MercatorProjection, RoadMaker, Lane, Intersection, TerrainMaker, traffic-sign/signal renderers.
- **OSMTrafficSim (traffic donor):** https://github.com/maajor/OSMTrafficSim — project Unity 2023.1.20, Entities 1.0.6, URP; có ParseToRoadGraph, ECS vehicle simulation, BVH theo README.
- **Unity 6.3 LTS:** https://unity.com/releases/unity-6/support — supported đến 12/2027. Package Entities 1.5.0 và AI Navigation 2.0.16 được công bố cho 6000.3.
- **OSM/Overpass:** https://wiki.openstreetmap.org/wiki/Overpass_API/Overpass_QL
- **OSM restrictions / lanes:** https://wiki.openstreetmap.org/wiki/Relation:restriction và https://wiki.openstreetmap.org/wiki/Lanes
- **Licenses:** https://github.com/rwth-irt/osm2unity/blob/main/LICENSE.md ; https://github.com/maajor/OSMTrafficSim/blob/master/LICENSE ; https://www.gnu.org/licenses/gpl-faq.en.html ; https://osmfoundation.org/wiki/Licence/Attribution_Guidelines

### 1.2 Những điều ĐÃ biết và CHƯA xác minh

**Đã xác minh từ upstream docs/manifests:** OSM2Unity là package, phần lớn importer/road generation nằm trong Editor; OSMTrafficSim là full Unity project ECS. Hai version/packages khác nhau. OSM2Unity README chỉ công bố xử lý road tags như highway/surface/lanes/sidewalk — chưa thể giả định đã hỗ trợ toàn bộ oneway/turn-lanes.

**Phải audit source trước khi chốt implementation:** Tên và API thực tế của class RoadGraph/parse/traffic systems ở OSMTrafficSim; tính tương thích ECS 1.0.6 → 1.5; độ chính xác của class Lane ở OSM2Unity; việc xử lý OSM relation/bridge/oneway; dependency ẩn từ Houdini hoặc custom shaders. Không được đưa tên file giả định vào implementation như thể đã thấy.

### 1.3 Phiên bản và chính sách package

- **Project chính:** Unity 6000.3.x URP template; pin đúng một patch version trong ProjectVersion.txt; Unity 6.6 Supported không phải mục tiêu.
- **Entities:** bắt đầu thử package 1.5.0 được Unity 6.3 hỗ trợ; cập nhật chỉ sau khi kiểm tra với Package Manager/lockfile.
- **AI Navigation:** bắt đầu thử 2.0.16 cho Unity 6.3.
- **OSM2Unity package:** tạo bản fork làm embedded/local UPM package. Không bê nguyên dependency cũ URP 12.1.15 và OpenXR 1.8.2 sang 6.3. Tách bicycle/VR sample nếu phụ thuộc và chưa cần.
- **OSMTrafficSim:** giữ clone tham chiếu read-only ngoài Unity Assets; port các phần cần thiết có lịch sử commit và license notices. Không overwrite project manifest/project settings bằng manifest donor.
- **UPM/asmdef:** Editor assembly không được rò UnityEditor API sang Runtime; ECS runtime assembly không phụ thuộc editor; chú ý domain reload, Burst/Jobs.

## 2. Phạm vi chức năng

### 2.1 Must-have (MVP bắt buộc)

**F-01 Map input:** EditorWindow hoặc inspector tool nhận lat [-90,90], lon [-180,180], radius mét, chọn vùng, import từ OSM XML local hoặc tải qua API, cache; có progress, cancel, errors.

**F-02 Procedural world:** Dùng lại OSM2Unity để tạo road mesh, intersection surfaces, basic ground/terrain, collider; không xây mới importer/mesh engine. Cho phép tắt buildings/vegetation để tập trung traffic.

**F-03 Road semantics:** Mỗi drivable road segment có OSM ID, road class, width/lane count, chiều one-way/two-way, maxspeed, source confidence (explicit/inferred/overridden). Đọc khi có: lanes, lanes:forward/backward, oneway=yes/no/-1, width, width:lanes, turn:lanes, access, bridge/tunnel/layer, traffic signals, restriction relations.

**F-04 Single canonical data:** Một RoadNetworkData/MapBuildResult nội bộ làm contract giữa importer, road mesh renderer, traffic graph baker và NavMesh baker; dùng một local coordinate system và stable IDs.

**F-05 Lane graph:** Graph có hướng theo từng lane hoặc directed road segment, with next-lane connections, turn restrictions, legal successor validation, A*/Dijkstra route, start/end snapping, unreachable handling.

**F-06 Vehicles:** Tái sử dụng OSMTrafficSim ECS vehicle systems tối đa có thể. Spawn xe tại lane hợp lệ, gán destination, chạy đúng chiều và lane centerline, dừng an toàn trước xe, tuân thủ đèn giao thông tối thiểu. Không thể đi xuyên giao lộ hoặc quay đầu phi lý chỉ vì NavMesh polygon liên thông.

**F-07 NavMesh:** Sinh NavMeshSurface từ road geometry ở Editor sau khi mesh hoàn tất, lưu asset/config; chứng minh bake thành công và các vùng đi được. Đây là hệ bổ trợ, không thay directed graph.

**F-08 Tooling:** Generate / Regenerate / Clear Generated Map (chỉ dữ liệu được công cụ sở hữu), layer toggles, debug overlays (OSM nodes, way IDs, lane centerlines, lane direction, junction links, spawned cars, route).

**F-09 Reproducibility:** Hai golden fixture synthetic và hai real-world snapshot nhỏ được lưu/ghi nguồn; test không phụ thuộc Internet, một lệnh CI/build log tái lập khi Unity Editor sẵn có.

### 2.2 Should-have sau MVP

- Runtime lat/lon/radius download + generation **sau khi** Editor pipeline ổn định; port importer cần thiết khỏi Editor, nhưng không rewrite nó.
- Lane-changing hợp lệ, traffic signal phases, priority/yield/roundabout logic, speed rules.
- Chia tile/chunk, pooling, streaming nhiều vùng, điều chỉnh chất lượng geometry.
- Vehicle customization (car/bus/truck), simulation time step/deterministic seed.
- Điều chỉnh road-profile rules và manual overrides cho OSM thiếu tag.

### 2.3 Out of scope cho release MVP

- Photorealistic terrain toàn quốc, traffic density khớp thời gian thực, self-driving ML, LiDAR/HD map, full traffic-law compliance, networking/multiplayer, mobile optimization, highway-scale streaming.
- Tự viết traffic simulator, graph parser, procedural road engine hoàn toàn mới thay thế donor mà chưa có chứng minh/bản ADR.
- Runtime generation đầy đủ nếu mới chỉ được giao mục tiêu Editor-first.

## 3. Kiến trúc kỹ thuật bắt buộc

### 3.1 Luồng dữ liệu

    GeoAreaRequest(lat, lon, radiusM, importMode)
      -> OSM2Unity acquisition/cache
      -> OSM2Unity MapReader / OSM normalized elements
      -> RoadNetworkData canonical model + coordinate transform
           |-> Existing RoadMaker/Lane/Intersection -> Unity meshes/colliders
           |-> TrafficGraphAdapter -> ECS lane graph / BlobAsset -> vehicle systems
           |-> NavMeshBaker -> NavMeshSurface + optional walkable masks
           |-> Debug/Validation/Export metadata

Không nên duy trì hai coordinate transforms khác nhau cho OSM2Unity renderer và traffic donor. Một điểm (lat,lon) phải convert sang cùng (x,z) trong Unity đến độ chính xác có thể kiểm chứng. Record origin/projection, world-unit=meter, scale=1 và rotation/handedness.

### 3.2 Contract đề xuất — không coi là code đã có

**GeoAreaRequest:** latitude, longitude, radiusMeters, includeRoadClasses, cachePolicy, profileId.

**MapBuildResult:** sourceHash, sourceTimestamp, projection/geoOrigin, roads, lanes, junctions, metadata, errors/warnings, generatedRoot reference.

**RoadSegment:** stable OsmWayId + segment index, polyline local-space, highway type, oneway, speed, lane counts, width, elevation/layer, provenance flag.

**LaneRecord:** stable laneId, parent segmentId, direction, centerline points, width, allowedVehicleTypes, speed, nextLaneIds, turnMask, source confidence.

**JunctionRecord:** nodeId, incoming/outgoing lanes, legal lane connections, traffic-control metadata, grade/layer, source confidence.

Đầu ra ECS phải có adapter/baker; không bắt OSM2Unity Editor code serialize trực tiếp Unity.Entities types. Nên dùng ScriptableObject/serialized DTO hoặc binary asset có version + hash, rồi bake thành ECS BlobAsset/System data.

### 3.3 Cấu trúc repo đích tham khảo

    project-root/
      UnityProject/
        Assets/
          Project/
            Editor/          # import orchestration + inspectors
            Runtime/
              MapData/        # common DTO + runtime readers
              Traffic/        # ported/adapted OSMTrafficSim ECS
              Navigation/     # graph queries, optional NavMesh bridge
            Tests/
              EditMode/
              PlayMode/
            Scenes/
              IntegrationTest.unity
            Resources/       # chỉ các runtime assets thực sự cần
        Packages/
          com.irt.osm2unity/  # fork nguồn, ở dạng local embedded package
          manifest.json
          packages-lock.json
        ProjectSettings/
      ThirdParty/
        OSMTrafficSim-reference/  # submodule/reference KHÔNG import nguyên project
      TestData/
        Synthetic/
        OSM/
      docs/
        ADR/
        UPSTREAM_PROVENANCE.md
        LICENSE_DECISIONS.md
        MAP_DATA_LIMITATIONS.md
      README.md
      GOAL.md
      STATUS.md

Nếu layout fork OSM2Unity hiện tại là package root, orchestrator phải chọn giữa: (A) monorepo UnityProject + embedded fork, hoặc (B) fork package riêng + integration sample project. Không được phá cấu trúc upstream một cách ngẫu hứng; ghi ADR trước.

### 3.4 Những bug kiến trúc phải chủ động ngăn

- Cùng tọa độ nhưng road mesh và route graph lệch nhau do Web Mercator/UTM/net offset.
- OSM way hướng ngược với chiều lưu thông; one-way=-1 bị đảo sai; roundabout one-way ngầm định.
- OSM way giao nhau 2D nhưng là cầu/hầm khác layer; không được nối graph chỉ vì giao hình học.
- Hai đường song hành bị merge và chia làn sai; topology không đồng nghĩa lane geometry.
- Số làn hoặc width thiếu trong OSM: fallback phải được đánh dấu inferred, không nhận là dữ liệu thực.
- Route graph cho phép xe đi ngược chiều vì NavMesh bình thường không mã hóa direction.
- Generated GameObjects không ổn định sau regenerate, mất reference của traffic ECS.
- Khi import lại phải dispose BlobAssets, Entities, NavMeshData, mesh/collider cũ; tránh memory leak.
- Hệ thống dùng OSM public API quá mức, không cache, hoặc mất attribution ODbL.

## 4. Nhiệm vụ và ownership của sub-agent

**Coordinator / Lead (không delegate):**
- Chủ sở hữu architecture, task DAG, license gate, version pins, cross-module contracts, PR merges và acceptance cuối.
- Không tự thay đổi file do sub-agent đang sở hữu; giải quyết conflict ở integration branch.
- Tạo board và STATUS.md, viết ADR, duyệt source provenance.

**Agent A — Platform & Upstream Port**
- Own: UnityProject bootstrap, UPM/manifest, OSM2Unity fork install, asmdef boundaries, compile fixes, URP/material compatibility.
- Không own: traffic algorithms hoặc road graph schema.
- Output: compile-clean OSM2Unity trên Unity6.3, smoke scene, porting notes.

**Agent B — OSM Data & Canonical Map Model**
- Own: MapReader/geo importer, Overpass request + cache, RoadNetworkData, OSM tags parsing, projection, source confidence.
- Không own: visual rendering hay ECS simulation.
- Output: canonical DTO/asset và test fixtures hợp lệ.

**Agent C — Road Geometry & Scene Generation**
- Own: RoadMaker/Lane/Intersection modifications, road profiles, lane meshes/colliders, editor map generation tools, bridge/tunnel layers.
- Consume: RoadNetworkData contract do B/Lead duyệt.
- Output: scene geometry bám đúng canonical lanes, debug visualization.

**Agent D — OSMTrafficSim ECS Integration**
- Own: inventory donor source, port relevant traffic graph/ECS systems, ECS bakers, routing, spawn, vehicle movement/traffic mechanics.
- Consume: RoadNetworkData; không tự tạo parser OSM hoặc đổi projection.
- Output: vehicle simulation chạy trên generated map; provenance cho từng donor file.

**Agent E — Navigation & Runtime Bridge**
- Own: AI Navigation/NavMeshSurface bake/update, graph-to-vehicle routing bridge, route diagnostics, ECS/NavMesh lifetime, runtime constraints.
- Consume: geometry từ C và graph từ D; không sửa nội bộ donor code nếu chưa phối hợp.
- Output: navmesh baked và vehicle routing đúng chiều; phân biệt hai hệ nav.

**Agent F — QA, Benchmark & Delivery**
- Own: EditMode/PlayMode tests, golden fixtures, CI/batchmode scripts, performance harness, README, reproduction guide, attribution.
- Không tự sửa behavior để làm test xanh nếu không giao task bugfix rõ.
- Output: test evidence, benchmark reports, release checklist.

**Parallelism:** Không giao sáu agent cùng sửa một feature. Lead có thể chạy A + B + F trước; C bắt đầu khi contract B ổn định; D audit độc lập ngay từ đầu nhưng chỉ integration khi data contract được duyệt; E sau C + D. Nếu hạ tầng có giới hạn worker, ưu tiên các task trên đường găng.

## 5. Quy tắc giao task và báo cáo

### 5.1 Task contract — bắt buộc cho mọi sub-agent

Mỗi delegation phải có đủ:

- Task ID, mục tiêu 1 câu, nguồn upstream liên quan và commit SHA pin.
- Dependency/task IDs đã hoàn thành.
- Scope file/directory được phép sửa; explicit out-of-scope.
- Acceptance criteria đo được + minimum tests.
- Đầu ra yêu cầu: commit/diff, test log, provenance, vấn đề còn lại.
- Stop conditions: license blocker, missing Unity license/editor, API không tương thích, thay đổi architecture, cần quyền external.

**Task template gửi cho sub-agent:**

    ROLE: [agent name]
    TASK: [ID + outcome]
    BASE: OSM2Unity fork at [SHA]; donor OSMTrafficSim at [SHA]
    INPUT CONTRACT: [approved data/asset/API]
    OWNED PATHS: [...]
    DO NOT TOUCH: [...]
    REUSE REQUIREMENT: inventory upstream implementation before writing.
    ACCEPTANCE: [explicit checks]
    TEST COMMANDS: [real commands available in environment]
    OUTPUT: code diff + test evidence + known limitations + next dependency.
    STOP/ESCALATE: any blocker requiring license, architecture, external permission.

### 5.2 Chuẩn báo cáo kết quả

Mỗi agent phải trả về một report với trường:

    task_id:
    status: done | blocked | partial
    base_commit:
    changed_paths:
    upstream_reused:
    new_adapter_code:
    tests_run: [command, exit_code, log_path]
    acceptance_passed:
    open_risks:
    decisions_needed:
    next_task_unblocked:

**Không được dùng câu "works" hoặc "tested" nếu không kèm test thật.** Nếu máy không có Unity Editor, báo "static-reviewed only / chưa compile" và bàn giao cho máy build có Unity.

### 5.3 Branch và PR

- Main branch luôn build được; mỗi task một branch ngắn theo ID, ví dụ feat/M3-traffic-graph-adapter.
- PR nhỏ, không trộn refactor rộng với feature; giữ .meta files, khóa package versions và source provenance.
- Một module/file chỉ có một owner đang sửa; nếu cần sửa liên module, Lead mở integration task riêng.
- PR mô tả: upstream reused, change summary, data contract changes, screenshots/Gizmos nếu geometry, tests and logs, license impact, rollback.
- Review checklist: license, package API/version, no second projection/parser, deterministic IDs, test green, docs.
- Merge theo dependency, CI xanh; integration branch có thể tạm đỏ nhưng không merge vào main.

## 6. Execution backlog theo milestone — task DAG và gates

**Quy ước ưu tiên:** P0 = chặn milestone; P1 = bắt buộc để release MVP; P2 = hậu MVP.  
**Không đo tiến độ bằng số file code; đo bằng các gate bên dưới.**

### M0 — Discovery, license và reproducibility baseline [P0]

| Task | Owner | Phụ thuộc | Hành động | Tiêu chí hoàn tất |
|---|---|---|---|---|
| M0-01 Upstream freeze | Lead + A | — | Xác nhận URL, commit SHA/tag, clone/fork theo quyền có sẵn; ghi nhánh/commit. Không làm việc trực tiếp trên main upstream. | UPSTREAM_PROVENANCE có SHA và link license. |
| M0-02 Code inventory O2U | A + B + C đọc độc lập | M0-01 | MapReader, OsmNode/Way/Relation, projection, RoadMaker/Lane/Intersection, EditorWindow, terrain, assets, asmdef, package dependencies. | Bảng class → trách nhiệm → reusable/needs-adapter/not-needed. |
| M0-03 Code inventory TrafficSim | D | M0-01 | Kiểm tra source Tree, ParseToRoadGraph, Graph type, ECS components/systems, Burst/Jobs, prefabs, shaders, Houdini dependencies, manifest. | Bảng file chính xác, các ràng buộc runtime và những phần có thể port độc lập. |
| M0-04 License & redistribution | Lead | M0-01 | Xác minh BSD, GPL, third-party assets, ODbL; hỏi owner dự án open-source/internal/closed-source. | LICENSE_DECISIONS ghi rõ phạm vi dùng code GPL trước lúc copy vào project. |
| M0-05 Environment baseline | A + F | M0-01 | Kiểm tra Unity Hub/Editor 6.3, license activation hợp lệ, .NET, Git LFS nếu cần, OS/CPU/GPU. | Build machine matrix và một batchmode Unity Editor test lệnh có log thật. |
| M0-06 Architecture ADR-001 | Lead | M0-02, M0-03 | Chọn package layout, canonical data contract, ownership, Editor-first và Unity 6.3. | ADR duyệt; các agent không còn định nghĩa graph/projection riêng. |

**Gate G0:** Không bắt đầu copy trực tiếp code GPL hoặc port feature phức tạp trước license decision. Có inventory thực tế và bản pin nguồn. Nếu chưa có Unity Editor, code planning được tiếp tục nhưng compile gate phải đánh dấu blocked rõ.

### M1 — Unity 6.3 skeleton & OSM2Unity port [P0]

| Task | Owner | Phụ thuộc | Hành động | Tiêu chí hoàn tất |
|---|---|---|---|---|
| M1-01 Target project | A | G0 | Tạo project Unity 6.3 URP, giữ fork O2U dưới local UPM; điều chỉnh package.json tối thiểu. | Unity mở, domain reload xong, không có compiler errors. |
| M1-02 Split optional samples | A | M1-01 | Tách bicycle/SteamVR/OpenXR demo khỏi core dependency nếu không phục vụ traffic; giữ original sample trong history. | O2U core hoạt động mà không bị thiếu XR asset. |
| M1-03 Baseline importer smoke | A + C | M1-02 | Import OSM sample upstream qua EditorWindow; kiểm tra roads/buildings/terrain và prefab refs. | Scene mẫu generate thành công; ảnh, log, thời gian; không NullReferenceException. |
| M1-04 Assembly & asset audit | A + F | M1-03 | asmdef, UPM dependencies, Resources paths, URP shaders/materials, .meta files, batchmode compilation. | Build/test reproducible; không Editor API trong Runtime. |

**Gate G1:** Chỉ nâng OSM2Unity, chưa có TrafficSim. Nếu chưa pass OSM2Unity smoke, cấm làm integration trên target branch. Mọi fix upstream trong diff được gắn tag PORT-6.3.

**Fallback decision:** Nếu M1 không thể xanh trên 6.3 sau điều tra root cause với log, Lead mở ADR-002 cân nhắc smoke test Unity 2022.3. Không tự downgrade cả dự án hoặc tiếp tục sửa bừa.

### M2 — GPS radius import, normalized model, data validation [P0]

| Task | Owner | Phụ thuộc | Hành động | Tiêu chí hoàn tất |
|---|---|---|---|---|
| M2-01 Source acquisition | B | G1 | Mở rộng MapReader importer để nhận lat/lon/radius, query Overpass trả OSM XML hoặc file local, cache theo request + version/hash, retry/backoff/cancel. | Import 2 lần cùng input cho cùng metadata; offline cache hoạt động; thông báo HTTP/parse failures rõ. |
| M2-02 Projection contract | B + Lead | G1 | Chọn local origin, WGS84 → local meters; expose một transform cho mesh + traffic; xử lý World X/Z. | Test vị trí + khoảng cách, import/reimport không drift; mesh và graph sample trùng tọa độ. |
| M2-03 OSM topology & tags | B | M2-01 | Tận dụng OsmWay/Node/Relation; đọc oneway -1/yes/no, lane forward/back, width, turn:lanes, restrictions, tags source. | Unit test đủ các tag và không bỏ relation/from-via-to; lưu warnings khi thiếu. |
| M2-04 Canonical RoadNetworkData | B + Lead | M2-02, M2-03 | DTO/serialized asset, stable IDs, road profile fallback, output cache/version. | API contract freeze v1; inspector/debug dump; fixture test. |
| M2-05 Quality diagnostics | F + B | M2-04 | Check invalid geometry, disconnected nodes, duplicate IDs, zero-length lanes, inconsistent counts, absent turn data. | Report JSON/text có summary counts + warnings + provenance; không silent-infer. |

**Gate G2:** RoadNetworkData mẫu có segment/lane/direction/junction ở cùng local coords; golden tests oneway -1, multi-lane, turn relation, bridge khác layer đều chạy. Không chấp nhận chỉ có số làn hiển thị trong mesh mà graph không biết hướng.

**Đặc biệt:** Overpass around tìm way giao vòng tròn nhưng full way có thể vượt ra ngoài radius; phải có chính sách clip/extend graph boundary và buffer khi tính route. Không làm mất kết nối tại mép khiến vehicles spawn vào dead-end giả.

### M3 — Reuse OSM2Unity procedural renderer, hướng/làn/mesh [P1]

| Task | Owner | Phụ thuộc | Hành động | Tiêu chí hoàn tất |
|---|---|---|---|---|
| M3-01 RoadMaker adapter | C | G2 | Cho RoadMaker dùng canonical model hoặc adapter từ OsmWay đã normalized; giữ thuật toán mesh có sẵn. | Mesh road align với RoadNetworkData, không có renderer thứ hai. |
| M3-02 Lane widths/profiles | C | M3-01 | Explicit width/lane tag ưu tiên, fallback configurable theo highway class; tạo lane centerlines/colliders/markings. | Đo m trong scene; lanes count và arrows khớp graph; fallback có metadata. |
| M3-03 Junctions and elevation | C + B | M3-01 | Dùng Intersection hiện có, sửa nối nhầm, phân tầng bridge/tunnel/layer, roundabout và split line. | Test four-way/roundabout/overpass, không nối cầu với đường dưới. |
| M3-04 Regen lifecycle | C + E | M3-02 | GeneratedRoot có ownership ID, undo nếu thích hợp, cleanup mesh/collider/navmesh assets đúng vùng. | 10 lần regenerate liên tục không tăng GameObject/mesh sống không chủ đích. |
| M3-05 Geometry diagnostics | C + F | M3-03 | Gizmos road IDs, widths, lane centerlines, arrows, junction links, elevation. | Screenshot fixtures, so sánh kích thước và không có obvious seams. |

**Gate G3:** Real area 500m–1km có road geometry ổn, có collider, hướng/làn nhìn thấy được; chưa cần vehicle traffic.

### M4 — Port OSMTrafficSim graph + ECS không viết lại [P0/P1]

| Task | Owner | Phụ thuộc | Hành động | Tiêu chí hoàn tất |
|---|---|---|---|---|
| M4-01 Donor isolation | D | M0-03, M0-04, G1 | Chọn đúng files graph/ECS donor, xác minh third-party and GPL; tách các phần Houdini scene/render phụ thuộc không cần. | UPSTREAM_PROVENANCE ghi file/commit/licensing/changes; không import nguyên donor project settings. |
| M4-02 ECS API port | D + A | M4-01 | Port source donor sang Entities 1.5 APIs, Burst/Jobs; giữ behavior cũ có test; sửa compile theo minimal diff. | Unity compile xanh với donor traffic systems trong scene test độc lập. |
| M4-03 Graph adapter/baker | D + B | G2, M4-02 | RoadNetworkData → donor-compatible graph/ECS BlobAsset. Không thêm parser OSM song song. | Node/lane counts và transform khớp, no dangling links, graph query deterministic. |
| M4-04 Routing legal successor | D + E | M4-03 | Reuse donor route logic; bổ sung directed lane successor + turn restrictions nếu thiếu; A*/Dijkstra nếu donor không có cùng năng lực. | Test oneway, banned-turn, roundabout, unreachable, two-way road. |
| M4-05 Vehicle systems | D | M4-02, M4-04 | Spawn vehicles từ lanes hợp lệ, gán routes, movement, car-following, speed constraints, traffic-light stop. Reuse donor systems. | 20/50 xe chạy nhiều phút không wrong-way, không teleport qua junction, không crash. |
| M4-06 Traffic source policy | Lead + D | M4-05 | Đánh dấu code reused/modified/new; kiểm tra GPL obligations và third-party assets trước khi release. | License docs match actual code; signed-off release strategy. |

**Gate G4:** Demo cùng một bản đồ được OSM2Unity render và donor ECS chạy xe trên đúng graph/coords, không có duplicate map, không có silent teleport từ hệ tọa độ nọ sang hệ khác.

**Lưu ý có chủ đích:** Khi donor thiếu lane graph semantics cần cho bài toán, ưu tiên mở rộng adapter hoặc dùng OSM restriction logic từ upstream trước; không thay toàn bộ sim bằng engine tự viết. SUMO/netconvert chỉ là preprocessor **tùy chọn sau ADR**, không tự thêm dependency vào MVP.

### M5 — Vehicle navigation, NavMesh và traffic rules [P1]

| Task | Owner | Phụ thuộc | Hành động | Tiêu chí hoàn tất |
|---|---|---|---|---|
| M5-01 AI Navigation install | E + A | G3 | Cài NavMeshSurface package version tương thích 6.3, bake road surfaces, exclude non-driveable mesh khi cần. | BuildNavMesh cho fixture không error; debug navmesh rõ. |
| M5-02 Route-to-controller bridge | E + D | G4 | Route lane IDs → ordered lane centerline target; vehicle controller theo dõi tuyến, không dùng free-roam NavMeshAgent.SetDestination làm truth. | 100% fixture route hợp lệ đi đúng edge/oneway. |
| M5-03 Lane/traffic behavior | D + E | M5-02 | Car-following, stop line, red light, priority, junction conflict logic tối thiểu; lane-change chỉ nếu có trong donor và được kiểm chứng. | Deterministic scenarios no opposite-direction, red-light pass, head-on collision trong cases chuẩn. |
| M5-04 Debug and simulation controls | E + F | M5-02 | Chọn start/destination, spawn count, pause/step/reset, debug route/lane direction; report unreachable. | Demo người dùng thao tác được, có logs. |
| M5-05 Vehicle runtime lifecycle | E + D | M5-03 | Regenerate graph → old entities/assets disposed; no stale references. | 10 lần reset/regenerate + spawn không leak đáng kể hoặc exception. |

**Gate G5:** NavMesh tồn tại, xe vận hành đúng đường/làn bằng graph; không được đánh tráo "có NavMesh" thành "NavMesh điều khiển traffic hợp luật".

### M6 — Integration, validation, performance [P0]

| Task | Owner | Phụ thuộc | Hành động | Tiêu chí hoàn tất |
|---|---|---|---|---|
| M6-01 Golden test suite | F + B + D | G2, G4 | EditMode topology/projection tests; PlayMode spawn/navigation tests, deterministic seed. | Test xanh và logs ở CI/local Unity. |
| M6-02 Real-world smoke | F + C + D | G5 | 2 khu vực OSM snapshot (nơi đô thị có nhiều junction và nơi đường phức tạp); kiểm tra manual against OSM. | Screenshots + known limitations + no crash; warnings chính xác. |
| M6-03 Stress test | F + D | G5 | 50/100/500 agents, fixed-step, profiler time CPU, GC, draw calls, memory. | Bảng benchmark kèm CPU/GPU/RAM/OS/Unity version, map size, density; không benchmark tưởng tượng. |
| M6-04 Performance improvements | D + C | M6-03 | Chỉ tối ưu bottleneck được profiler chứng minh: Burst, Jobs, blob memory, pooling, mesh combining/chunks. | Trước/sau benchmark cùng config; no functional regression. |
| M6-05 Offline/recovery tests | B + F | G5 | Cached OSM only, corrupt XML, empty region, network timeout, missing width/lanes, invalid location, repeated generation. | Errors rõ, không phá scene cũ khi import thất bại. |
| M6-06 Security/data/license review | Lead + F | G5 | Review ODbL attribution, GPL integration, third-party textures/materials, keys/secrets, public API limits. | Release approval hoặc recorded blocker. |

**Gate G6:** End-to-end reproducible trên clean clone, không còn compiler errors/test regressions; benchmark có số thực. Các giới hạn dữ liệu OSM và performance được công bố.

### M7 — Packaging, docs, hand-off/release [P1]

| Task | Owner | Phụ thuộc | Hành động | Tiêu chí hoàn tất |
|---|---|---|---|---|
| M7-01 README & quick start | F | G6 | Install Unity, clone, open, generate map, spawn vehicles, troubleshoot. | Một developer khác làm theo không cần hỏi tác giả. |
| M7-02 Architecture & API docs | Lead + B + D | G6 | Data model, projection, ECS graph bake, NavMesh roles, extension points. | Docs match code; decisions linked. |
| M7-03 Release assets | A + F | G6, M6-06 | Demo scene, editor tool, fixtures nhỏ, changelog, SPDX/attribution/license. | Clean checkout/batchmode green; package size được ghi. |
| M7-04 Sign-off | Lead | M7-01..03 | Review full DoD checklist, issue inventory, milestone screenshots + metrics. | Không có P0/P1 blocker; user receives demo and exact run steps. |

**Gate G7/Release:** User có project hoạt động, known limitations, được phép sử dụng code theo license đã chọn. Không thực hiện push public/release binary nếu chưa được chủ dự án cấp quyền.

### Dependency summary — đường găng

    M0 audit/license -> M1 O2U Unity6.3 compile
      -> M2 common map data & projection
      -> [M3 road geometry] + [M4 donor ECS graph port]
      -> M5 NavMesh + vehicle controller bridge
      -> M6 tests/perf/legal
      -> M7 package & hand-off

Nhánh độc lập sớm: Agent F thiết lập CI/golden fixtures; Agent D audit traffic source trong khi Agent A port O2U; Agent C nghiên cứu RoadMaker trước khi chạm code.

## 7. Acceptance test matrix cụ thể

| ID | Fixture / Case | Kết quả bắt buộc |
|---|---|---|
| T-01 | Lat/lon/radius hợp lệ 500m | Dựng đúng đường trong vùng chọn; metadata origin/radius/source được ghi |
| T-02 | Input lỗi lat/lon/radius | Reject có message; không tạo generated scene hỏng |
| T-03 | Download timeout / offline cache | Fallback cache đúng version, không làm hỏng scene đang mở |
| T-04 | OSM oneway=yes | Graph chỉ cho đi theo chiều way |
| T-05 | OSM oneway=-1 | Graph chỉ cho đi ngược chiều way |
| T-06 | Đường hai chiều lanes:forward/backward | Centerlines và successor links của hai hướng đúng số lượng |
| T-07 | width hoặc width:lanes explicit | Bề rộng mesh trong Unity gần giá trị mét được đọc |
| T-08 | Thiếu lane/width tags | Profile fallback + inferred warning; không nhận là data thực |
| T-09 | Restriction no_left_turn / only_straight_on | Route engine không đi transition bị cấm |
| T-10 | Four-way junction | Allowed lane links có geometry liên tục, xe không teleport |
| T-11 | Roundabout | Xe đi theo hướng hợp lệ; không đi tắt xuyên tâm |
| T-12 | Bridge x ground road cùng x,z | Không connect lane graph nếu khác grade/layer |
| T-13 | Traffic signal red/yellow/green | Xe dừng/di chuyển theo rule được định nghĩa; reproducible seed |
| T-14 | Unreachable destination | Trả path invalid/diagnostic; không spawn route giả |
| T-15 | NavMesh bake | Có NavMeshData hợp lệ trên road surfaces; không dùng làm direction rule |
| T-16 | Regenerate same map 10 lần | Không tăng generated roots/Entities/NavMeshData ngoài giới hạn thiết kế |
| T-17 | 20/50 vehicle demo | Đi đúng tuyến/làn trong thời gian test, không exception |
| T-18 | 100/500 vehicles stress | FPS/CPU/GC ghi theo máy; đánh dấu pass/fail với target đã chốt |
| T-19 | Fresh clone on build machine | Package resolution/Editor compile/EditMode/PlayMode test xanh |
| T-20 | License/provenance | Tất cả copied files đều có nguồn/giấy phép; release decision rõ |

**Tolerance/benchmarks:** Lead phải phê duyệt trước khi đo. Gợi ý ban đầu để bắt đầu: world unit = meter, centerline projection error dưới mức cho phép theo fixture đã biết, không wrong-way trong synthetic cases, 1km radius + 50 agents chạy ổn định 5 phút. Target FPS (30/60), generation latency và memory cap chỉ được chốt sau khi biết target PC và baseline; không tự gọi số gợi ý là SLA.

## 8. Quality gates/CI và workflow tái lập

### 8.1 Static/test/build checks

1. Git status sạch hoặc mọi modified file được liệt kê; source SHA/upstream refs cố định.
2. UPM dependencies resolve và Unity 6.3 Editor domain reload compile clean.
3. EditMode tests: OSM tags, projection, IDs, graph reachability, one-way, turn restrictions, defaults.
4. PlayMode tests: end-to-end generate cached fixture, spawn/route/lifecycle.
5. Mesh checks: non-zero triangles, collider, no obvious NaNs/degenerate line, bounds đúng.
6. ECS checks: BlobAsset disposal, duplicate systems, entity count, Burst compilation, deterministic seed.
7. Build player nếu target OS đã được xác định; nếu không, ghi "Editor tested only".
8. License and third-party asset report.

### 8.2 Test strategy

- **Synthetic fixtures:** 2-road crossroad; four-way with banned left; two-way 2+1 lanes; roundabout; separated overpass. Nếu repo donor/O2U đã cung cấp fixture tương tự thì tái sử dụng; chỉ thêm ca thiếu.
- **Real fixtures:** Lưu 2 OSM extracts nhỏ (không phụ thuộc API live trong CI), ghi bbox/radius/date/hash và ODbL attribution.
- **Determinism:** fixed timestep và random seed; route IDs ổn định; regression snapshots gồm graph counts và route traces, không dựa duy nhất screenshot.
- **Performance:** Unity Profiler và statistics thực; nếu không có build hardware thì báo benchmark blocked, không suy đoán FPS.

### 8.3 Merge policy

CI failure = no merge. API contract change cần review của Lead và những downstream owners. Một change trong canonical model phải chạy all affected tests. Giữ artifacts/logs trong CI hoặc docs/test-reports, tránh commit GB dữ liệu cache/profiler captures vào repo chính.

## 9. Các quyết định chỉ chủ dự án được đưa ra

**D-01 License/distribution:** Project private/internal, GPL/open-source, hay closed-source/commercial? Nếu closed-source, không copy trực tiếp GPL traffic code khi chưa có phương án giấy phép hợp lệ; nghiên cứu/tự viết phần cần thiết hoặc xin phép tác giả phải được duyệt riêng. Không coi process separation mặc định là cách né GPL.

**D-02 Target hardware:** Windows PC / Linux / macOS; CPU/GPU tối thiểu; mục tiêu 30 hay 60 FPS; số xe điển hình và tối đa.

**D-03 Editor vs runtime:** MVP Editor-first (đề xuất) hay bắt buộc người dùng nhập GPS và sinh map trong player? Nếu runtime-first phải lập thêm gate để port Editor-only importer/runtime-safe API.

**D-04 Traffic fidelity:** Basic route-following/collision avoidance hay microsimulation quy mô lớn có priority/flow/lane-changing chuẩn hơn?

**D-05 Unity fallback:** Nếu 6.3 khó port, có đồng ý compatibility prototype trên 2022.3 để giảm API migration không?

**D-06 Third-party paid services:** Không mua asset, map provider hay API trả phí nếu chưa có sự đồng ý.

Orchestrator phải hỏi D-01 trước khi đưa GPL donor code vào target release path. Các quyết định còn lại có thể ghi default tạm thời (Windows PC, Editor-first, 50 xe demo) rồi xác nhận khi chuẩn bị benchmark/release.

## 10. Blocker handling và anti-patterns

### Blocker protocol

1. Reproduce với exact source commit, package version, Unity log, test command.
2. Phân loại: port API, missing dependency/license, data quality, architecture, performance, access permission.
3. Cho agent owner một lượt debug focused + evidence. Tránh thay nhiều thứ cùng lúc.
4. Khi cần redesign, tạo ADR với options, cost/risk, impact rồi xin Lead duyệt. Nếu là user-governed decision D-01..06, stop và hỏi.
5. Không cho sub-agent tự bí mật chuyển Unity version, đổi license, dùng engine mới, rewrite importer hoặc tắt tests để "qua gate".

### Anti-patterns cấm

- Clone hai Unity projects rồi copy toàn bộ Assets, Packages, ProjectSettings chồng lên nhau.
- Tin rằng OSM tag lanes đồng nghĩa đã có drivable lane connectivity.
- Dùng NavMeshAgent tùy ý để xe tìm đường trên toàn bề mặt, bỏ qua directed lane graph.
- Bỏ qua source/license metadata của file copied từ donor.
- Tự build duplicate graph parsing nếu donor đã có graph builder tương thích.
- Tùy ý chuyển Mercator/UTM nhiều lần, làm xê dịch mesh và ECS agents.
- Gộp mọi agent thành một mega-PR đến cuối mới compile.
- Giảm tiêu chí test hay tuyên bố hiệu năng theo README donor thay vì đo trên project mới.

## 11. Roadmap theo batch để điều phối nhiều sub-agent

**Batch A — Preflight song song:** Lead M0-01/04/06; Agent A M0-02/05; Agent D M0-03; Agent F chuẩn bị fixtures/CI. Lead không giao B/C ghi code cho đến khi contract được duyệt.

**Batch B — Base green:** Agent A M1-01..04; Agent B thiết kế DTO và test OSM ở branch riêng; Agent C đánh giá geometry, chưa sửa API; Agent D lập danh mục ECS API migration.

**Batch C — Shared model:** Agent B M2-01..05; Lead duyệt RoadNetworkData contract v1; Agent F chạy golden tests; Agent A hỗ trợ importer package.

**Batch D — Parallel streams:** Agent C M3 road renderer; Agent D M4 donor ECS port; Lead khóa API và quản lý integration branch. Chỉ giao adapter M4-03 sau khi M2 contract freeze.

**Batch E — Integration:** Merge geometry và traffic qua canonical model, Agent E M5, Agent F test; xử lý các mismatch theo task rõ.

**Batch F — Stabilization:** Agent F M6 benchmarking; C/D fix targeted bottlenecks; B harden cache/data quality; Lead license/release review.

**Batch G — Ship:** Agent F docs, A packaging, Lead sign-off. Không mở thêm feature P2 trước khi G7 xanh.

### Progress/status board mẫu

    CURRENT_MILESTONE: M0
    UNITY_TARGET: 6000.3.x
    BASE_SHA: unresolved
    DONOR_SHA: unresolved
    LICENSE_DECISION: required
    ACTIVE_TASKS: []
    BLOCKED_TASKS: []
    PASSED_GATES: []
    NEXT_MERGE: none
    LATEST_BUILD_LOG: not-run
    RISK_LEVEL: unknown

Lead cập nhật STATUS sau mỗi merge hoặc gate; mỗi report ngày/phiên ghi: delta kể từ lần trước, test evidence, blocking question, next 1–3 actions. Không gửi update vô nghĩa không có biến chuyển.

## 12. Checklist Definition of Done — nghiệm thu cuối

- [ ] Fork OSM2Unity được pin source và có lịch sử upstream rõ.
- [ ] OSMTrafficSim source được inventory, provenance/giấy phép rõ; donor phần không cần không bị import bừa.
- [ ] Unity 6.3 LTS target project mở/compile sạch; package pins reproducible.
- [ ] Editor nhận lat/lon/radius, lấy OSM XML/cache, có errors/cancel, không mất map cũ khi fail.
- [ ] RoadNetworkData canonical được tạo; map mesh + traffic cùng origin, scale và stable IDs.
- [ ] Road width, lane count, one-way/direction, junctions và default profile thể hiện được; dữ liệu inferred được đánh dấu.
- [ ] Road mesh/collider/traffic signals được OSM2Unity tạo, không có mesh system duplicate.
- [ ] OSMTrafficSim graph/ECS port chạy trên generated map; reused code và adapter phân biệt rõ.
- [ ] Route một chiều/cấm rẽ/roundabout/cầu vượt qua synthetic test.
- [ ] Vehicle spawn, route following, car-following và basic traffic signals chạy demo.
- [ ] NavMeshSurface bake được; tài liệu nói rõ nó không thay traffic directed graph.
- [ ] EditMode + PlayMode tests xanh, clean clone run được trên máy có Unity.
- [ ] Benchmarks có log, hardware và version cụ thể; không còn critical crash/GC leak khi regenerate.
- [ ] README, ADR, known limitations, license/OSM attribution đầy đủ.
- [ ] Có demo scene + hướng dẫn 5–10 phút cho người mới tự xem kết quả.
- [ ] Không có P0/P1 blocker; owner đã duyệt license/publishing scope.

## 13. First actions — bắt đầu NGAY trong phiên làm việc đầu tiên

Orchestrator phải thực hiện theo thứ tự:

1. Đọc toàn bộ GOAL.md và xác nhận phạm vi không-build-from-scratch.
2. Kiểm tra workspace/git status, toolchain Unity, GitHub access và permissions.
3. Resolve upstream source commit SHA và license files; không đoán filename.
4. Tạo STATUS.md/UPSTREAM_PROVENANCE.md và assign M0-02, M0-03, M0-05 cho agent không xung đột.
5. Hỏi chủ dự án D-01 (kiểu phân phối/giấy phép) nếu chưa có thông tin. Có thể tiếp tục read-only audit song song trong lúc đợi.
6. Tạo architecture ADR-001 với mapping file/class thực tế; chưa lập PR rewrite nào.
7. Thực hiện M1 baseline Unity 6.3 compile của OSM2Unity; gửi log và demo. Đây là checkpoint kỹ thuật đầu tiên.
8. Sau khi G1 xanh, mới giải phóng task M2/M3/M4 theo dependency để tránh lãng phí effort.

**Chú thích cuối:** Đây là kế hoạch và các giả định có chủ ý; chưa phải báo cáo đã clone, port hoặc build thành công. Nhóm agent phải cập nhật mọi kết luận dựa trên source hiện tại, compiler output và dữ liệu OSM thật trước khi merge.

