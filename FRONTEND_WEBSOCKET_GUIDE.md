# Hướng Dẫn Tích Hợp Luồng Đặt Ghế & API Cho Frontend

> **Lưu ý cập nhật kiến trúc mới nhất:**
> Hệ thống hiện đã nâng cấp lên **Giữ chỗ hoàn toàn trên Redis (Cấp độ 2)** kết hợp **Thanh toán Ví điện tử & VietQR (`/api/payments/orders`)**.
> * Xem tài liệu chi tiết đầy đủ cho Giữ chỗ Redis tại: `FRONTEND_REDIS_SEAT_HOLD_GUIDE.md`
> * Xem tài liệu chi tiết cho Ví điện tử & Thanh toán VietQR tại: `FRONTEND_WALLET_PAYMENT_GUIDE.md`

---

## 1. Thông Tin Kết Nối WebSocket (SignalR)

* **Hub Endpoint Sơ đồ ghế:** `/hubs/seat`
  * **Client $\rightarrow$ Server:** `JoinShowtime(showtimeId)`, `LeaveShowtime(showtimeId)`
  * **Server $\rightarrow$ Client:** Sự kiện `"SeatStatusChanged"`
    ```json
    {
      "showtimeId": "c3a9d9e6-xxxx-xxxx-xxxx-xxxxxxxxxxxx",
      "seatNumbers": ["A1", "A2"],
      "status": "Holding",
      "timestamp": "2026-11-30T04:30:00Z"
    }
    ```
* **Hub Endpoint Thanh toán VietQR:** `/hubs/payment`
  * **Client $\rightarrow$ Server:** `JoinPayment(code)`, `LeavePayment(code)`
  * **Server $\rightarrow$ Client:** Sự kiện `"PaymentCompleted"` và `"PaymentToppedUpOrderExpired"`

### Bảng Ý Nghĩa Trạng Thái Ghế
* **`Available`** (Mã `0`): Ghế trống $\rightarrow$ Cho phép người dùng chọn.
* **`Holding`** (Mã `3`): Ghế đang được giữ chỗ 15 phút trên **Redis** $\rightarrow$ Không cho người khác chọn.
* **`Booked`** (Mã `1`): Ghế đã bán (đã thanh toán Online hoặc xác nhận Tiền mặt) $\rightarrow$ Không cho chọn.
* **`Disabled`** (Mã `2`): Ghế nhà xe khóa $\rightarrow$ Không cho chọn.

---

## 2. Tóm Tắt Danh Sách Các REST API Cần Gọi

1. **Lấy cấu trúc sơ đồ và trạng thái ghế (đã gộp dữ liệu giữ chỗ trên Redis):**
   * `GET /showtimes/{showtimeId}/seat-map` *(hoặc `GET /showtimes/{showtimeId}/seats`)*
2. **Tạo phiên giữ chỗ 15 phút trên Redis (tối đa 6 ghế/lần; tự động nhả bộ ghế cũ nếu cùng User chọn lại trên cùng chuyến):**
   * `POST /bus-bookings` $\rightarrow$ trả về `bookingId` (`holdId` trên Redis) và `expireAt` (`+15 phút`).
3. **Thanh toán Online cho phiên đang giữ chỗ (Ví / VietQR / Ví + VietQR):**
   * `POST /api/payments/orders` với `{ "orderType": 1, "orderId": "<bookingId>", "paymentMethod": 1 | 2 | 3 }`
4. **Xác nhận thanh toán Tiền mặt khi lên xe (`Cash`):**
   * `POST /bus-bookings/{bookingId}/confirm-payment` với `{ "status": 1 }` *(Lưu ý: `status: 2` đã khóa tại endpoint này, bắt buộc thanh toán online qua `/api/payments/orders`).*
5. **Hủy giữ chỗ trên Redis (miễn phí) hoặc Hủy vé đã mua (hoàn tiền theo khung giờ `>=24h` / `4h-24h`):**
   * `POST /bus-bookings/{bookingId}/cancel`
6. **Danh sách vé của tôi (bao gồm cả các phiên đang `Holding` trên Redis ở đầu danh sách):**
   * `GET /bus-bookings/me`, `GET /bus-bookings/{bookingId}`, `GET /bus-bookings/{bookingId}/detail`

---

## 3. Hai Quy Tắc Đồng Bộ Bắt Buộc Phía Frontend

1. **Cập nhật trạng thái cục bộ theo Event `"SeatStatusChanged"`:** Cập nhật trực tiếp các ghế trong `seatNumbers` sang `status` mới mà không cần gọi lại API GET.
2. **Resync khi mất mạng kết nối lại (`onreconnected`):** Bắt buộc gọi lại `JoinShowtime(showtimeId)` và `GET /showtimes/{showtimeId}/seats` để đồng bộ lại snapshot mới nhất từ Redis + Database.
