# Hướng Dẫn Tích Hợp Frontend: Luồng Giữ Chỗ Ghế Xe Khách Hoàn Toàn Trên Redis (Cấp Độ 2)

Tài liệu này quy định **luồng nghiệp vụ**, **kết nối WebSocket (SignalR)**, **danh sách màn hình** và **chi tiết các REST API** cho cơ chế **Lưu trạng thái giữ chỗ 100% trên Redis** của mảng Đặt vé Xe khách.

---

## 1. Các Nguyên Tắc Cốt Lõi Của Cơ Chế Giữ Chỗ Redis (Frontend Cần Nắm)

1. **Giữ chỗ chưa tạo đơn trong Database:**
   * Khi gọi `POST /bus-bookings`, phiên giữ chỗ được tạo nguyên tử trên **Redis** với thời hạn **15 phút (`900 giây`)**, trả về `bookingId` (chính là `holdId` trên Redis) và `expireAt` (mốc UTC hết hạn).
   * Đơn hàng chỉ thực sự được ghi xuống SQL Server khi khách **Hoàn tất thanh toán Online** (`POST /api/payments/orders`) hoặc **Xác nhận trả tiền mặt khi lên xe** (`POST /bus-bookings/{bookingId}/confirm-payment` với `status = 1`).
2. **Giới hạn số ghế mỗi lần giữ:**
   * Tối đa **6 ghế / lần**. Nếu gửi quá 6 ghế, API trả về `400 Bad Request`.
3. **Tự động đổi bộ ghế trên cùng chuyến xe (1 phiên hoạt động / User / Chuyến):**
   * Nếu cùng 1 User đang giữ ghế `["A1", "A2"]` trên chuyến `X`, sau đó quay lại chọn bộ ghế mới `["A2", "A3"]` và gọi lại `POST /bus-bookings` trên cùng chuyến `X`:
     * Backend **tự động nhả `A1`** (bắn WebSocket `"Available"` cho `A1`) và **giữ mới `A2, A3`** với thời hạn 15 phút mới (trả về `bookingId` mới).
     * Frontend **không cần** gọi API `cancel` phiên cũ trước khi chọn lại ghế trên cùng chuyến, nhưng **phải cập nhật sang `bookingId` và `expireAt` mới nhất** vừa trả về.
     * Nếu một trong các ghế mới bị người khác giữ mất (trả về `409 Conflict`), phiên giữ chỗ cũ của User vẫn được giữ nguyên an toàn.
4. **Khôi phục phiên giữ chỗ khi F5 / Tải lại ứng dụng:**
   * Các API `GET /bus-bookings/me`, `GET /bus-bookings/{id}`, `GET /bus-bookings/{id}/detail` đều tự động đọc các phiên đang `Holding` còn hạn trên Redis và trả về cùng cấu trúc DTO như đơn trong Database (`status = 0` — `Holding`, có `expireAt`).
5. **Tự động nhả ghế đúng hạn trên RAM:**
   * Khi hết 15 phút mà chưa thanh toán, Worker trên Redis (`SeatHoldExpirationWorker`, chu kỳ 3 giây) tự xóa khóa ghế và bắn sự kiện SignalR `"SeatStatusChanged"` (`status: "Available"`) tới tất cả người đang mở chuyến xe.

---

## 2. Tổng Quan Các Màn Hình Liên Quan & API Tương Ứng

| STT | Màn hình | API & WebSocket sử dụng |
| :--- | :--- | :--- |
| **1** | **Màn hình Sơ đồ ghế & Chọn điểm đón/trả** | • `GET /showtimes/{showtimeId}/seat-map` *(hoặc `/seats` + `/seat-layout`)*<br>• SignalR `/hubs/seat` (`JoinShowtime`, `LeaveShowtime`, event `"SeatStatusChanged"`)<br>• `POST /bus-bookings` *(Khóa ghế 15 phút trên Redis)* |
| **2** | **Màn hình Thanh toán Phiên Giữ Chỗ (Đếm ngược 15 phút)** | • `GET /bus-bookings/{bookingId}/detail` *(Khôi phục thông tin & `expireAt` khi F5)*<br>• **Thanh toán Online:** `GET /api/wallet/me` + `POST /api/payments/orders` + SignalR `/hubs/payment`<br>• **Tiền mặt khi lên xe:** `POST /bus-bookings/{bookingId}/confirm-payment` (`status: 1`)<br>• **Hủy giữ chỗ ngay:** `POST /bus-bookings/{bookingId}/cancel` |
| **3** | **Màn hình Danh sách Vé của tôi ( Tiếp tục thanh toán / Hủy vé)** | • `GET /bus-bookings/me` *(Các phiên `Holding` trên Redis nằm ở đầu danh sách)*<br>• `GET /bus-bookings/{bookingId}/detail`<br>• `POST /bus-bookings/{bookingId}/cancel` |
| **4** | **Màn hình Quản lý Ghế của Nhân viên Nhà xe (`STAFF_COMPANY`)** | • `PATCH /seat-status-histories/status` *(Khóa/Mở ghế `Disabled` / `Available`)* |

---

## 3. Đặc Tả Kết Nối WebSocket Sơ Đồ Ghế (`/hubs/seat`)

* **Hub Endpoint:** `/hubs/seat`
* **Xác thực:** JWT Token (qua `accessTokenFactory` / query string `access_token`)
* **Method gọi từ Client lên Server:**
  * `JoinShowtime(showtimeId)`: Tham gia nhóm `showtime-{showtimeId}` ngay khi mở sơ đồ ghế.
  * `LeaveShowtime(showtimeId)`: Rời nhóm khi thoát màn hình sơ đồ ghế.
* **Sự kiện nhận từ Server về Client:**
  * **Tên sự kiện:** `"SeatStatusChanged"`
  * **Payload:**
    ```json
    {
      "showtimeId": "c3a9d9e6-xxxx-xxxx-xxxx-xxxxxxxxxxxx",
      "seatNumbers": ["A1", "A2"],
      "status": "Holding",
      "timestamp": "2026-11-30T04:30:00Z"
    }
    ```
  * **Các giá trị `status` trong sự kiện:**
    * `"Available"`: Ghế trống (nhả giữ chỗ, hết hạn 15 phút trên Redis, khách hủy vé, hoặc nhà xe mở khóa ghế).
    * `"Holding"`: Ghế vừa được người dùng giữ chỗ tạm thời 15 phút trên Redis.
    * `"Booked"`: Ghế đã chốt đặt vé thành công (đã thanh toán Online hoặc xác nhận Tiền mặt).
    * `"Disabled"`: Ghế bị nhà xe khóa phục vụ vận hành/bảo trì.

---

## 4. Luồng Nghiệp Vụ & Gọi API Chi Tiết Từng Bước

```mermaid
sequenceDiagram
    autonumber
    actor User as Khách hàng
    participant FE as Frontend
    participant SeatWS as SignalR (/hubs/seat)
    participant API as Backend REST API
    participant PayWS as SignalR (/hubs/payment)

    Note over User, API: BƯỚC 1: Mở sơ đồ ghế chuyến xe
    FE->>API: GET /showtimes/{showtimeId}/seat-map
    API-->>FE: Sơ đồ layout + trạng thái ghế (đã phủ các ghế Holding từ Redis)
    FE->>SeatWS: Kết nối /hubs/seat & gọi JoinShowtime(showtimeId)

    Note over User, API: BƯỚC 2: Chọn ghế (tối đa 6 ghế) & Giữ chỗ trên Redis
    User->>FE: Chọn điểm đón/trả + ghế ["A1", "A2"] -> Xác nhận giữ chỗ
    FE->>API: POST /bus-bookings
    alt Trùng ghế đang được người khác giữ hoặc đã đặt (409)
        API-->>FE: 409 Conflict (kèm mảng ghế bị trùng trong lỗi)
        FE->>API: (Tùy chọn) Đồng bộ lại trạng thái ghế & yêu cầu khách chọn ghế khác
    else Redis tạm thời gián đoạn (503)
        API-->>FE: 503 Service Unavailable
        FE->>User: Thông báo thử lại sau ít giây
    else Giữ chỗ Redis thành công (200 / code: 201)
        API-->>FE: bookingId (= holdId), status = 0 (Holding), expireAt (+15 phút)
        API-)SeatWS: Broadcast "SeatStatusChanged" (Holding)
        FE->>User: Chuyển sang Màn hình Thanh toán & đếm ngược theo expireAt
    end

    Note over User, PayWS: BƯỚC 3A: Thanh toán Online (Ví hoặc VietQR)
    FE->>API: POST /api/payments/orders { orderType: 1, orderId: bookingId, paymentMethod: 1|2|3 }
    alt Trừ đủ bằng Ví (status = 2 - Succeeded)
        API-->>FE: Xuất vé DB thành công & xóa Hold trên Redis
        API-)SeatWS: Broadcast "SeatStatusChanged" (Booked)
    else Quét VietQR (status = 1 - Pending)
        FE->>PayWS: JoinPayment(qrTransferInfo.code)
        PayWS--)FE: Nhận "PaymentCompleted" -> Xuất vé DB thành công
        API-)SeatWS: Broadcast "SeatStatusChanged" (Booked)
    end

    Note over User, API: BƯỚC 3B: Chọn trả Tiền mặt khi lên xe
    FE->>API: POST /bus-bookings/{bookingId}/confirm-payment { status: 1 }
    API-->>FE: 200 OK (Tạo đơn DB Cash & xóa Hold trên Redis)
    API-)SeatWS: Broadcast "SeatStatusChanged" (Booked)

    Note over User, API: BƯỚC 3C: Hủy giữ chỗ hoặc Quá 15 phút tự hết hạn
    opt Khách bấm Hủy giữ chỗ
        FE->>API: POST /bus-bookings/{bookingId}/cancel
        API-->>FE: 200 OK (Xóa Hold trên Redis ngay lập tức)
    end
    API-)SeatWS: Broadcast "SeatStatusChanged" (Available)
```

---

### 4.1. Màn hình 1: Tải Sơ Đồ Ghế & Tạo Phiên Giữ Chỗ Redis

#### A. Lấy cấu trúc Layout và trạng thái ghế (đã gộp dữ liệu Redis)
* **Method & URL:** `GET /showtimes/{showtimeId}/seat-map`
  *(Hoặc gọi lẻ `GET /showtimes/{showtimeId}/seats` nếu chỉ cần làm mới danh sách trạng thái ghế khi reconnect WebSocket).*
* **Response `data`:**
  ```json
  {
    "showtimeId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
    "seatLayout": {
      "id": "8b12c3d4-xxxx-xxxx-xxxx-xxxxxxxxxxxx",
      "seatLayoutName": "Giường nằm 34 chỗ",
      "seatCapacity": 34,
      "layoutJson": { },
      "description": "Xe 2 tầng"
    },
    "seats": [
      { "seatNumber": "A1", "status": "Available" },
      { "seatNumber": "A2", "status": "Holding" },
      { "seatNumber": "A3", "status": "Booked" },
      { "seatNumber": "A4", "status": "Disabled" }
    ]
  }
  ```

#### B. Tạo phiên giữ chỗ 15 phút trên Redis
* **Method & URL:** `POST /bus-bookings`
* **Headers:** `Authorization: Bearer <token>`
* **Request Body:**
  ```json
  {
    "showtimeId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
    "pickupLocationId": "11111111-1111-1111-1111-111111111111",
    "dropoffLocationId": "22222222-2222-2222-2222-222222222222",
    "seatNumbers": ["A1", "A2"]
  }
  ```
* **Response Thành công (`200 OK` với `code: 201`):**
  ```json
  {
    "code": 201,
    "message": "Create success",
    "data": {
      "bookingId": "9f8e7d6c-5b4a-3210-fedc-ba9876543210",
      "showtimeId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
      "userId": "aaaa1111-xxxx-xxxx-xxxx-xxxxxxxxxxxx",
      "pickupLocationId": "11111111-1111-1111-1111-111111111111",
      "dropoffLocationId": "22222222-2222-2222-2222-222222222222",
      "totalPrice": 400000,
      "status": 0,
      "expireAt": "2026-11-30T04:45:00Z",
      "departureDate": "2026-12-05",
      "departureTime": "22:00:00",
      "seatCount": 2,
      "startPoint": { "locationId": "...", "locationName": "Bến xe Mỹ Đình", "stopType": "Start", "sequence": 1 },
      "endPoint": { "locationId": "...", "locationName": "Bến xe Vinh", "stopType": "End", "sequence": 4 },
      "seats": [
        { "seatId": "...", "seatNumber": "A1", "ticketCode": "BUS-...", "isCheckedIn": false, "checkedInAt": null },
        { "seatId": "...", "seatNumber": "A2", "ticketCode": "BUS-...", "isCheckedIn": false, "checkedInAt": null }
      ]
    }
  }
  ```
* **Các mã lỗi cần xử lý tại Frontend:**
  * `400 Bad Request`: Chọn quá 6 ghế (`"Chỉ được giữ tối đa 6 ghế mỗi lần"`), trùng số ghế trong mảng gửi lên, hoặc điểm đón/trả không hợp lệ.
  * `409 Conflict`: Một hoặc nhiều ghế vừa bị người khác giữ chỗ trên Redis hoặc đã đặt trước đó (danh sách mã ghế bị trùng nằm trong trường `errors` / `data` của lỗi trả về) $\rightarrow$ Yêu cầu khách bỏ chọn các ghế trùng đó.
  * `503 Service Unavailable`: Dịch vụ Redis tạm thời gián đoạn $\rightarrow$ Hiển thị thông báo yêu cầu thử lại sau vài giây.

---

### 4.2. Màn hình 2: Thanh Toán Phiên Đang Giữ Chỗ & Đồng Hồ Đếm Ngược

1. **Cách tính đồng hồ đếm ngược chuẩn xác:**
   * Dựa vào trường `expireAt` (chuẩn ISO UTC) trả về từ `POST /bus-bookings` hoặc `GET /bus-bookings/{bookingId}/detail`:
     `remainingSeconds = Math.max(0, Math.floor((new Date(expireAt).getTime() - Date.now()) / 1000))`
   * Nếu người dùng F5 tải lại trang thanh toán: gọi `GET /bus-bookings/{bookingId}/detail`.
     * Nếu phiên vẫn còn hạn trên Redis: API trả về `200 OK` kèm `status = 0` (`Holding`) và `expireAt` để chạy tiếp đồng hồ.
     * Nếu đã quá 15 phút hết hạn: API trả về `404 Not Found` $\rightarrow$ Thông báo hết thời gian giữ chỗ và điều hướng quay về Màn hình Sơ đồ ghế.

2. **Chốt đơn từ Phiên giữ chỗ Redis (2 hình thức):**
   * **Hình thức 1 — Thanh toán Online (Ví / VietQR / Ví + VietQR):**
     * Gọi `POST /api/payments/orders` với:
       ```json
       {
         "orderType": 1,
         "orderId": "<bookingId_của_phiên_giữ_chỗ>",
         "paymentMethod": 1
       }
       ```
       *(`paymentMethod`: `1` = Ví, `2` = VietQR 100%, `3` = Ví + VietQR phần thiếu — xem chi tiết trong `FRONTEND_WALLET_PAYMENT_GUIDE.md`).*
     * **Lưu ý trường hợp chuyển khoản trễ sát nút 15 phút:** Nếu khách chuyển khoản VietQR đúng lúc phiên giữ ghế vừa hết hạn, SignalR `/hubs/payment` sẽ bắn sự kiện `"PaymentToppedUpOrderExpired"`. Tiền chuyển khoản đã nằm sẵn trong số dư Ví của khách $\rightarrow$ Frontend đưa khách quay lại sơ đồ ghế chọn ghế mới và thanh toán 1 chạm (`paymentMethod = 1`).
   * **Hình thức 2 — Thanh toán Tiền mặt khi lên xe (`Cash`):**
     * **Method & URL:** `POST /bus-bookings/{bookingId}/confirm-payment`
     * **Headers:** `Authorization: Bearer <token>`
     * **Request Body:**
       ```json
       {
         "status": 1
       }
       ```
       *(Lưu ý: Giá trị `status: 2` (`Paid`) không được phép gọi vào endpoint này; mọi giao dịch trả trước `Paid` bắt buộc đi qua `/api/payments/orders`).*

3. **Khách chủ động bấm "Hủy giữ chỗ / Chọn chuyến khác":**
   * **Method & URL:** `POST /bus-bookings/{bookingId}/cancel`
   * **Headers:** `Authorization: Bearer <token>`
   * **Request Body:** Trống (`Empty`)
   * **Kết quả:** Phiên giữ chỗ trên Redis bị xóa ngay lập tức (miễn phí 100%), ghế chuyển về `"Available"` trên toàn bộ màn hình đang xem chuyến.

---

### 4.3. Màn hình 3: Danh Sách Vé Của Tôi (`GET /bus-bookings/me`)

* **Method & URL:** `GET /bus-bookings/me`
* **Headers:** `Authorization: Bearer <token>`
* **Hành vi dữ liệu:**
  * Backend tự động gộp **các phiên đang giữ chỗ còn hạn trên Redis (`status = 0` — `Holding`) lên đầu danh sách**, tiếp theo là các vé đã chốt trong Database (`status = 1` — `Cash`, `status = 2` — `Paid`, `status = 3` — `Cancelled`).
  * **Xử lý phía Frontend trên từng dòng đơn hàng:**
    * Nếu `status == 0` (`Holding`) và `new Date(expireAt) > Date.now()`: Cho phép người dùng bấm **"Tiếp tục thanh toán"** (điều hướng tới Màn hình Thanh toán với `bookingId`) hoặc bấm **"Hủy giữ chỗ"** (`POST /bus-bookings/{bookingId}/cancel`).
    * Nếu `status == 1` (`Cash`) hoặc `status == 2` (`Paid`): Hiển thị mã vé `seats[].ticketCode` và cho phép bấm **"Hủy vé"** (`POST /bus-bookings/{bookingId}/cancel` — tự động áp dụng quy tắc hoàn tiền `>= 24h` hoàn 100%, `4h – 24h` hoàn 80%, `< 4h` chặn hủy).

---

### 4.4. Màn hình 4: Khóa / Mở Ghế Của Nhân Viên Nhà Xe (`STAFF_COMPANY`)

* **Method & URL:** `PATCH /seat-status-histories/status`
* **Headers:** `Authorization: Bearer <token>` (Role `STAFF_COMPANY`)
* **Quy tắc mới khi giữ chỗ nằm trên Redis:**
  1. Nhân viên nhà xe **chỉ được phép** đổi trạng thái ghế sang `Available (0)` hoặc `Disabled (2)`. Nếu gửi `newStatus = 3` (`Holding`), Backend sẽ từ chối với lỗi `400 Bad Request` vì trạng thái giữ chỗ do Redis quản lý tự động.
  2. Nếu nhân viên nhà xe bấm khóa (`Disabled`) một ghế mà **đang có hành khách giữ chỗ tạm thời trên Redis**, Backend sẽ trả về lỗi `409 Conflict` (*"Một hoặc nhiều ghế đang được khách hàng giữ chỗ tạm thời"*) kèm danh sách ghế đang bận.

---

## 5. Hai Quy Tắc Đồng Bộ Bắt Buộc Ở Sơ Đồ Ghế Frontend

1. **Cập nhật trạng thái ghế cục bộ theo SignalR:**
   * Khi nhận event `"SeatStatusChanged"` từ `/hubs/seat`, kiểm tra `payload.showtimeId === currentShowtimeId` và cập nhật ngay `status` của các ghế trong `payload.seatNumbers` trên state màn hình (không cần gọi lại API GET).
   * Nếu một ghế mà người dùng hiện tại đang tick chọn trên giao diện (nhưng **chưa** bấm gửi `POST /bus-bookings`) bất ngờ nhận event chuyển sang `"Holding"`, `"Booked"` hoặc `"Disabled"`, tự động bỏ chọn ghế đó và thông báo cho người dùng biết ghế vừa có người chọn trước.
2. **Đồng bộ lại Snapshot khi rớt mạng kết nối lại (`onreconnected`):**
   * Trong callback `connection.onreconnected` của SignalR `/hubs/seat`:
     1. Gọi lại `JoinShowtime(showtimeId)`.
     2. Gọi ngay `GET /showtimes/{showtimeId}/seats` để lấy lại bản đồ trạng thái ghế mới nhất (đã gộp Redis + Database), bù đắp mọi sự kiện bị lỡ trong lúc thiết bị mất kết nối mạng.
