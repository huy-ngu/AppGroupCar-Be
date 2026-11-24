# Hướng Dẫn Tích Hợp Luồng Đặt Ghế & API Cho Frontend

Tài liệu này quy định **luồng nghiệp vụ (Business Flow)**, **đặc tả WebSocket Hub**, và **danh sách các REST API** cần gọi để hoàn thiện chức năng đặt vé xe khách thời gian thực.

---

## 1. Thông Tin Kết Nối WebSocket (SignalR)

* **Hub Endpoint:** `/hubs/seat`
* **Xác thực:** JWT Token (gửi qua `accessTokenFactory` / query param `access_token`)
* **Phương thức gọi lên Server (Client $\rightarrow$ Server):**
  * `JoinShowtime(showtimeId)`: Đưa socket vào phòng nhận thông báo của chuyến xe.
  * `LeaveShowtime(showtimeId)`: Rời khỏi phòng nhận thông báo khi thoát màn hình.
* **Sự kiện nhận từ Server (Server $\rightarrow$ Client):**
  * **Tên sự kiện:** `"SeatStatusChanged"`
  * **Payload:**
    ```json
    {
      "showtimeId": "c3a9d9e6-xxxx-xxxx-xxxx-xxxxxxxxxxxx",
      "seatNumbers": ["A1", "A2"],
      "status": "Holding",
      "timestamp": "2026-11-24T12:00:00Z"
    }
    ```

### Bảng Ý Nghĩa Trạng Thái Ghế
* **`Available`** (Mã `0`): Ghế trống $\rightarrow$ Cho phép người dùng click chọn.
* **`Holding`** (Mã `3`): Ghế đang được giữ chỗ 15 phút $\rightarrow$ Đổi màu cam, vô hiệu hóa click (không cho người khác chọn).
* **`Booked`** (Mã `1`): Ghế đã bán / đã thanh toán thành công $\rightarrow$ Đổi màu đỏ, vô hiệu hóa click.
* **`Disabled`** (Mã `2`): Ghế hỏng / nhà xe khóa $\rightarrow$ Đổi màu xám, vô hiệu hóa click.

---

## 2. Luồng Nghiệp Vụ Từng Bước (Step-by-Step Flow)

```mermaid
sequenceDiagram
    autonumber
    actor User as Khách hàng
    participant FE as Frontend
    participant WS as SignalR (/hubs/seat)
    participant API as REST API Backend

    %% BƯỚC 1: VÀO MÀN HÌNH
    Note over User, API: BƯỚC 1: Mở màn hình chuyến xe
    User->>FE: Chọn chuyến xe (showtimeId)
    FE->>API: GET /showtimes/{showtimeId}/seats
    API-->>FE: Danh sách trạng thái tất cả ghế (Snapshot ban đầu)
    FE->>WS: Kết nối socket & gọi JoinShowtime(showtimeId)

    %% BƯỚC 2: BẤM GIỮ CHỖ
    Note over User, API: BƯỚC 2: Chọn ghế và Giữ chỗ (15 phút)
    User->>FE: Chọn ghế A1, A2 & bấm "Tiến hành giữ chỗ"
    FE->>API: POST /bus-bookings
    alt Ghế đã bị người khác giữ trước
        API-->>FE: 409 Conflict ("Một hoặc nhiều ghế đã được người khác giữ...")
        FE->>User: Thông báo lỗi, yêu cầu chọn ghế khác
    else Giữ chỗ thành công
        API-->>FE: 201 Created (bookingId, expireAt = Now + 15m)
        API-)WS: Broadcast "SeatStatusChanged" (SeatNumbers: ["A1", "A2"], Status: "Holding")
        WS--)FE: Mọi người xem cùng chuyến nhận event -> Ghế A1, A2 đổi màu cam (Holding)
        FE->>User: Hiển thị đồng hồ đếm ngược 15:00 & thông tin thanh toán
    end

    %% BƯỚC 3A: THANH TOÁN
    Note over User, API: BƯỚC 3A: Thanh toán thành công
    User->>FE: Hoàn tất thanh toán
    FE->>API: POST /bus-bookings/{bookingId}/confirm-payment
    API-->>FE: 200 OK (Đơn đổi thành Paid/Cash, phát hành vé chính thức)
    API-)WS: Broadcast "SeatStatusChanged" (SeatNumbers: ["A1", "A2"], Status: "Booked")
    WS--)FE: Mọi người xem cùng chuyến nhận event -> Ghế A1, A2 đổi màu đỏ (Booked)

    %% BƯỚC 3B: HỦY ĐƠN
    Note over User, API: BƯỚC 3B: Người dùng chủ động Hủy giữ chỗ
    User->>FE: Bấm "Hủy giữ chỗ" / "Chọn lại chuyến"
    FE->>API: POST /bus-bookings/{bookingId}/cancel
    API-->>FE: 200 OK (Đơn đổi thành Cancelled)
    API-)WS: Broadcast "SeatStatusChanged" (SeatNumbers: ["A1", "A2"], Status: "Available")
    WS--)FE: Mọi người xem cùng chuyến nhận event -> Ghế A1, A2 đổi về màu xanh (Available)

    %% BƯỚC 3C: HẾT HẠN TỰ ĐỘNG
    Note over User, API: BƯỚC 3C: Hết 15 phút không thanh toán
    Note over API: Hangfire Worker quét thấy đơn quá hạn ExpireAt
    API-)WS: Broadcast "SeatStatusChanged" (SeatNumbers: ["A1", "A2"], Status: "Available")
    WS--)FE: Mọi người xem cùng chuyến nhận event -> Ghế A1, A2 tự động xanh trở lại

    %% BƯỚC 4: RỜI MÀN HÌNH
    Note over User, API: BƯỚC 4: Rời khỏi trang sơ đồ ghế
    User->>FE: Thoát khỏi trang
    FE->>WS: Gọi LeaveShowtime(showtimeId) & ngắt kết nối socket
```

---

## 3. Danh Sách Các REST API Cần Gọi

### 3.1. Lấy sơ đồ ghế ban đầu của chuyến xe
* **Method:** `GET`
* **URL:** `/showtimes/{showtimeId}/seats`
* **Headers:** `Authorization: Bearer <token>`
* **Response (200 OK):**
  ```json
  {
    "code": 200,
    "message": "Success",
    "data": [
      { "seatNumber": "A1", "status": "Available" },
      { "seatNumber": "A2", "status": "Holding" },
      { "seatNumber": "A3", "status": "Booked" },
      { "seatNumber": "A4", "status": "Disabled" }
    ]
  }
  ```

---

### 3.2. Tạo đơn giữ chỗ (Khóa ghế 15 phút)
* **Method:** `POST`
* **URL:** `/bus-bookings`
* **Headers:** 
  * `Content-Type: application/json`
  * `Authorization: Bearer <token>`
* **Request Body:**
  ```json
  {
    "showtimeId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
    "pickupLocationId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
    "dropoffLocationId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
    "seatNumbers": ["A1", "A2"]
  }
  ```
* **Response Thành công (201 Created):**
  * Đơn hàng ở trạng thái `Holding` (`0`).
  * `expireAt`: Mốc thời gian ISO hết hạn giữ chỗ (đúng 15 phút sau). Dùng trường này để chạy đồng hồ đếm ngược trên giao diện.
* **Response Tranh chấp vé (409 Conflict):**
  * Ghế đã bị người khác chọn trước trong lúc thao tác. Hiển thị thông báo `message` cho khách hàng chọn lại ghế.

---

### 3.3. Xác nhận thanh toán thành công (Chuyển sang "Đã đặt")
* **Method:** `POST`
* **URL:** `/bus-bookings/{bookingId}/confirm-payment`
* **Headers:** 
  * `Content-Type: application/json`
  * `Authorization: Bearer <token>`
* **Request Body:**
  ```json
  {
    "status": 2
  }
  ```
  *(Giá trị `status`: `2` = Paid - Đã thanh toán online; `1` = Cash - Xác nhận thanh toán tiền mặt khi lên xe).*
* **Response (200 OK):**
  * Trả về thông tin vé đã được xuất chính thức kèm mã vé `ticketCode`.

---

### 3.4. Khách hàng chủ động hủy giữ chỗ (Nhả ghế tức thì)
* **Method:** `POST`
* **URL:** `/bus-bookings/{bookingId}/cancel`
* **Headers:** `Authorization: Bearer <token>`
* **Request Body:** Không có (Empty)
* **Response (200 OK):**
  * Đơn chuyển sang `Cancelled`, ghế được giải phóng ngay lập tức trên hệ thống.

---

## 4. Hai Quy Tắc Cốt Lõi Phía Frontend Cần Tuân Thủ

1. **Cập nhật UI cục bộ theo Event WebSocket:**
   Khi nhận được event `"SeatStatusChanged"`:
   * Kiểm tra nếu `showtimeId` trong payload trùng với chuyến xe đang mở.
   * Cập nhật trực tiếp trạng thái của các ghế có trong `seatNumbers` sang `status` mới trong state màn hình mà **không cần gọi lại API GET**.
2. **Quy tắc Resync khi mạng bị đứt (Reconnection):**
   Nếu thiết bị bị mất mạng (4G chập chờn) và sau đó tự kết nối lại thành công (`onreconnected`):
   * **Bắt buộc** gọi lại ngay API `GET /showtimes/{showtimeId}/seats` để tải lại snapshot mới nhất, bù đắp các event bị bỏ lỡ trong thời gian offline.
   * Gọi lại `JoinShowtime(showtimeId)` để đảm bảo socket đăng ký lại vào phòng chuyến xe.
