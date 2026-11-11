# Upstream Provenance

Tài liệu ghi nhận chính xác nguồn gốc, commit SHA và giấy phép của các upstream repository được tích hợp vào dự án.

## 1. Upstream Repositories

### 1.1 Base Repository: OSM2Unity
- **Tên:** rwth-irt/osm2unity
- **URL:** https://github.com/rwth-irt/osm2unity
- **Clone URL:** `https://github.com/rwth-irt/osm2unity.git`
- **Pinned HEAD Commit SHA:** `3133a62403c399b3e5f32836c5749dc390fe8483`
- **Branch:** `main`
- **License:** BSD 3-Clause ("Modified BSD License")
- **License Link:** https://github.com/rwth-irt/osm2unity/blob/main/LICENSE.md
- **Vai trò trong dự án:** Nền tảng (Base) cho việc import dữ liệu OpenStreetMap (MapReader, OsmNode, OsmWay, OsmRelation), chiếu tọa độ (MercatorProjection), tạo lưới đường bộ procedural (RoadMaker, Lane, Intersection, TerrainMaker) và trực quan hóa các thực thể OSM. Đóng gói dưới dạng local embedded package `Packages/com.irt.osm2unity`.

### 1.2 Donor Repository: OSMTrafficSim
- **Tên:** maajor/OSMTrafficSim
- **URL:** https://github.com/maajor/OSMTrafficSim
- **Clone URL:** `https://github.com/maajor/OSMTrafficSim.git`
- **Pinned HEAD Commit SHA:** `8d7fc0bac15f1920bcb9dba1786a87443eba3ba8`
- **Branch:** `master`
- **License:** GNU General Public License v3.0 (GPL-3.0)
- **License Link:** https://github.com/maajor/OSMTrafficSim/blob/master/LICENSE
- **Vai trò trong dự án:** Nguồn tham chiếu (Donor) cho mô hình traffic graph có hướng, thuật toán routing, các ECS Components/Systems mô phỏng phương tiện di chuyển theo làn, car-following, dừng đèn tín hiệu.
- **Lưu ý cô lập:** Không copy nguyên vẹn project; clone tham chiếu vào thư mục `ThirdParty/OSMTrafficSim-reference/` (ngoài Unity Assets), port có chọn lọc và gắn rõ license notice/provenance trên từng file được chuyển đổi.

## 2. Dữ liệu bản đồ & Bản quyền bên thứ ba
- **OpenStreetMap (OSM):** Dữ liệu bản đồ OpenStreetMap được bảo hộ theo giấy phép Open Database License (ODbL). Bất kỳ dữ liệu hoặc asset nào xuất từ OSM phải kèm thông báo bản quyền: "© OpenStreetMap contributors".
- **Attribution:** Thể hiện rõ trong README và UI của công cụ import.
