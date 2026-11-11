# Project Status — OSM2Unity × OSMTrafficSim

**Cập nhật lần cuối:** 2026-11-12T02:22:00+07:00  
**Giai đoạn:** Hoàn thành Milestone M0 & M1; Chuyển tiếp sang Milestone M2 (OSM Data & Importer) và M3/M4

```yaml
CURRENT_MILESTONE: M2
UNITY_TARGET: 2022.3.62f3 (Verified active on host; Batchmode exit code 0)
BASE_SHA: 3133a62403c399b3e5f32836c5749dc390fe8483 (rwth-irt/osm2unity)
DONOR_SHA: 8d7fc0bac15f1920bcb9dba1786a87443eba3ba8 (maajor/OSMTrafficSim)
LICENSE_DECISION: pending_user_confirmation (D-01) — Donor isolated in ThirdParty/
ACTIVE_TASKS:
  - M0-01 (Upstream freeze & provenance): DONE
  - M0-02 (OSM2Unity code inventory): DONE (docs/O2U_INVENTORY.md)
  - M0-03 (OSMTrafficSim code inventory): DONE (docs/DONOR_INVENTORY.md)
  - M0-04 (License & redistribution review): DONE (docs/LICENSE_DECISIONS.md)
  - M0-05 (Environment baseline & test harness): DONE (scripts/run-tests.ps1, TestData/Synthetic/)
  - M0-06 (Architecture ADR-001): DONE (docs/ADR/ADR-001-Architecture-Layout-and-Contracts.md)
  - M1-01 (Target project bootstrap): DONE (UnityProject initialized)
  - M1-02 (Split optional samples/XR): DONE (OSM2Unity package decoupled)
  - M1-03 (Baseline importer smoke & batchmode build): DONE (Batchmode Exit Code: 0)
  - M1-04 (Assembly & asset audit): DONE (OSM2Unity.dll & OSM2Unity.Editor.dll clean)
  - M2-02 (Coordinate transform contract): DONE (docs/CANONICAL_MODEL_SPEC.md)
  - M2-04 (Canonical RoadNetworkData C# DTOs): DONE (14/14 unit tests passed)
  - M2-01 (OSM acquisition & Overpass client): IN_PROGRESS
  - M2-03 (OSM Parser normalization adapter): IN_PROGRESS
BLOCKED_TASKS: []
PASSED_GATES:
  - G0 (Discovery, licensing isolation, baseline reproducible)
  - G1 (Unity clean compilation, decoupled OSM2Unity package)
NEXT_MERGE: feat/M2-osm-canonical-parser
LATEST_BUILD_LOG: Unity 2022.3.62f3 batchmode compile clean (Exit Code: 0)
RISK_LEVEL: low
```

## Chi tiết tiến độ & Gates đã đạt
- **Gate G0 PASSED**: Hoàn thành inventory 22 class của OSM2Unity và 36 class của OSMTrafficSim; xác định chính xác các điểm thiếu hụt (projection EPSG:3395 vs 3857, thiếu oneway=-1, thiếu turn:lanes, thiếu restriction relations, layer phân tầng cầu vượt). Cách ly bản quyền an toàn.
- **Gate G1 PASSED**: Project `UnityProject` mở và biên dịch sạch hoàn toàn bằng Unity batchmode không có lỗi, package `com.irt.osm2unity` được nhúng cục bộ và gỡ bỏ hoàn toàn phụ thuộc bắt buộc vào OpenXR/VR.
- **Milestone M2 Sơ bộ**: Đã hoàn thiện toàn bộ đặc tả `docs/CANONICAL_MODEL_SPEC.md` và mã nguồn C# DTO `RoadNetworkData` với 14/14 unit test xanh (100% pass), giải quyết triệt để lỗi lượng tử hóa số thực và sai số độ cong quả đất.
