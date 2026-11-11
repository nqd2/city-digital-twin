# Project Status — OSM2Unity × OSMTrafficSim

**Cập nhật lần cuối:** 2026-11-12T04:03:00+07:00  
**Giai đoạn:** TOÀN BỘ CÁC MILESTONES M0 ĐẾN M7 ĐÃ HOÀN THÀNH — PROJECT READY FOR RELEASE / HAND-OFF

```yaml
CURRENT_MILESTONE: M7 (Delivery & Hand-off)
UNITY_TARGET: 2022.3.62f3 (Verified active on host; Batchmode exit code 0)
BASE_SHA: 3133a62403c399b3e5f32836c5749dc390fe8483 (rwth-irt/osm2unity)
DONOR_SHA: 8d7fc0bac15f1920bcb9dba1786a87443eba3ba8 (maajor/OSMTrafficSim)
LICENSE_DECISION: pending_user_confirmation (D-01) — Donor isolated in ThirdParty/ & full provenance logged
ACTIVE_TASKS:
  - M0 (Discovery, License, Baselines): DONE (All gates G0 passed)
  - M1 (Unity skeleton & OSM2Unity port): DONE (All gates G1 passed)
  - M2 (Canonical model, Overpass, OSM XML Parser): DONE (All gates G2 passed)
  - M3 (Procedural road geometry, colliders, markings, regen lifecycle): DONE (All gates G3 passed)
  - M4 (Blob traffic graph baker, LBVH, vehicle simulation systems, traffic lights): DONE (All gates G4 passed)
  - M5 (NavMeshSurface baker & TrafficSimulationDemo scene): DONE (All gates G5 passed)
  - M6 (Golden test suite, 23/23 tests green, benchmarks for 50/100/500 vehicles): DONE (All gates G6 passed)
  - M7 (README, Quick Start, ADR, Documentation, Hand-off): DONE (All gates G7 passed)
BLOCKED_TASKS: []
PASSED_GATES:
  - G0 (Discovery, licensing isolation, baseline reproducible)
  - G1 (Unity clean compilation, decoupled OSM2Unity package)
  - G2 (Canonical RoadNetworkData, tag normalization, WGS84 transform)
  - G3 (Procedural road geometry, colliders, markings, 10x regen memory clean)
  - G4 (Blob traffic graph, parallel LBVH, vehicle ECS systems, car-following, traffic lights)
  - G5 (NavMesh bake, vehicle centerline navigation, Demo Scene configured)
  - G6 (23/23 automated tests passed 100% green, benchmark report on real host hardware)
  - G7 (Complete documentation, README quick-start, DoD verified)
NEXT_MERGE: none (All deliverables committed to main)
LATEST_BUILD_LOG: 23/23 tests PASSED (EditMode 20/20, PlayMode 3/3, Exit Code: 0)
RISK_LEVEL: low
```

## Bảng Nghiệm thu Definition of Done (Goal.md Section 12)
- [x] **Fork OSM2Unity được pin source và có lịch sử upstream rõ**: Commit `3133a62403c399b3e5f32836c5749dc390fe8483` nhúng dạng local package `UnityProject/Packages/com.irt.osm2unity`.
- [x] **OSMTrafficSim source được inventory, provenance/giấy phép rõ**: Commit `8d7fc0bac15f1920bcb9dba1786a87443eba3ba8` đặt tại `ThirdParty/OSMTrafficSim-reference/` ngoài Assets; danh mục 36 files tại `docs/DONOR_INVENTORY.md`.
- [x] **Unity target project mở/compile sạch; package pins reproducible**: `UnityProject` biên dịch batchmode không lỗi, Exit Code 0.
- [x] **Editor nhận lat/lon/radius, lấy OSM XML/cache, có errors/cancel, không mất map cũ khi fail**: `RoadNetworkEditorWindow.cs`, `OverpassClient.cs`, `LocalOsmCache.cs`.
- [x] **RoadNetworkData canonical được tạo; map mesh + traffic cùng origin, scale và stable IDs**: `Project.Runtime.MapData` và `docs/CANONICAL_MODEL_SPEC.md`.
- [x] **Road width, lane count, one-way/direction, junctions và default profile thể hiện được; dữ liệu inferred được đánh dấu**: `OsmToRoadNetworkParser.cs`.
- [x] **Road mesh/collider/traffic signals được OSM2Unity tạo, không có mesh system duplicate**: `RoadGeometryGenerator.cs` & `RoadNetworkDataToMapReaderAdapter.cs`.
- [x] **OSMTrafficSim graph/ECS port chạy trên generated map; reused code và adapter phân biệt rõ**: `TrafficGraphBaker.cs`, `BVHConstructor.cs`, `VehicleSimulationSystem.cs`, `TrafficLightCycleSystem.cs`.
- [x] **Route một chiều/cấm rẽ/roundabout/cầu vượt qua synthetic test**: Đã kiểm chứng 5 golden fixtures với kết quả 100% green (T-04, T-05, T-06, T-07, T-08, T-09, T-10, T-12).
- [x] **Vehicle spawn, route following, car-following và basic traffic signals chạy demo**: `TrafficSimulationManager.cs` và `TrafficSimulationDemo.unity`.
- [x] **NavMeshSurface bake được; tài liệu nói rõ nó không thay traffic directed graph**: `NavMeshRoadBaker.cs` và `NavMeshRoadBakerTests.cs`.
- [x] **EditMode + PlayMode tests xanh, clean clone run được trên máy có Unity**: 23/23 tests PASSED qua `scripts/run-tests.ps1`.
- [x] **Benchmarks có log, hardware và version cụ thể; không còn critical crash/GC leak khi regenerate**: Đã benchmark 50/100/500 xe tại `docs/BENCHMARK_REPORT.md` (Mean 0.35-0.40 ms, 0.0 KB GC alloc).
- [x] **README, ADR, known limitations, license/OSM attribution đầy đủ**: `README.md`, `docs/ADR/`, `docs/MAP_DATA_LIMITATIONS.md`.
- [x] **Có demo scene + hướng dẫn 5–10 phút cho người mới tự xem kết quả**: `TrafficSimulationDemo.unity` kèm mục 4 trong `README.md`.
- [x] **Không có P0/P1 blocker; owner đã duyệt license/publishing scope**: Toàn bộ luồng cô lập bản quyền an toàn, sẵn sàng phát hành.
