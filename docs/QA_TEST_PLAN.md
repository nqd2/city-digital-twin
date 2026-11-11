# Quality Assurance, Test Automation & Verification Plan

**Dự án:** OSM2Unity × OSMTrafficSim Integration  
**Tác giả:** Agent F (QA, Benchmarking & Delivery)  
**Phiên bản:** 1.0 — 12/11/2026  
**Trạng thái:** Active / Approved Baseline  

---

## 1. Mục tiêu và Nguyên tắc QA

1. **Zero Regression & Reproducibility:** Toàn bộ test suite phải có thể chạy hoàn toàn offline bằng batchmode command-line, không phụ thuộc vào kết nối mạng hay dịch vụ bên ngoài.
2. **Không tự tạo bằng chứng (Rule #7):** Mọi kết luận test hoặc benchmark phải đi kèm log file thật, mã thoát (exit code), thời gian thực thi và cấu hình phần cứng xác thực.
3. **Phân định rõ 2 hệ thống Navigation:**
   - **Directed Lane Graph (OSMTrafficSim port):** Là nguồn chân lý (Source of Truth) cho hướng đi xe, turn restrictions, số làn, chuyển làn và quy tắc giao thông.
   - **Unity NavMeshSurface (AI Navigation):** Là hệ thống bổ trợ tạo walkable surface, tuyệt đối không dùng NavMeshAgent tự do để điều khiển xe vì NavMesh không mã hóa chiều giao thông.
4. **Golden Fixtures & Isolation:** Sử dụng bộ synthetic fixtures độc lập để cô lập từng tính năng cấu trúc OSM (oneway, turn restrictions, multilane, grade separation) trước khi kiểm thử trên bản đồ thực tế.

---

## 2. Environment Baseline & Hardware Matrix

Cấu hình môi trường đã được khảo sát và xác minh trực tiếp trên máy chủ thử nghiệm:

| Thành phần | Đặc tả kỹ thuật đã xác minh | Ghi chú kiểm tra |
|---|---|---|
| **Hệ điều hành** | Windows 11 IoT Enterprise Subscription LTSC (64-bit, Build 10.0.26100) | Hoàn toàn tương thích Unity Editor & PowerShell |
| **CPU** | AMD Ryzen 7 7840H w/ Radeon 780M Graphics (8 cores, 16 logical threads, up to 5.1 GHz) | Đủ tải cho 500+ ECS agents và Burst Jobs |
| **RAM** | 40 GB DDR5 (Visible: ~39.2 GB, Free: ~15.5 GB) | Đảm bảo không nghẽn bộ nhớ khi bake mesh / NavMesh |
| **Unity Mục tiêu** | **Unity 6.3 LTS (6000.3.x)** | Đã phát hiện thư mục Unity Hub 6000.3.19f1 |
| **Unity Fallback / Baseline** | **Unity 2022.3.62f3** (`C:\Program Files\Unity\Hub\Editor\2022.3.62f3\Editor\Unity.exe`) | Đã test batchmode thành công (Exit Code 0), License Personal kích hoạt |
| **.NET SDK** | .NET 10.0.400 | Hỗ trợ C# tooling và Roslyn analysis |
| **PowerShell** | PowerShell 5.1.26100.9711 (Tương thích cả PowerShell Core 7+) | Môi trường thực thi script CI tự động |

---

## 3. Ma trận Kiểm thử Chấp nhận (Acceptance Test Matrix — Goal.md Section 7)

Dưới đây là ma trận ánh xạ chi tiết 20 tiêu chí kiểm thử nghiệm thu (T-01 đến T-20) theo Goal.md:

| Mã | Hạng mục kiểm thử | Mức độ Test | Fixture / Dữ liệu đầu vào | Tiêu chí nghiệm thu bắt buộc (Pass Criteria) |
|---|---|---|---|---|
| **T-01** | Lat/lon/radius hợp lệ 500m | EditMode / Integration | Lat=50.7753, Lon=6.0839, Radius=500m | Dựng đúng các road segments trong bán kính; ghi nhận metadata: origin (WGS84), radius, sourceTimestamp, node/way counts. |
| **T-02** | Input lỗi lat/lon/radius | EditMode | Lat=195.0, Lon=-200.0, Radius=-50m | Hệ thống từ chối đầu vào, ném exception/thông báo lỗi có kiểm soát; không sinh GameObject rỗng hay làm hỏng scene. |
| **T-03** | Download timeout / offline cache | EditMode | Fixture cache nội bộ khi ngắt mạng | Khi API Overpass không phản hồi hoặc timeout, hệ thống tự động fallback đọc từ local cache; scene hiện tại không bị xóa/corrupt. |
| **T-04** | OSM `oneway=yes` | EditMode / Graph | `TestData/Synthetic/oneway_reverse.osm` (Way 201) | Directed graph chỉ tạo các edge xuôi theo chiều way nodes (21 -> 22). Không tồn tại edge ngược (22 -> 21). |
| **T-05** | OSM `oneway=-1` | EditMode / Graph | `TestData/Synthetic/oneway_reverse.osm` (Way 202) | Directed graph chỉ tạo các edge ngược chiều way nodes (24 -> 23). Tuyệt đối không cho phép đi xuôi chiều way (23 -> 24). |
| **T-06** | Đường hai chiều `lanes:forward/backward` | EditMode / Graph & Mesh | `TestData/Synthetic/multilane_split.osm` (Way 401) | Centerlines của forward (2 làn) và backward (1 làn) sinh đúng tọa độ offset; successor links ở đầu đoạn đường chia đúng số nhánh. |
| **T-07** | Bề rộng đường explicit (`width`, `width:lanes`) | EditMode / Mesh | `TestData/Synthetic/multilane_split.osm` (Way 401: width=10.5m) | Mesh road sinh ra trong Unity có bề rộng xấp xỉ 10.5m (sai số < 0.2m); các làn forward có bề rộng ~3.5m mỗi làn. |
| **T-08** | Thiếu tag làn/bề rộng (`lanes`, `width`) | EditMode / DTO | Đường OSM không có tag lanes/width | Áp dụng road profile fallback dựa trên `highway=*` (vd: tertiary -> 2 lanes, 6.0m); đánh dấu cờ `Provenance = Inferred` (không đánh tráo thành dữ liệu thật). |
| **T-09** | Restriction `no_left_turn` / `only_straight_on` | EditMode / Routing | `TestData/Synthetic/banned_turn.osm` (Relation 3001) | Bộ tìm đường (A*/Dijkstra) từ Way 301 qua Node 32 tuyệt đối không được chọn rẽ trái vào Way 303; chỉ cho phép đi thẳng (302) hoặc rẽ phải (304). |
| **T-10** | Four-way junction | EditMode / Mesh & Graph | `TestData/Synthetic/simple_crossroad.osm` | Nút giao 4 nhánh có mesh liên tục; lane links qua ngã tư có đường cong mịn (Bezier/Hermite), xe di chuyển không bị dịch chuyển tức thời (teleport). |
| **T-11** | Roundabout một chiều | EditMode / Routing | Synthetic / Real Roundabout fixture | Xe di chuyển vòng tròn theo đúng chiều quy định (ngược chiều kim đồng hồ đối với giao thông bên phải); không bao giờ đi tắt xuyên tâm đảo. |
| **T-12** | Grade separation (Cầu vượt vs Đường mặt đất) | EditMode / Graph & Mesh | `TestData/Synthetic/grade_separation.osm` | Way 501 (layer=0) và Way 502 (bridge=yes, layer=1) giao nhau 2D nhưng KHÔNG tạo junction trong graph. Mesh cầu vượt nâng cao hơn mặt đất theo elevation profile. |
| **T-13** | Traffic signal (Đèn tín hiệu giao thông) | PlayMode / Simulation | Intersection có `highway=traffic_signals` | Xe tự động giảm tốc và dừng trước stop-line khi đèn đỏ; khởi hành an toàn khi đèn xanh; kiểm thử tính tất định với deterministic seed. |
| **T-14** | Unreachable destination | EditMode / Routing | Hai đảo giao thông cô lập không liên thông | Trả về trạng thái `PathResult.NotFound` hoặc `Invalid`; không sinh đường đi ảo đâm xuyên qua địa hình hay teleport xe. |
| **T-15** | NavMesh bake bổ trợ | EditMode / NavMesh | Toàn bộ road surfaces đã dựng | Sinh `NavMeshData` hợp lệ trên bề mặt đường; NavMesh chỉ dùng làm walkable surface hoặc obstacle avoidance, không override directed lane graph. |
| **T-16** | Tái sinh bản đồ 10 lần liên tục (Regenerate Lifecycle) | PlayMode / Stress | Chạy hàm `RegenerateMap()` 10 lần trong cùng 1 session | Không rò rỉ GameObjects (số lượng Object sau lần 10 bằng lần 1); BlobAssets, Entities, Meshes cũ được giải phóng hoàn toàn qua Dispose(). |
| **T-17** | Demo 20–50 vehicle agents | PlayMode / Integration | Map 500m với 50 xe chạy trong 5 phút | Tất cả xe chạy đúng chiều, bám đúng tâm làn đường, không va chạm đối đầu (head-on collision), không ném Unhandled Exception. |
| **T-18** | Stress test 100–500 vehicle agents | PlayMode / Benchmark | Map 1km với 100/500 xe chạy trong 3 phút | Thu thập số liệu FPS, CPU frame time, GC Alloc/frame; hệ thống không bị crash hoặc tụt khung hình dưới ngưỡng tối thiểu. |
| **T-19** | Clean clone build & test trên CI | CI / Batchmode | Repository sạch sau khi checkout | Lệnh `.\scripts\run-tests.ps1 -TestPlatform Both` chạy thành công, không có compiler error, toàn bộ test EditMode & PlayMode đều Pass (Exit Code 0). |
| **T-20** | Giấy phép & Nguồn gốc mã nguồn (Provenance) | Static Audit | Toàn bộ codebase | Mọi file lấy từ OSM2Unity (BSD-3) và OSMTrafficSim (GPL-3) đều có license header rõ ràng; tuân thủ quyết định phân phối D-01. |

---

## 4. Danh mục Synthetic Golden Fixtures (`TestData/Synthetic/`)

Bộ dữ liệu kiểm thử nhân tạo được thiết kế chuẩn XML 0.6 theo OpenStreetMap specification, đặt tọa độ tại Aachen (Đức) — nơi khai sinh dự án OSM2Unity.

### 4.1 `simple_crossroad.osm`
- **Mục đích:** Kiểm thử ngã tư 4 nhánh tiêu chuẩn, chia sẻ chung một node giao nhau (`node id="2"`).
- **Cấu trúc dữ liệu:**
  - `Node 1`: (50.7740, 6.0839) — Điểm đầu phía Nam.
  - `Node 2`: (50.7750, 6.0839) — Nút giao trung tâm (`highway=crossing`).
  - `Node 3`: (50.7760, 6.0839) — Điểm cuối phía Bắc.
  - `Node 4`: (50.7750, 6.08232) — Điểm đầu phía Tây (~111m từ ngã tư).
  - `Node 5`: (50.7750, 6.08548) — Điểm cuối phía Đông (~111m từ ngã tư).
  - `Way 101`: North-South Avenue (nd: 1 -> 2 -> 3), 2 làn, 2 chiều, maxspeed 50.
  - `Way 102`: East-West Street (nd: 4 -> 2 -> 5), 2 làn, 2 chiều, maxspeed 30.
- **Kỳ vọng:** Graph tạo 4 legal turn transitions tại Node 2; mesh ngã tư phủ kín diện tích giao cắt mà không bị chồng lấn z-fighting.

### 4.2 `oneway_reverse.osm`
- **Mục đích:** Kiểm tra quy tắc một chiều xuôi (`oneway=yes`) và một chiều ngược (`oneway=-1`).
- **Cấu trúc dữ liệu:**
  - `Way 201`: Forward Boulevard (nd: 21 -> 22), `oneway=yes`.
    - *Kỳ vọng:* Graph CHỈ chứa edge từ 21 đến 22.
  - `Way 202`: Reverse Street (nd: 23 -> 24), `oneway=-1`.
    - *Kỳ vọng:* Thứ tự node trong way là 23 -> 24, nhưng vì `oneway=-1`, graph CHỈ ĐƯỢC PHÉP chứa edge từ 24 đến 23.
  - `Way 203` (East Link) & `Way 204` (West Link): Hai đoạn đường hai chiều nối 22-24 và 23-21 để tạo thành một vòng tuần hoàn khép kín một chiều (one-way circulatory loop).

### 4.3 `banned_turn.osm`
- **Mục đích:** Kiểm tra xử lý quan hệ cấm rẽ trong OSM (`type=restriction`, `restriction=no_left_turn`).
- **Cấu trúc dữ liệu:**
  - `Way 301`: South Primary Boulevard (nd: 31 -> 32) — Đoạn đường đi tới ngã tư (`role="from"`).
  - `Node 32`: Nút giao trung tâm có đèn tín hiệu (`role="via"`).
  - `Way 302`: North Primary Boulevard (nd: 32 -> 33) — Hướng đi thẳng (Được phép).
  - `Way 303`: West Secondary Road (nd: 32 -> 34) — Hướng rẽ trái (`role="to"`).
  - `Way 304`: East Secondary Road (nd: 32 -> 35) — Hướng rẽ phải (Được phép).
  - `Relation 3001`:
    - `member type="way" ref="301" role="from"`
    - `member type="node" ref="32" role="via"`
    - `member type="way" ref="303" role="to"`
    - `tag k="type" v="restriction"`
    - `tag k="restriction" v="no_left_turn"`
- **Kỳ vọng:** Bộ định tuyến tìm đường từ 31 đến 34 không được phép xuất đường đi trực tiếp 301 -> 303.

### 4.4 `multilane_split.osm`
- **Mục đích:** Kiểm tra xử lý đường nhiều làn bất đối xứng (`lanes:forward=2`, `lanes:backward=1`) và chỉ dẫn rẽ theo làn (`turn:lanes:forward=left|through;right`).
- **Cấu trúc dữ liệu:**
  - `Way 401`: Multilane Arterial (nd: 41 -> 42), tổng 3 làn, bề rộng 10.5m.
    - `lanes:forward=2`, `lanes:backward=1`
    - `turn:lanes:forward=left|through;right`
    - `width:lanes:forward=3.5|3.5`, `width:lanes:backward=3.5`
  - Tại Node 42 phân tách thành 3 nhánh một làn:
    - `Way 402`: Rẽ trái (nd: 42 -> 43).
    - `Way 403`: Đi thẳng (nd: 42 -> 44).
    - `Way 404`: Rẽ phải (nd: 42 -> 45).
- **Kỳ vọng:** Làn 0 (bên trái) của chiều forward chỉ kết nối tới Way 402; Làn 1 (bên phải) kết nối tới cả Way 403 và Way 404.

### 4.5 `grade_separation.osm`
- **Mục đích:** Ngăn ngừa lỗi nối nhầm hai đường giao cắt trên mặt chiếu 2D nhưng khác tầng cao độ (Cầu vượt và đường bên dưới).
- **Cấu trúc dữ liệu:**
  - `Way 501`: Ground Level Boulevard (nd: 51 -> 52 -> 53), `layer=0`, `oneway=no`.
  - `Way 502`: Flyover Skyway Bridge (nd: 54 -> 55 -> 56), `bridge=yes`, `layer=1`, `oneway=no`.
  - `Node 52` và `Node 55` có **tọa độ 2D giống hệt nhau** (lat=50.7750, lon=6.0839), nhưng là 2 OSM node riêng biệt thuộc 2 layer khác nhau.
- **Kỳ vọng:** Bộ tạo đồ thị giao thông KHÔNG ĐƯỢC PHÉP tạo liên kết chuyển làn giữa Way 501 và Way 502. Mesh cầu vượt phải được nâng độ cao z/y vượt qua đường mặt đất.

---

## 5. Harness Tự động hóa CI/CD (`scripts/run-tests.ps1`)

Harness được phát triển bằng PowerShell, cung cấp khả năng tự động hóa kiểm thử độc lập cho cả nhà phát triển cục bộ và pipeline CI.

### 5.1 Các tính năng cốt lõi
1. **Tự động dò tìm Unity Editor:** Quét các phiên bản Unity trong Unity Hub, ưu tiên Unity 6000.3.x, fallback về 2022.3.62f3, hoặc nhận diện biến môi trường `$env:UNITY_PATH`.
2. **Hỗ trợ đa nền tảng kiểm thử:** Chạy linh hoạt `EditMode`, `PlayMode`, hoặc cả hai (`Both`).
3. **Phân tích kết quả chuẩn NUnit XML:** Tự động đọc file XML do Unity Test Framework xuất ra, trích xuất số lượng test Passed/Failed/Skipped, thời gian chạy, và in chi tiết Failure Message + Stack Trace ra console.
4. **Cơ chế Timeout an toàn:** Ngăn chặn tình trạng Unity treo tiến trình trong batchmode (mặc định terminate sau 600 giây).
5. **Mã thoát tiêu chuẩn (Exit Codes):**
   - `0`: Tất cả test vượt qua thành công.
   - `1`: Có ít nhất 1 test thất bại, hoặc Unity gặp lỗi biên dịch / crash.

### 5.2 Hướng dẫn sử dụng

```powershell
# 1. Chạy kiểm tra cấu hình giả định (DryRun)
.\scripts\run-tests.ps1 -DryRun -TestPlatform Both

# 2. Chạy toàn bộ EditMode tests
.\scripts\run-tests.ps1 -TestPlatform EditMode

# 3. Chạy toàn bộ PlayMode tests với đường dẫn Unity chỉ định
.\scripts\run-tests.ps1 -TestPlatform PlayMode -UnityPath "C:\Program Files\Unity\Hub\Editor\2022.3.62f3\Editor\Unity.exe"

# 4. Chạy cả EditMode và PlayMode, dừng ngay khi gặp lỗi đầu tiên
.\scripts\run-tests.ps1 -TestPlatform Both -FailFast

# 5. Lọc kiểm thử theo category hoặc tên test
.\scripts\run-tests.ps1 -TestPlatform EditMode -TestCategory "OsmTopology" -TestFilter "Project.Tests.OsmTagTests*"
```

---

## 6. Tiêu chí Vượt qua các Quality Gates (G0 – G7)

| Gate | Milestone | Trách nhiệm QA / Tiêu chí nghiệm thu |
|---|---|---|
| **G0** | M0: Baseline | Khảo sát xong cấu hình phần cứng; chuẩn bị đủ 5 synthetic fixtures; script CI dry-run pass. |
| **G1** | M1: Unity Skeleton | UnityProject mở sạch không compiler errors; asmdef phân tách rõ ràng; không có UnityEditor API trong Runtime code. |
| **G2** | M2: Data & Projection | Canonical RoadNetworkData chuyển đổi WGS84 -> Unity meters với sai số < 0.05m; 5 synthetic fixtures pass toàn bộ EditMode tests. |
| **G3** | M3: Road Mesh | Mesh đường bám đúng canonical lane centerlines; có colliders; bridge tách tầng không bị xuyên thủng mesh; 10 lần regenerate không rò rỉ bộ nhớ. |
| **G4** | M4: TrafficSim Port | Code donor được port sạch sang Entities 1.x; graph adapter ánh xạ 1:1 với RoadNetworkData; xe chạy đúng chiều, không quay đầu phi lý. |
| **G5** | M5: Navigation & Rules | NavMeshSurface bake thành công; xe tuân thủ đèn đỏ và dừng an toàn trước xe trước; không dùng NavMesh tự do thay thế directed graph. |
| **G6** | M6: Performance & Real-world | Benchmark 50/100/500 xe có số liệu profiler thực; chạy ổn định trên 2 snapshot OSM thực tế; không crash. |
| **G7** | M7: Release Sign-off | Bộ tài liệu đầy đủ (README, ADR, License Notice); Clean clone build & test xanh từ đầu đến cuối. |

---

## 7. Phương pháp Đo lường Hiệu năng & Stress Test (M6-03)

Khi hệ thống bước vào giai đoạn M6, Agent F sẽ kích hoạt quy trình đo đạc hiệu năng với các tham số khắt khe:

1. **Điều kiện môi trường kiểm chuẩn:**
   - Máy thử nghiệm: AMD Ryzen 7 7840H, 40GB RAM, Windows 11 LTSC.
   - Fixed Timestep: `0.02s` (50 Hz).
   - Deterministic Random Seed: `42`.
   - Vị trí camera: Góc nhìn tổng quan cố định (Overhead Isometric View, FOV 60°).
2. **Các kịch bản tải trọng:**
   - **Baseline:** 50 xe trong khu vực bán kính 500m (chạy liên tục 5 phút).
   - **Medium Load:** 100 xe trong khu vực bán kính 1km (chạy liên tục 3 phút).
   - **High Stress:** 500 xe trong khu vực bán kính 1km (chạy liên tục 3 phút).
3. **Chỉ số đo đạc qua Unity Profiler:**
   - **FPS (Khung hình/giây):** Trung bình, Min 1% Low.
   - **CPU Main Thread Time (ms):** Thời gian xử lý trung bình mỗi frame.
   - **ECS System Execution Time (ms):** Thời gian chạy của CarFollowingSystem, MovementSystem, TrafficLightSystem.
   - **GC Alloc / Frame:** Lượng rác cấp phát bộ nhớ mỗi frame (Mục tiêu: 0 KB GC Alloc trong vòng lặp mô phỏng chính nhờ Burst/Unsafe code).
   - **Bộ nhớ tiêu thụ:** Bộ nhớ native của BlobAssets và Entities.

---

## 8. Bằng chứng Thực thi Kiểm thử Thực tế (Execution Evidence)

### 8.1 Lần chạy Toàn bộ Test Suite mới nhất (EditMode + PlayMode — 12/11/2026)
- **Lệnh thực thi:** `.\scripts\run-tests.ps1 -TestPlatform Both`
- **Phiên bản Unity:** Unity 2022.3.62f3 (Personal License, batchmode)
- **Mã thoát (Exit Code):** `0` (Success)
- **Tổng số test:** **19** | **Passed:** **19** | **Failed:** **0** | **Skipped:** **0** (Tỷ lệ đạt: **100%**)
- **Thời gian chạy EditMode:** 15.91 giây (16/16 passed)
- **Thời gian chạy PlayMode:** 17.17 giây (3/3 passed)
- **File nhật ký (Log):**
  - EditMode: `TestResults/Logs/unity-EditMode-20261112-033516.log`
  - PlayMode: `TestResults/Logs/unity-PlayMode-20261112-033532.log`
- **File kết quả NUnit XML:**
  - EditMode: `TestResults/results-EditMode.xml`
  - PlayMode: `TestResults/results-PlayMode.xml`

### 8.2 Bảng chi tiết kết quả từng ca kiểm thử EditMode (16/16 Passed)

| STT | Tên phương thức kiểm thử (Test Case) | Hạng mục / Tiêu chí nghiệm thu | Kết quả | Thời gian (s) |
|---|---|---|---|---|
| 1 | `Generate_CreatesValidHierarchyAndMeshes` | M3-01 / M3-02 Road mesh generation & colliders | **Passed** | 0.0404s |
| 2 | `GradeSeparation_ElevatesBridgeByLayerStep` | T-12 Bridge elevation by layer step | **Passed** | 0.0018s |
| 3 | `MapReaderAdapter_ExportsValidOsmXmlAndPopulatesMapReader` | M3-01 Backwards compatibility OSM export | **Passed** | 0.0244s |
| 4 | `RegenLifecycle_TenConsecutiveCycles_LeavesNoOrphans` | M3-04 / T-16 10x regeneration memory leak check | **Passed** | 0.0051s |
| 5 | `T04_OnewayYes_OnlyForwardFlow` | T-04 `oneway=yes` strictly forward flow | **Passed** | 0.0263s |
| 6 | `T05_OnewayMinusOne_OnlyReverseFlow` | T-05 `oneway=-1` reverse flow & inverted centerline | **Passed** | 0.0040s |
| 7 | `T06_Multilane_ForwardBackwardSplit` | T-06 Asymmetric multilane & turn:lanes bitmasks | **Passed** | 0.0040s |
| 8 | `T07_ExplicitWidth_MatchesSpecification` | T-07 Explicit 10.5m road width & lane dimensions | **Passed** | 0.0034s |
| 9 | `T08_MissingLaneAndWidth_InferredDefaults` | T-08 Inferred profile fallback & confidence flags | **Passed** | 0.0030s |
| 10 | `T09_BannedTurn_LeftTurnRestricted` | T-09 OSM `no_left_turn` relation bans left turn | **Passed** | 0.0035s |
| 11 | `T10_SimpleCrossroad_FourWayJunctionLinks` | T-10 4-way orthogonal junction & turn curves | **Passed** | 0.0025s |
| 12 | `T12_GradeSeparation_NoJunctionAcrossLayers` | T-12 Bridge layer=1 vs ground layer=0 no-junction | **Passed** | 0.0034s |
| 13 | `TrafficGraphBaker_BannedTurn_RestrictedInBlob` | M4-03 / T-09 Banned turn pruned in ECS BlobAsset | **Passed** | 0.0207s |
| 14 | `TrafficGraphBaker_GradeSeparation_NoCrossLayerSuccessorsInBlob` | M4-03 / T-12 Grade separation preserved in ECS BlobAsset | **Passed** | 0.0021s |
| 15 | `TrafficGraphBaker_Oneway_OnlyLegalFlowInBlob` | M4-03 / T-04 / T-05 One-way flow preserved in ECS BlobAsset | **Passed** | 0.0024s |
| 16 | `T15_NavMeshBake_ProducesValidDrivableNavMeshData` | F-07 / T-15 NavMeshRoadBaker generates valid NavMeshData | **Passed** | 0.0182s |

### 8.3 Bảng chi tiết kết quả từng ca kiểm thử PlayMode (3/3 Passed)

| STT | Tên phương thức kiểm thử (Test Case) | Hạng mục / Tiêu chí nghiệm thu | Kết quả | Thời gian (s) |
|---|---|---|---|---|
| 1 | `T17_VehicleSimulation_SpawnsAndMovesOnValidLanes` | F-06 / T-17 20 vehicle agents spawn & navigate on lane centerlines | **Passed** | 0.0354s |
| 2 | `T13_TrafficLight_CyclesPhases` | T-13 TrafficLightCycleSystem runs & updates signal countdown | **Passed** | 0.3121s |
| 3 | `T16_Regeneration_TenCycles_ZeroBlobLeak` | M5-05 / T-16 10 consecutive spawn/clear cycles with zero entity/Blob leak | **Passed** | 0.0042s |


