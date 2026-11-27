# Hướng Dẫn Tích Hợp Luồng Ví Điện Tử, Thanh Toán VietQR & Giữ Tiền Trung Gian Cho Frontend

Tài liệu này quy định **danh sách màn hình**, **luồng xử lý nghiệp vụ**, **kết nối SignalR thời gian thực** và **chi tiết các REST API** cần gọi tại từng màn hình cho hệ thống Ví điện tử, Thanh toán VietQR (SePay) và Giữ tiền trung gian (Escrow).

---

## 1. Tổng Quan Danh Sách Màn Hình Theo Vai Trò

| STT | Tên màn hình / chức năng | Vai trò sử dụng | API chính sử dụng |
| :--- | :--- | :--- | :--- |
| **1** | **Ví cá nhân & Lịch sử giao dịch** | Khách hàng, Tài xế tự do | `GET /api/wallet/me`<br>`GET /api/wallet/me/transactions` |
| **2** | **Nạp tiền vào Ví (VietQR)** | Khách hàng, Tài xế tự do | `POST /api/wallet/deposits`<br>`GET /api/payments/{code}/status`<br>SignalR `/hubs/payment` |
| **3** | **Thanh toán Đơn hàng (Xe khách / Xe ghép / Xe tải)** | Khách hàng | `GET /api/wallet/me`<br>`POST /api/payments/orders`<br>`GET /api/payments/{code}/status`<br>`POST /bus-bookings/{id}/confirm-payment` *(chỉ dùng khi chọn tiền mặt xe khách)* |
| **4** | **Chi tiết Đơn hàng / Hủy đơn & Hoàn tiền** | Khách hàng, Tài xế, Nhà xe | `POST /bus-bookings/{id}/cancel`<br>`POST /Booking/{id}/cancel`<br>`POST /Shipment/{id}/cancel` |
| **5** | **Rút tiền Cá nhân / Tài xế** | Khách hàng, Tài xế tự do | `POST /api/wallet/withdrawals`<br>`GET /api/wallet/withdrawals/me` |
| **6** | **Ví Doanh thu & Rút tiền Nhà xe** | Quản trị nhà xe (`ADMIN_COMPANY`) | `GET /api/wallet/company`<br>`GET /api/wallet/company/transactions`<br>`POST /api/wallet/company/withdrawals`<br>`GET /api/wallet/company/withdrawals` |
| **7** | **Quản trị Doanh thu Sàn & Duyệt rút tiền** | Quản trị hệ thống (`Admin`) | `GET /api/admin/wallet/platform-summary`<br>`GET /api/admin/wallet/withdrawals`<br>`POST /api/admin/wallet/withdrawals/{id}/approve`<br>`POST /api/admin/wallet/withdrawals/{id}/reject` |

---

## 2. Kết Nối SignalR Nhận Kết Quả Chuyển Khoản VietQR (`/hubs/payment`)

Dùng chung cho **Màn hình 2 (Nạp tiền vào Ví)** và **Màn hình 3 (Thanh toán đơn hàng bằng VietQR / Ví + VietQR)**.

* **Hub Endpoint:** `/hubs/payment`
* **Method gọi từ Client lên Server:**
  * `JoinPayment(code)`: Đăng ký nhận thông báo theo mã giao dịch (`code` là `Deposit.Code` dạng `AGCNAP...` / `AGCPAY...` hoặc `Payment.PaymentCode`).
  * `LeavePayment(code)`: Hủy đăng ký khi đóng màn hình chờ chuyển khoản.
* **Sự kiện lắng nghe từ Server về Client:**
  1. **`"PaymentCompleted"`** — Tiền chuyển khoản đã vào hệ thống và nạp ví / chốt đơn thành công:
     ```json
     {
       "code": "PAY92837461",
       "depositCode": "AGCPAY83920145",
       "status": "Succeeded",
       "orderType": 1,
       "orderId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
       "amount": 400000
     }
     ```
     *(Nếu là nạp ví lẻ thì `orderType` và `orderId` có giá trị `null`).*
  2. **`"PaymentToppedUpOrderExpired"`** — Khách chuyển khoản quá muộn sau khi phiên giữ ghế 15 phút đã hết hạn (tiền đã được cộng an toàn 100% vào số dư Ví của khách):
     ```json
     {
       "code": "PAY92837461",
       "depositCode": "AGCPAY83920145",
       "status": "OrderExpiredToppedUpToWallet",
       "orderType": 1,
       "orderId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
       "amount": 250000,
       "walletBalance": 400000,
       "message": "Phiên giữ chỗ đã hết hạn. Tiền đã được nạp vào Ví của bạn để đặt ghế mới chỉ với 1 chạm!"
     }
     ```
* **Cơ chế dự phòng mất kết nối (Fallback Polling):**
  * Nếu kết nối mạng gián đoạn hoặc người dùng chuyển qua ứng dụng Ngân hàng trên điện thoại làm ứng dụng Web/App tạm ngưng nền, ngay khi người dùng quay lại màn hình (`visibilitychange` / `onreconnected`), gọi `GET /api/payments/{code}/status` để đồng bộ trạng thái cuối cùng.

---

## 3. Luồng Nghiệp Vụ & API Chi Tiết Theo Từng Màn Hình

### Màn Hình 1: Ví Cá Nhân & Lịch Sử Giao Dịch
*(Dùng cho cả Hành khách và Tài xế Xe ghép / Xe tải)*

#### Luồng gọi API khi mở màn hình:
1. Gọi song song 2 API:
   * `GET /api/wallet/me` để lấy thông tin tổng quan số dư.
   * `GET /api/wallet/me/transactions?pageNumber=1&pageSize=20` để lấy danh sách biến động số dư phân trang.
2. Khi người dùng chuyển trang lịch sử giao dịch: gọi lại `GET /api/wallet/me/transactions` với `pageNumber` tương ứng.

#### Đặc tả API:
* **Lấy thông tin ví cá nhân**
  * **Method & URL:** `GET /api/wallet/me`
  * **Headers:** `Authorization: Bearer <token>`
  * **Response `data`:**
    ```json
    {
      "walletId": "08dc1234-xxxx-xxxx-xxxx-xxxxxxxxxxxx",
      "ownerType": 1,
      "userId": "3fa85f64-xxxx-xxxx-xxxx-xxxxxxxxxxxx",
      "companyId": null,
      "balance": 500000,
      "frozenBalance": 100000,
      "pendingEscrowIncoming": 380000,
      "pendingEscrowOutgoing": 200000,
      "status": 1
    }
    ```
    * `balance`: Số dư khả dụng (có thể dùng thanh toán hoặc rút).
    * `frozenBalance`: Số dư đang khóa chờ Admin duyệt lệnh rút tiền.
    * `pendingEscrowIncoming`: Tiền từ các chuyến xe đang chạy chờ hoàn tất để giải ngân về ví này (dành cho Tài xế).
    * `pendingEscrowOutgoing`: Tiền của khách đang được hệ thống tạm giữ cho các chuyến chưa hoàn tất.
* **Lấy lịch sử giao dịch ví cá nhân**
  * **Method & URL:** `GET /api/wallet/me/transactions?pageNumber=1&pageSize=20`
  * **Headers:** `Authorization: Bearer <token>`
  * **Response `data`:** Trả về cấu trúc `PagedResult<WalletTransactionResponseDto>` (`items`, `totalCount`, `pageNumber`, `pageSize`, `totalPages`, `hasPreviousPage`, `hasNextPage`).

---

### Màn Hình 2: Nạp Tiền Vào Ví Qua VietQR

```mermaid
sequenceDiagram
    autonumber
    actor User as Người dùng
    participant FE as Frontend
    participant API as Backend API
    participant WS as SignalR (/hubs/payment)

    User->>FE: Nhập số tiền muốn nạp & xác nhận
    FE->>API: POST /api/wallet/deposits { "amount": 200000 }
    API-->>FE: Trả về code ("AGCNAP..."), qrImageUrl, expiredAt, thông tin STK
    FE->>WS: Kết nối /hubs/payment & gọi JoinPayment(code)
    FE->>User: Hiển thị qrImageUrl & thông tin chuyển khoản
    User->>User: Mở App Ngân hàng quét mã chuyển khoản
    WS--)FE: Nhận event "PaymentCompleted"
    FE->>WS: Gọi LeavePayment(code)
    FE->>API: Gọi lại GET /api/wallet/me để cập nhật số dư mới
```

#### Luồng gọi API:
1. Người dùng nhập số tiền cần nạp $\rightarrow$ gọi `POST /api/wallet/deposits`.
2. Nhận `data.code` và `data.qrImageUrl`:
   * Mở kết nối SignalR `/hubs/payment` và gọi `JoinPayment(data.code)`.
   * Sử dụng trực tiếp chuỗi `data.qrImageUrl` làm đường dẫn ảnh QR, kèm hiển thị `bankName`, `accountNumber`, `accountName`, `amount`, `code` (nội dung chuyển khoản) và thời hạn `expiredAt`.
3. Khi nhận sự kiện `"PaymentCompleted"` từ SignalR (hoặc kiểm tra qua `GET /api/payments/{code}/status` trả về `isCompleted = true`):
   * Gọi `LeavePayment(data.code)`.
   * Điều hướng về Màn hình Ví cá nhân và gọi lại `GET /api/wallet/me`.

#### Đặc tả API:
* **Tạo lệnh nạp tiền VietQR**
  * **Method & URL:** `POST /api/wallet/deposits`
  * **Headers:** `Authorization: Bearer <token>`
  * **Request Body:**
    ```json
    {
      "amount": 200000
    }
    ```
  * **Response `data`:**
    ```json
    {
      "depositId": "a1b2c3d4-xxxx-xxxx-xxxx-xxxxxxxxxxxx",
      "code": "AGCNAP2611278392",
      "amount": 200000,
      "bankCode": "MB",
      "bankName": "MBBank",
      "accountNumber": "0123456789",
      "accountName": "CONG TY APPGROUPCAR",
      "qrImageUrl": "https://img.vietqr.io/image/MB-0123456789-compact2.png?amount=200000&addInfo=AGCNAP2611278392&accountName=CONG%20TY%20APPGROUPCAR",
      "expiredAt": "2026-11-27T05:00:00Z",
      "status": 1
    }
    ```

---

### Màn Hình 3: Thanh Toán Đơn Hàng (Xe Khách / Xe Ghép / Xe Tải)

Màn hình này được mở sau khi người dùng đã tạo đơn thành công ở 1 trong 3 mảng:
* **Xe khách (`orderType = 1`):** Sau khi gọi `POST /bus-bookings` giữ ghế trên Redis và nhận được `bookingId` (chính là `holdId` có hạn 15 phút).
* **Xe ghép (`orderType = 2`):** Sau khi có `bookingId` của đơn đặt xe ghép (`Booking`).
* **Xe tải (`orderType = 3`):** Sau khi có `shipmentId` của đơn vận chuyển hàng (`Shipment`).

```mermaid
sequenceDiagram
    autonumber
    actor User as Khách hàng
    participant FE as Frontend
    participant API as Backend API
    participant WS as SignalR (/hubs/payment)

    FE->>API: GET /api/wallet/me (Lấy balance hiện tại của Ví)
    API-->>FE: balance
    User->>FE: Chọn phương thức thanh toán (1: Ví | 2: VietQR | 3: Ví + VietQR bù thiếu)
    FE->>API: POST /api/payments/orders { orderType, orderId, paymentMethod }
    alt Đủ tiền Ví (status = 2 - Succeeded ngay lập tức)
        API-->>FE: status = 2 (Succeeded), qrTransferInfo = null
        FE->>User: Chuyển thẳng sang màn hình Đặt đơn / Xuất vé thành công
    else Cần chuyển khoản thêm qua QR (status = 1 - Pending)
        API-->>FE: status = 1 (Pending), qrAmount, qrTransferInfo (code = "AGCPAY...", qrImageUrl)
        FE->>WS: JoinPayment(qrTransferInfo.code)
        FE->>User: Hiển thị QR với số tiền cần chuyển = qrAmount
        alt Chuyển khoản kịp thời hạn
            WS--)FE: Event "PaymentCompleted"
            FE->>User: Chuyển sang màn hình Đặt đơn / Xuất vé thành công
        else Chuyển khoản muộn sau khi hết 15 phút giữ ghế xe khách
            WS--)FE: Event "PaymentToppedUpOrderExpired"
            FE->>User: Thông báo tiền đã vào Ví, điều hướng về sơ đồ ghế để chọn ghế khác và thanh toán 1 chạm bằng Ví
        end
    end
```

#### Luồng gọi API chi tiết:
1. **Khi vừa vào màn hình thanh toán:**
   * Gọi `GET /api/wallet/me` để biết `balance` hiện tại của khách hàng:
     * Nếu `balance >= totalOrderPrice`: Cho phép chọn `paymentMethod = 1` (Trừ số dư Ví 1 chạm) hoặc `paymentMethod = 2` (Quét VietQR 100% giá trị đơn).
     * Nếu `0 < balance < totalOrderPrice`: Cho phép chọn `paymentMethod = 3` (Dùng toàn bộ số dư Ví hiện có và chỉ quét VietQR phần tiền còn thiếu = `totalOrderPrice - balance`) hoặc `paymentMethod = 2` (Quét VietQR 100%).
     * Nếu `balance == 0`: Chọn `paymentMethod = 2` (Quét VietQR).
   * *(Riêng Xe khách nếu khách chọn trả tiền mặt khi lên xe: giữ nguyên gọi API cũ `POST /bus-bookings/{bookingId}/confirm-payment` với `{ "status": 1 }`. Tuyệt đối không truyền `status: 2` vào API cũ vì Backend đã khóa chống gian lận, bắt buộc đi qua `/api/payments/orders`).*
2. **Khi khách bấm xác nhận thanh toán Online:**
   * Gọi `POST /api/payments/orders`.
   * Kiểm tra `data.status` trong kết quả trả về:
     * **`data.status == 2` (`Succeeded`):** Đơn hàng đã được trừ Ví, khóa vào Escrow và xuất vé xong $\rightarrow$ Chuyển thẳng tới màn hình Thành công / Chi tiết vé.
     * **`data.status == 1` (`Pending`):** Lấy `data.qrTransferInfo` $\rightarrow$ Gọi `JoinPayment(data.qrTransferInfo.code)` trên `/hubs/payment`, hiển thị `data.qrTransferInfo.qrImageUrl` và chờ sự kiện `"PaymentCompleted"` hoặc `"PaymentToppedUpOrderExpired"`.
3. **Tra cứu trạng thái dự phòng (Polling khi quay lại từ App Ngân hàng):**
   * Gọi `GET /api/payments/{code}/status` (truyền `qrTransferInfo.code` hoặc `paymentCode`).

#### Đặc tả API:
* **Thanh toán đơn hàng**
  * **Method & URL:** `POST /api/payments/orders`
  * **Headers:** `Authorization: Bearer <token>`
  * **Request Body:**
    ```json
    {
      "orderType": 1,
      "orderId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
      "paymentMethod": 3
    }
    ```
    * `orderType`: `1` = `BusBooking` (Xe khách - truyền `bookingId`/`holdId`), `2` = `SharedRideBooking` (Xe ghép - truyền `bookingId`), `3` = `TruckShipment` (Xe tải - truyền `shipmentId`).
    * `paymentMethod`: `1` = `Wallet` (Ví), `2` = `VietQr` (Quét QR toàn bộ), `3` = `WalletAndVietQr` (Trừ hết Ví + Quét QR phần thiếu).
  * **Response `data` (khi cần quét QR phần thiếu):**
    ```json
    {
      "paymentId": "c9f11234-xxxx-xxxx-xxxx-xxxxxxxxxxxx",
      "paymentCode": "PAY2611279912",
      "orderType": 1,
      "orderId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
      "paymentMethod": 3,
      "status": 1,
      "totalAmount": 400000,
      "walletPaidAmount": 150000,
      "qrAmount": 250000,
      "qrTransferInfo": {
        "depositId": "d8e21234-xxxx-xxxx-xxxx-xxxxxxxxxxxx",
        "code": "AGCPAY2611275518",
        "amount": 250000,
        "bankCode": "MB",
        "bankName": "MBBank",
        "accountNumber": "0123456789",
        "accountName": "CONG TY APPGROUPCAR",
        "qrImageUrl": "https://img.vietqr.io/image/MB-0123456789-compact2.png?amount=250000&addInfo=AGCPAY2611275518&accountName=CONG%20TY%20APPGROUPCAR",
        "expiredAt": "2026-11-27T04:30:00Z",
        "status": 1
      },
      "message": "Vui lòng quét mã VietQR để thanh toán số tiền còn lại"
    }
    ```
* **Kiểm tra trạng thái mã thanh toán / nạp tiền**
  * **Method & URL:** `GET /api/payments/{code}/status`
  * **Headers:** `Authorization: Bearer <token>`
  * **Response `data`:**
    ```json
    {
      "code": "AGCPAY2611275518",
      "kind": "Deposit",
      "status": "Paid",
      "isCompleted": true,
      "orderType": 1,
      "orderId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
      "amount": 250000,
      "paidAt": "2026-11-27T04:18:22Z"
    }
    ```

---

### Màn Hình 4: Hủy Đơn Hàng, Hoàn Tiền Tự Động & Giải Ngân Trung Gian (Escrow)

Frontend **không cần gọi thêm API hoàn tiền hay giải ngân riêng**. Toàn bộ dòng tiền trung gian được Backend xử lý tự động bên trong các API thay đổi trạng thái chuyến/đơn hiện có:

1. **Khi Khách hàng bấm Hủy đơn đã thanh toán:**
   * **Xe khách:** `POST /bus-bookings/{id}/cancel`
   * **Xe ghép:** `POST /Booking/{id}/cancel`
   * **Xe tải:** `POST /Shipment/{id}/cancel`
   * **Quy tắc Backend tự động áp dụng:**
     * Nếu đơn Xe khách đang ở trạng thái `Holding` (chưa thanh toán): Hủy miễn phí, nhả ghế trên Redis ngay lập tức.
     * Nếu đơn đã thanh toán (`Paid`):
       * Trước giờ khởi hành **`>= 24 giờ`**: Hoàn **100%** tiền về Ví Khách hàng.
       * Trước giờ khởi hành từ **`4 giờ` đến `< 24 giờ`**: Hoàn **80%** về Ví Khách hàng, chuyển **20%** đền bù vào Ví Nhà xe / Tài xế.
       * Dưới **`< 4 giờ`** trước giờ khởi hành (hoặc chuyến đã chạy): Trả về lỗi `400 Bad Request` (không cho phép hủy).
   * **Việc Frontend cần làm sau khi hủy thành công:** Gọi lại `GET /api/wallet/me` nếu đang hiển thị số dư Ví trên thanh điều hướng để cập nhật số tiền vừa được hoàn.

2. **Khi Nhà xe / Tài xế Hủy chuyến:**
   * Các API hủy chuyến của Nhà xe (`PATCH /bus-showtimes/{id}/status` sang `Cancelled`) hoặc Tài xế (`Offer` / `Booking` / `Shipment`) sẽ tự động hoàn **100%** tiền trong Escrow về Ví của tất cả hành khách bất kể thời gian.

3. **Khi Chuyến đi Hoàn tất (Giải ngân tự động):**
   * Khi Nhà xe chuyển trạng thái chuyến sang `complete`, hoặc Tài xế hoàn thành chuyến Xe ghép / giao hàng Xe tải (`Delivered`), Backend tự động giải ngân **95%** tiền từ Escrow vào Ví Nhà xe / Ví Tài xế (trừ **5%** phí hoa hồng sàn).

---

### Màn Hình 5: Rút Tiền Cá Nhân / Tài Xế

#### Luồng gọi API:
1. Mở màn hình rút tiền:
   * Gọi `GET /api/wallet/me` để lấy `balance` khả dụng tối đa được phép rút và `frozenBalance` đang chờ duyệt.
   * Gọi `GET /api/wallet/withdrawals/me` để hiển thị danh sách các lệnh rút đã tạo và trạng thái (`Pending`, `Paid`, `Rejected`).
2. Người dùng nhập số tiền muốn rút, mã ngân hàng (`bankCode` chuẩn VietQR như `MB`, `VCB`, `BIDV`, `ACB`, `TCB`, `CTG`, `VPB`, `TPB`...), tên ngân hàng, số tài khoản, tên chủ tài khoản $\rightarrow$ gọi `POST /api/wallet/withdrawals`.
3. Ngay sau khi tạo lệnh thành công, số tiền rút sẽ chuyển từ `balance` sang `frozenBalance` (chống tạo lệnh rút trùng vượt số dư). Gọi lại `GET /api/wallet/me` và `GET /api/wallet/withdrawals/me` để làm mới dữ liệu.

#### Đặc tả API:
* **Tạo yêu cầu rút tiền cá nhân**
  * **Method & URL:** `POST /api/wallet/withdrawals`
  * **Headers:** `Authorization: Bearer <token>`
  * **Request Body:**
    ```json
    {
      "amount": 300000,
      "bankCode": "VCB",
      "bankName": "Vietcombank",
      "bankAcc": "0011001234567",
      "accName": "NGUYEN VAN A",
      "note": "Rút doanh thu chạy xe tuần 4"
    }
    ```
* **Lấy danh sách yêu cầu rút tiền của tôi**
  * **Method & URL:** `GET /api/wallet/withdrawals/me`
  * **Headers:** `Authorization: Bearer <token>`

---

### Màn Hình 6: Ví Doanh Thu & Rút Tiền Nhà Xe (`Role: ADMIN_COMPANY`)

Dành riêng cho tài khoản Quản trị Nhà xe (`ADMIN_COMPANY`) để theo dõi doanh thu bán vé xe khách, tiền vé đang chờ chuyến hoàn tất (`pendingEscrowIncoming`) và rút doanh thu về tài khoản ngân hàng của nhà xe.

*(Tham số query `companyId` là tùy chọn; nếu không truyền, Backend tự động lấy `companyId` từ JWT Token / công ty đang hoạt động của tài khoản).*

#### Danh sách API gọi tại màn hình này:
1. **Xem số dư & tiền chờ giải ngân của Nhà xe:**
   * `GET /api/wallet/company` *(hoặc `?companyId={guid}`)*
   * Response giống cấu trúc `WalletSummaryResponseDto` (`ownerType = 2`).
2. **Xem lịch sử biến động doanh thu Nhà xe (tiền vé giải ngân, tiền đền bù hủy vé, rút tiền):**
   * `GET /api/wallet/company/transactions?pageNumber=1&pageSize=20`
3. **Tạo yêu cầu rút doanh thu Nhà xe:**
   * `POST /api/wallet/company/withdrawals`
   * Request Body giống `CreateWithdrawRequestDto` ở Màn hình 5.
4. **Xem danh sách lịch sử lệnh rút tiền của Nhà xe:**
   * `GET /api/wallet/company/withdrawals`

---

### Màn Hình 7: Quản Trị Doanh Thu Sàn & Duyệt Lệnh Rút Tiền (`Role: Admin`)

Dành cho Quản trị viên hệ thống (`Admin`).

#### Luồng gọi API:
1. **Khi mở màn hình quản trị ví:**
   * Gọi `GET /api/admin/wallet/platform-summary` để lấy tổng doanh thu hoa hồng sàn (`balance` của Ví Sàn `ownerType = 3`).
   * Gọi `GET /api/admin/wallet/withdrawals?status=1&pageNumber=1&pageSize=20` để lấy danh sách các lệnh rút tiền đang chờ duyệt (`status = 1` là `Pending`; bỏ trống `status` nếu muốn xem tất cả).
2. **Khi Admin xử lý 1 lệnh rút tiền:**
   * Mỗi phần tử trong danh sách trả về đã có sẵn trường **`adminVietQrUrl`**. Frontend hiển thị ảnh QR từ URL này để Admin dùng điện thoại quét chuyển khoản đúng số tiền đến đúng STK người rút.
   * **Trường hợp đã chuyển khoản xong:** Gọi `POST /api/admin/wallet/withdrawals/{id}/approve` $\rightarrow$ Backend trừ hẳn `frozenBalance` của người rút và chuyển lệnh sang `Paid (4)`.
   * **Trường hợp thông tin STK sai / từ chối rút:** Gọi `POST /api/admin/wallet/withdrawals/{id}/reject` kèm lý do `reason` $\rightarrow$ Backend tự động hoàn trả số tiền từ `frozenBalance` về lại `balance` khả dụng cho người dùng/nhà xe và chuyển lệnh sang `Rejected (5)`.

#### Đặc tả API Admin:
* **Tổng quan Ví Doanh thu Sàn:** `GET /api/admin/wallet/platform-summary`
* **Danh sách lệnh rút toàn hệ thống:** `GET /api/admin/wallet/withdrawals?status=1&pageNumber=1&pageSize=20`
  * Mỗi phần tử trả về có thêm: `ownerType`, `ownerId`, `ownerName`, `adminVietQrUrl`.
* **Duyệt & Xác nhận đã chuyển khoản:**
  * **Method & URL:** `POST /api/admin/wallet/withdrawals/{id}/approve`
  * **Request Body:**
    ```json
    {
      "transferReference": "FT26331982731",
      "note": "Đã chuyển khoản qua MBBank"
    }
    ```
* **Từ chối lệnh rút (Hoàn lại số dư khả dụng):**
  * **Method & URL:** `POST /api/admin/wallet/withdrawals/{id}/reject`
  * **Request Body:**
    ```json
    {
      "reason": "Sai tên chủ tài khoản ngân hàng thụ hưởng"
    }
    ```

---

## 4. Bảng Tra Cứu Mã Enum Chuẩn

* **`WalletOwnerType`:** `1` = `User`, `2` = `Company`, `3` = `Platform`
* **`PaymentOrderType`:** `1` = `BusBooking` (Xe khách), `2` = `SharedRideBooking` (Xe ghép), `3` = `TruckShipment` (Xe tải)
* **`PaymentMethod`:** `1` = `Wallet` (Số dư Ví), `2` = `VietQr` (Quét QR 100%), `3` = `WalletAndVietQr` (Trừ Ví + Quét QR phần thiếu)
* **`PaymentRecordStatus`:** `1` = `Pending`, `2` = `Succeeded`, `3` = `Failed`, `4` = `Cancelled`, `5` = `Refunded`
* **`DepositStatus`:** `1` = `Pending`, `2` = `Paid`, `3` = `Expired`, `4` = `Failed`, `5` = `Cancelled`
* **`WithdrawStatus`:** `1` = `Pending`, `2` = `Approved`, `3` = `Processing`, `4` = `Paid`, `5` = `Rejected`, `6` = `Cancelled`
* **`WalletTransactionType`:**
  * `1` = `Deposit` (Nạp tiền vào ví)
  * `2` = `Payment` (Thanh toán đơn hàng / Khóa vào tạm giữ)
  * `3` = `Receive` (Nhận tiền giải ngân hoàn thành chuyến)
  * `4` = `Refund` (Nhận tiền hoàn trả khi hủy đơn/chuyến)
  * `5` = `Withdraw` (Chốt rút tiền về ngân hàng)
  * `6` = `PlatformCommission` (Doanh thu hoa hồng sàn)
  * `7` = `CancellationCompensation` (Nhận 20% đền bù khi khách hủy muộn 4h–24h)
  * `8` = `WithdrawFreeze` (Đóng băng số dư khi tạo lệnh rút)
  * `9` = `WithdrawUnfreeze` (Mở đóng băng hoàn lại số dư khi lệnh rút bị từ chối)

---

## 5. Phụ Lục Dành Cho Frontend Khi Test Môi Trường Dev / Localhost

Khi lập trình viên Frontend đang phát triển trên môi trường Dev mà không muốn chuyển tiền ngân hàng thật để kích hoạt sự kiện QR thành công:

1. Thực hiện thao tác Nạp ví (Màn hình 2) hoặc Thanh toán QR đơn hàng (Màn hình 3) như bình thường để lấy mã `code` (ví dụ `AGCNAP2611278392` hoặc `AGCPAY2611275518`).
2. Mở một tab Swagger / Postman gọi API giả lập sau:
   * **Method & URL:** `POST /api/webhooks/sepay/simulate-dev`
   * **Request Body:**
     ```json
     {
       "transferCode": "AGCPAY2611275518"
     }
     ```
     *(Không cần truyền `amount`, Backend sẽ tự lấy đúng số tiền của lệnh đó để giả lập biến động số dư).*
3. Ngay lập tức Backend sẽ xử lý giao dịch thật 100% trong Database và bắn sự kiện `"PaymentCompleted"` qua SignalR `/hubs/payment` về màn hình Frontend đang mở.
