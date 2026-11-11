# License Decisions & Assessment (M0-04)

## 1. Giấy phép các thành phần nguồn
- **OSM2Unity:** BSD-3-Clause ("Modified BSD License"). Cho phép tái phân phối cả dạng mã nguồn và nhị phân, cho phép đóng mã nguồn (commercial/closed-source) miễn là giữ nguyên thông báo bản quyền gốc.
- **OSMTrafficSim:** GNU General Public License v3.0 (GPL-3.0). Là giấy phép "copyleft mạnh". Nếu mã nguồn hoặc bản build phái sinh chứa/link trực tiếp với mã nguồn GPL-3.0 thì toàn bộ tác phẩm kết hợp (work as a whole) phải được phân phối theo GPL-3.0 khi phát hành công khai.
- **Dữ liệu OpenStreetMap (ODbL):** Bắt buộc ghi nhận nguồn dữ liệu ("© OpenStreetMap contributors").

## 2. Quyết định phân phối (D-01)
- **Tình trạng hiện tại:** Đang chờ người dùng / chủ dự án xác nhận mục tiêu phát hành:
  - Lựa chọn 1: Open-source (GPL-3.0) — Tích hợp trực tiếp mã nguồn OSMTrafficSim ECS.
  - Lựa chọn 2: Closed-source / Private Internal — Chỉ dùng nội bộ không phân phối nhị phân ra bên ngoài, hoặc clean-room reimplementation dựa trên thuật toán donor.
- **Nguyên tắc cô lập an toàn trong lúc phát triển:**
  - Kho tham chiếu OSMTrafficSim đặt độc lập tại `ThirdParty/OSMTrafficSim-reference/` ngoài thư mục Unity Assets.
  - Mọi file được port sang thư mục `Assets/Project/Runtime/Traffic/` phải ghi rõ header nguồn và thông báo bản quyền GPL-3.0.
  - Không tự ý publish public repository trước khi chủ dự án phê duyệt.
