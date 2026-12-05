# Hướng Dẫn Tích Hợp Chức Năng Lịch Chạy Định Kỳ Nhà Xe (`BusScheduleTemplate`) Cho Frontend

Tài liệu này quy định **nguyên tắc nghiệp vụ**, **trình tự gọi API theo từng luồng chức năng**, **đặc tả dữ liệu Request/Response** và **cách xử lý kết quả trả về** để Frontend xây dựng mới hoàn toàn phân hệ Quản lý Lịch chạy định kỳ của Nhà xe khách.

---

## 1. Điều Kiện Xác Thực & Nguyên Tắc Nghiệp Vụ Cốt Lõi

### 1.1. Phân quyền & Header bắt buộc
* Toàn bộ API của phân hệ này chỉ dành cho vai trò **`ADMIN_COMPANY`** (Quản trị viên nhà xe).
* Mọi request bắt buộc đính kèm Header:
  ```http
  Authorization: Bearer <access_token>
  Content-Type: application/json
  ```
* `companyId` và `userId` được Backend tự động trích xuất từ JWT Token (Frontend **không** truyền `companyId` vào body hay query).

### 1.2. Cơ chế vận hành của Backend mà Frontend cần nắm
1. **Sinh chuyến cuốn chiếu tự động:**
   * Mỗi lịch mẫu có cấu hình mở bán trước `advanceBookingDays` ngày (từ `1` đến `60` ngày, mặc định `14`).
   * Ngay khi tạo mới lịch mẫu ở trạng thái `isActive = true` (hoặc khi bật lại lịch mẫu từ trạng thái tạm dừng), Backend **sinh ngay lập tức** các chuyến xe (`BusShowtime`) kèm toàn bộ ghế (`Seats`) từ ngày hiện tại (hoặc `effectiveFrom`) đến hết `Hôm nay + advanceBookingDays` (cắt tại `effectiveTo` nếu có).
   * Vào **`00:05` mỗi đêm (giờ Việt Nam `UTC+7`)**, Hangfire Job trên Backend tự động chạy ngầm để sinh nối tiếp ngày mới cuốn chiếu cho tất cả lịch mẫu đang `isActive = true`.
2. **Không ghi đè chuyến đã tồn tại:**
   * Nếu vào một ngày cụ thể, chiếc xe đó (`companyVehicleId`) đã có chuyến vào đúng `departureTime` (dù là chuyến tạo tay trước đó, chuyến đã sinh trước đó, hay chuyến nhà xe đã chủ động hủy `Cancelled`), Backend sẽ **bỏ qua ngày đó** và cộng vào chỉ số `skippedExistingOrConflictCount`.
3. **Cơ chế bảo vệ tuyệt đối chuyến đã có khách:**
   * Khi Nhà xe **Sửa**, **Tạm dừng** hoặc **Xóa** lịch mẫu, Backend kiểm tra từng chuyến tương lai sinh ra từ lịch mẫu đó:
     * **Chuyến an toàn để cập nhật/thu hồi:** Chuyến đang ở trạng thái `Scheduled`, chưa qua giờ xuất bến, chưa có đơn đặt vé (`Paid` / `Cash` / `Holding`) trong DB, chưa có ghế `Booked` trong DB và **không có khách nào đang giữ chỗ (`Holding`) trên Redis**.
     * **Chuyến được bảo vệ:** Nếu vi phạm bất kỳ điều kiện nào ở trên (đã có khách mua hoặc đang giữ ghế), Backend **giữ nguyên 100% dữ liệu chuyến đó** (không đổi giá/giờ/xe, không thu hồi) và trả số lượng chuyến được bảo vệ về trường `protectedBookedShowtimesCount`.

---

## 2. Tổng Quan Các Luồng Chức Năng & Ánh Xạ API

| STT | Luồng chức năng | API sử dụng |
| :--- | :--- | :--- |
| **1** | **Lấy danh sách lịch chạy định kỳ của nhà xe** | `GET /bus-schedule-templates` |
| **2** | **Xem chi tiết 1 lịch chạy định kỳ** | `GET /bus-schedule-templates/{id}` |
| **3** | **Tạo mới lịch chạy định kỳ** | 1. Tải dữ liệu nguồn:<br>• `GET /bus-routes`<br>• `GET /company-vehicles`<br>• `GET /company-drivers`<br>2. Tạo lịch mẫu:<br>• `POST /bus-schedule-templates` |
| **4** | **Cập nhật lịch chạy định kỳ & đồng bộ chuyến tương lai** | 1. Lấy dữ liệu hiện tại: `GET /bus-schedule-templates/{id}`<br>2. Lưu cập nhật: `PUT /bus-schedule-templates/{id}` |
| **5** | **Tạm dừng hoặc Kích hoạt lại lịch chạy định kỳ** | `PATCH /bus-schedule-templates/{id}/status` |
| **6** | **Chủ động yêu cầu sinh bù chuyến ngay lập tức** | `POST /bus-schedule-templates/{id}/generate-now` |
| **7** | **Xóa lịch chạy định kỳ** | `DELETE /bus-schedule-templates/{id}?revokeUnbookedFutureShowtimes=true` |
| **8** | **Phân biệt chuyến tạo tay và chuyến từ lịch mẫu ở danh sách chuyến xe** | `GET /bus-showtimes` *(kiểm tra trường `scheduleTemplateId`)* |

---

## 3. Chi Tiết Trình Tự Luồng Gọi API

### Luồng 1: Lấy Danh Sách & Chi Tiết Lịch Chạy Định Kỳ

#### Trình tự thực hiện:
1. Khi truy cập chức năng quản lý lịch chạy định kỳ, gọi `GET /bus-schedule-templates`.
2. Backend trả về mảng các lịch mẫu của nhà xe (đã sắp xếp sẵn: lịch đang hoạt động `isActive = true` lên trước, sau đó theo `departureTime` tăng dần và `name`).
3. Mỗi phần tử đã bao gồm đầy đủ tên tuyến (`routeName`), biển số xe (`plateNumber`), số ghế (`seatCapacity`), tên tài xế (`driverName`) và tổng số chuyến tương lai đang mở bán của lịch đó (`upcomingGeneratedShowtimeCount`), nên Frontend **không cần** gọi thêm API phụ để ghép tên.
4. Khi cần lấy dữ liệu mới nhất của riêng 1 lịch mẫu (ví dụ trước khi chỉnh sửa), gọi `GET /bus-schedule-templates/{id}`.

---

### Luồng 2: Khởi Tạo Dữ Liệu Nguồn & Tạo Mới Lịch Chạy Định Kỳ

```mermaid
sequenceDiagram
    autonumber
    participant FE as Frontend
    participant API as Backend API

    par Tải dữ liệu danh mục của Nhà xe
        FE->>API: GET /bus-routes?pageNumber=1&pageSize=100
        FE->>API: GET /company-vehicles?pageNumber=1&pageSize=100
        FE->>API: GET /company-drivers?pageNumber=1&pageSize=100
    end
    API-->>FE: Trả về danh sách Tuyến, Xe, Tài xế

    FE->>API: POST /bus-schedule-templates (payload cấu hình lịch mẫu)
    API-->>FE: Trả về thông tin Lịch mẫu + generationSummary
    FE->>FE: Kiểm tra generationSummary (generatedCount, skippedExistingOrConflictCount...)
```

#### Trình tự thực hiện:
1. **Bước 1 — Gọi song song (`Promise.all`) 3 API lấy danh mục của nhà xe:**
   * **Danh sách Tuyến đường:** `GET /bus-routes?pageNumber=1&pageSize=100`
     * Lấy `data.items[].id` gán vào trường **`routeId`**.
   * **Danh sách Xe của nhà xe:** `GET /company-vehicles?pageNumber=1&pageSize=100`
     * **Lưu ý quan trọng:** Khóa chính của xe nằm ở trường `data.items[].companyVehicleId` (không phải `id`) $\rightarrow$ lấy giá trị này gán vào **`companyVehicleId`**.
     * Chỉ nên sử dụng xe đã gắn sơ đồ ghế hợp lệ (`seatLayoutId != null`).
   * **Danh sách Tài xế của nhà xe:** `GET /company-drivers?pageNumber=1&pageSize=100`
     * **Lưu ý quan trọng:** Lấy `data.items[].id` gán vào **`companyDriverId`** (không lấy `userId`).
2. **Bước 2 — Gửi request tạo lịch mẫu:**
   * Gọi `POST /bus-schedule-templates`.
3. **Bước 3 — Xử lý dữ liệu phản hồi:**
   * Nếu tạo với `isActive: true`, đọc `data.generationSummary`:
     * `generatedCount`: Số chuyến xe thực tế vừa được tạo ra ngay lập tức.
     * `skippedExistingOrConflictCount`: Số ngày bị bỏ qua do xe đã có chuyến trùng giờ xuất bến từ trước.
     * `skippedExcludedOrInactiveDayCount`: Số ngày nằm trong cửa sổ quét nhưng không trùng thứ chạy (`daysOfWeek`), rơi vào `excludedDates`, hoặc ngày hôm nay đã qua giờ `departureTime`.
   * Cập nhật lại danh sách lịch mẫu (hoặc thêm `data` vừa trả về vào state danh sách).

---

### Luồng 3: Cập Nhật Lịch Chạy Định Kỳ & Đồng Bộ Chuyến Tương Lai

```mermaid
sequenceDiagram
    autonumber
    participant FE as Frontend
    participant API as Backend API

    FE->>API: GET /bus-schedule-templates/{id}
    API-->>FE: Trả về cấu hình hiện tại của lịch mẫu
    FE->>API: PUT /bus-schedule-templates/{id} (kèm applyToUnbookedFutureShowtimes)
    API-->>FE: Trả về lịch mẫu sau cập nhật + generationSummary
    FE->>FE: Đọc updatedFutureShowtimesCount, revokedFutureShowtimesCount, protectedBookedShowtimesCount
```

#### Trình tự thực hiện:
1. Gọi `GET /bus-schedule-templates/{id}` (cùng 3 API danh mục ở Luồng 2 nếu chưa cache) để lấy dữ liệu gốc.
2. Khi lưu thay đổi, gọi `PUT /bus-schedule-templates/{id}`. API hỗ trợ truyền toàn bộ các trường hoặc chỉ truyền các trường thay đổi (partial update), nhưng cần lưu ý 3 quy tắc dữ liệu sau:
   * **`applyToUnbookedFutureShowtimes`** (`boolean`, mặc định `true`):
     * Nếu `true`: Backend tự động áp dụng thay đổi (giá mới, giờ mới, tuyến mới, tài xế mới, xe mới, thứ chạy mới, ngày nghỉ mới) sang toàn bộ các chuyến tương lai **chưa có khách đặt/giữ ghế**, đồng thời sinh thêm chuyến nếu mở rộng `advanceBookingDays` hoặc thêm thứ trong tuần.
     * Nếu `false`: Chỉ lưu cấu hình mới cho các lần sinh chuyến tiếp theo, giữ nguyên tất cả các chuyến đã sinh trước đó.
   * **`effectiveTo` và `clearEffectiveTo`**:
     * Nếu muốn đặt hoặc đổi ngày kết thúc hiệu lực: truyền `"effectiveTo": "2026-12-31"` và `"clearEffectiveTo": false`.
     * Nếu lịch mẫu đang có `effectiveTo` và người dùng muốn **gỡ bỏ ngày kết thúc** (chuyển về chạy vô thời hạn `effectiveTo = null`): bắt buộc truyền `"clearEffectiveTo": true`.
   * **`excludedDates`**:
     * Không truyền (`null` / omit): Giữ nguyên danh sách ngày nghỉ lễ/bảo dưỡng cũ.
     * Truyền mảng rỗng `[]`: Xóa sạch toàn bộ ngày nghỉ ngoại lệ.
     * Truyền mảng ngày `["2026-12-24", "2026-12-25"]`: Ghi đè danh sách ngày nghỉ mới (nếu có chuyến tương lai chưa có khách rơi vào ngày nghỉ mới, Backend tự động thu hồi chuyến đó).
3. Đọc `data.generationSummary` từ response để nắm kết quả đồng bộ:
   * `updatedFutureShowtimesCount`: Số chuyến tương lai trống khách đã được cập nhật thông tin trực tiếp.
   * `revokedFutureShowtimesCount`: Số chuyến tương lai trống khách đã bị thu hồi (do đổi sang xe khác để sinh lại theo sơ đồ ghế mới, hoặc ngày đó không còn thuộc lịch mới).
   * `generatedCount`: Số chuyến mới được sinh bù thêm (ví dụ sau khi đổi xe hoặc mở rộng ngày chạy).
   * `protectedBookedShowtimesCount`: Số chuyến tương lai **đã có khách mua vé hoặc đang giữ ghế** nên được hệ thống giữ nguyên cấu hình cũ để bảo vệ quyền lợi hành khách.

---

### Luồng 4: Tạm Dừng Hoặc Kích Hoạt Lại Lịch Chạy Định Kỳ

#### Trường hợp A — Tạm dừng lịch mẫu (`isActive: false`):
1. Gọi `PATCH /bus-schedule-templates/{id}/status` với body:
   ```json
   {
     "isActive": false,
     "revokeUnbookedFutureShowtimes": true
   }
   ```
   * Nếu `revokeUnbookedFutureShowtimes = true`: Backend tạm dừng lịch mẫu **và** thu hồi (xóa mềm) toàn bộ các chuyến tương lai chưa có khách đặt/giữ ghế. Các chuyến đã có khách vẫn hoạt động bình thường (`protectedBookedShowtimesCount`).
   * Nếu `revokeUnbookedFutureShowtimes = false`: Backend chỉ dừng việc sinh thêm chuyến mới vào mỗi đêm, nhưng vẫn giữ nguyên các chuyến tương lai đã sinh trước đó để tiếp tục bán vé.
2. Đọc `data.upcomingGeneratedShowtimeCount` và `data.generationSummary` (`revokedFutureShowtimesCount`, `protectedBookedShowtimesCount`) để cập nhật state.

#### Trường hợp B — Kích hoạt lại lịch mẫu (`isActive: true`):
1. Gọi `PATCH /bus-schedule-templates/{id}/status` với body:
   ```json
   {
     "isActive": true
   }
   ```
2. Ngay trong request này, Backend tự động quét lại cửa sổ `advanceBookingDays` và sinh lấp đầy lại các chuyến còn thiếu (kể cả những ngày trước đó từng bị thu hồi khi tạm dừng).
3. Đọc `data.generationSummary.generatedCount` và `data.upcomingGeneratedShowtimeCount` để cập nhật state.

---

### Luồng 5: Chủ Động Sinh Bù Chuyến Ngay Lập Tức (`Generate Now`)

Dùng trong trường hợp lịch mẫu đang hoạt động (`isActive = true`) và quản trị viên nhà xe muốn hệ thống quét & lấp đầy ngay lập tức cửa sổ `advanceBookingDays` mà không cần đợi tới `00:05` đêm (ví dụ vừa xóa/hủy tay một chuyến nhầm hoặc muốn kiểm tra đồng bộ ngay).

1. Chỉ cho phép gọi luồng này khi lịch mẫu đang có `isActive === true` (nếu gọi khi `isActive === false`, Backend sẽ trả mã lỗi `400`).
2. Gọi `POST /bus-schedule-templates/{id}/generate-now` (không cần request body).
3. Nhận lại `BusScheduleTemplateResponseDto` kèm `data.generationSummary` (`generatedCount`, `skippedExistingOrConflictCount`, `skippedExcludedOrInactiveDayCount`).

---

### Luồng 6: Xóa Lịch Chạy Định Kỳ

1. Gọi `DELETE /bus-schedule-templates/{id}?revokeUnbookedFutureShowtimes=true`
   * Tham số query `revokeUnbookedFutureShowtimes` mặc định là `true` (thu hồi toàn bộ các chuyến tương lai chưa có khách đặt/giữ ghế trước khi xóa mềm lịch mẫu). Nếu truyền `false`, các chuyến đã sinh vẫn được giữ lại.
2. Backend trả về `data` là đối tượng `ScheduleGenerationResultDto`:
   * `revokedFutureShowtimesCount`: Số chuyến trống đã thu hồi theo lịch mẫu.
   * `protectedBookedShowtimesCount`: Số chuyến đã có khách đặt nên vẫn được giữ lại hoạt động độc lập.
3. Loại bỏ lịch mẫu vừa xóa khỏi state danh sách ở Frontend.

---

### Luồng 7: Tương Tác Với Chức Năng Danh Sách Chuyến Xe (`BusShowtime`)

Các API quản lý chuyến xe hiện có của nhà xe đã được bổ sung thêm trường **`scheduleTemplateId`** (`Guid | null`):
* `GET /bus-showtimes` (phân trang lọc chuyến xe của nhà xe)
* `GET /bus-showtimes/{id}` (chi tiết chuyến xe của nhà xe)

**Cách Frontend kiểm tra nguồn gốc chuyến xe:**
* `scheduleTemplateId === null`: Chuyến xe được nhà xe tạo thủ công đơn lẻ (`POST /bus-showtimes`).
* `scheduleTemplateId !== null`: Chuyến xe được sinh tự động từ lịch chạy định kỳ có `id` tương ứng (có thể dùng ID này để truy xuất sang `GET /bus-schedule-templates/{scheduleTemplateId}` khi cần).
* Nhà xe vẫn có thể thao tác cập nhật riêng lẻ (`PUT /bus-showtimes/{id}`), đổi trạng thái (`PATCH /bus-showtimes/{id}/status`) hoặc xóa riêng lẻ (`DELETE /bus-showtimes/{id}`) đối với từng chuyến xe cụ thể như bình thường. Lưu ý: nếu nhà xe chuyển trạng thái 1 chuyến sang `Cancelled`, job đêm sẽ tôn trọng quyết định này và không tự động sinh đè lại chuyến vào ngày giờ đó.

---

## 4. Đặc Tả Chi Tiết Các Endpoint & Định Dạng Dữ Liệu

### 4.1. Quy ước định dạng trường dữ liệu chuẩn

| Trường | Kiểu JSON | Định dạng chuẩn | Ví dụ hợp lệ | Ghi chú |
| :--- | :--- | :--- | :--- | :--- |
| `departureTime` | `string` | `"HH:mm:ss"` | `"22:30:00"` hoặc `"07:15:00"` | Giờ xuất bến theo múi giờ Việt Nam (`UTC+7`). |
| `effectiveFrom` | `string` | `"yyyy-MM-dd"` | `"2026-11-28"` | Bắt buộc. Ngày bắt đầu áp dụng lịch mẫu. |
| `effectiveTo` | `string \| null` | `"yyyy-MM-dd"` | `"2027-03-31"` hoặc `null` | `null` nghĩa là chạy liên tục không giới hạn ngày kết thúc. |
| `excludedDates` | `string[]` | `["yyyy-MM-dd"]` | `["2027-01-28", "2027-01-29"]` | Danh sách ngày nghỉ ngoại lệ (bảo dưỡng xe, nghỉ Tết...). |
| `daysOfWeek` | `number[]` | Số nguyên `0..6` | `[1, 2, 3, 4, 5, 6, 0]` | Quy ước chuẩn `.NET DayOfWeek` / JS `Date.getDay()`:<br>`0` = Chủ nhật<br>`1` = Thứ hai<br>`2` = Thứ ba<br>`3` = Thứ tư<br>`4` = Thứ năm<br>`5` = Thứ sáu<br>`6` = Thứ bảy |
| `advanceBookingDays` | `number` | Số nguyên `1..60` | `14` | Số ngày mở bán vé trước tính từ ngày hiện tại. |
| `price` | `number` | Số dương `> 0` | `250000` | Giá vé mặc định cho mỗi chuyến sinh ra (VNĐ). |

---

### 4.2. Đặc tả từng API

#### 1) Tạo lịch chạy định kỳ
* **Endpoint:** `POST /bus-schedule-templates`
* **Request Body:**
  ```json
  {
    "name": "Mỹ Đình - Vinh | Giường nằm 22:30",
    "routeId": "8f14e45f-ceea-467f-a8f7-112233445566",
    "companyVehicleId": "c9a646d3-9c61-4cb7-bfcd-778899001122",
    "companyDriverId": "4d3c2b1a-1111-2222-3333-445566778899",
    "departureTime": "22:30:00",
    "price": 250000,
    "daysOfWeek": [1, 2, 3, 4, 5, 6, 0],
    "effectiveFrom": "2026-11-28",
    "effectiveTo": null,
    "advanceBookingDays": 14,
    "excludedDates": ["2026-12-31"],
    "isActive": true
  }
  ```
  *(Nếu không truyền `daysOfWeek` hoặc truyền `null`, Backend mặc định chạy cả 7 ngày `[0, 1, 2, 3, 4, 5, 6]`. Nếu truyền mảng rỗng `[]`, Backend sẽ báo lỗi `400`).*

* **Response `200 OK`:**
  ```json
  {
    "code": 200,
    "message": "Success",
    "data": {
      "id": "638911de-751a-4f80-afa0-9d6ba21c2d7f",
      "companyId": "a1b2c3d4-0000-1111-2222-333344445555",
      "name": "Mỹ Đình - Vinh | Giường nằm 22:30",
      "routeId": "8f14e45f-ceea-467f-a8f7-112233445566",
      "routeName": "Bến xe Mỹ Đình - Bến xe Bắc Vinh",
      "companyVehicleId": "c9a646d3-9c61-4cb7-bfcd-778899001122",
      "plateNumber": "29B-12345",
      "seatCapacity": 34,
      "companyDriverId": "4d3c2b1a-1111-2222-3333-445566778899",
      "driverName": "Nguyễn Văn Tài",
      "departureTime": "22:30:00",
      "price": 250000,
      "daysOfWeek": [0, 1, 2, 3, 4, 5, 6],
      "effectiveFrom": "2026-11-28",
      "effectiveTo": null,
      "advanceBookingDays": 14,
      "excludedDates": ["2026-12-31"],
      "isActive": true,
      "lastGeneratedThroughDate": "2026-12-11",
      "lastGeneratedAtUtc": "2026-11-27T06:15:00Z",
      "createdAt": "2026-11-27T06:15:00Z",
      "lastUpdateAt": null,
      "upcomingGeneratedShowtimeCount": 14,
      "generationSummary": {
        "templateId": "638911de-751a-4f80-afa0-9d6ba21c2d7f",
        "windowStartDate": "2026-11-28",
        "windowEndDate": "2026-12-11",
        "generatedCount": 14,
        "skippedExistingOrConflictCount": 0,
        "skippedExcludedOrInactiveDayCount": 0,
        "updatedFutureShowtimesCount": 0,
        "revokedFutureShowtimesCount": 0,
        "protectedBookedShowtimesCount": 0
      }
    }
  }
  ```

---

#### 2) Lấy danh sách lịch chạy định kỳ của nhà xe
* **Endpoint:** `GET /bus-schedule-templates`
* **Response `200 OK`:** `ApiResponse<BusScheduleTemplateResponseDto[]>` (`data` là mảng các phần tử có cấu trúc giống mục 1, trong đó `generationSummary` có giá trị `null`).

---

#### 3) Xem chi tiết 1 lịch chạy định kỳ
* **Endpoint:** `GET /bus-schedule-templates/{id}`
* **Response `200 OK`:** `ApiResponse<BusScheduleTemplateResponseDto>` (`generationSummary` có giá trị `null`).

---

#### 4) Cập nhật lịch chạy định kỳ
* **Endpoint:** `PUT /bus-schedule-templates/{id}`
* **Request Body:** *(Mọi trường thông tin đều là tùy chọn; chỉ các trường khác `null` mới được cập nhật)*
  ```json
  {
    "name": "Mỹ Đình - Vinh | Giường nằm 23:00",
    "routeId": "8f14e45f-ceea-467f-a8f7-112233445566",
    "companyVehicleId": "c9a646d3-9c61-4cb7-bfcd-778899001122",
    "companyDriverId": "4d3c2b1a-1111-2222-3333-445566778899",
    "departureTime": "23:00:00",
    "price": 280000,
    "daysOfWeek": [1, 3, 5, 0],
    "effectiveFrom": "2026-11-28",
    "effectiveTo": null,
    "clearEffectiveTo": false,
    "advanceBookingDays": 21,
    "excludedDates": ["2026-12-31", "2027-01-01"],
    "applyToUnbookedFutureShowtimes": true
  }
  ```
* **Response `200 OK`:** `ApiResponse<BusScheduleTemplateResponseDto>` (kèm `generationSummary` chứa đầy đủ số chuyến cập nhật, thu hồi, sinh mới và số chuyến được bảo vệ).

---

#### 5) Bật / Tạm dừng lịch chạy định kỳ
* **Endpoint:** `PATCH /bus-schedule-templates/{id}/status`
* **Request Body:**
  ```json
  {
    "isActive": false,
    "revokeUnbookedFutureShowtimes": true
  }
  ```
* **Response `200 OK`:** `ApiResponse<BusScheduleTemplateResponseDto>` (kèm `generationSummary`).

---

#### 6) Chủ động sinh bù chuyến ngay lập tức
* **Endpoint:** `POST /bus-schedule-templates/{id}/generate-now`
* **Request Body:** Không có.
* **Response `200 OK`:** `ApiResponse<BusScheduleTemplateResponseDto>` (kèm `generationSummary`).

---

#### 7) Xóa lịch chạy định kỳ
* **Endpoint:** `DELETE /bus-schedule-templates/{id}?revokeUnbookedFutureShowtimes=true`
* **Response `200 OK`:**
  ```json
  {
    "code": 200,
    "message": "Success",
    "data": {
      "templateId": "638911de-751a-4f80-afa0-9d6ba21c2d7f",
      "windowStartDate": null,
      "windowEndDate": null,
      "generatedCount": 0,
      "skippedExistingOrConflictCount": 0,
      "skippedExcludedOrInactiveDayCount": 0,
      "updatedFutureShowtimesCount": 0,
      "revokedFutureShowtimesCount": 12,
      "protectedBookedShowtimesCount": 2
    }
  }
  ```

---

## 5. Bảng Mã Lỗi Nghiệp Vụ Để Frontend Xử Lý Nhánh Lỗi

Khi có lỗi, Backend trả về cấu trúc thống nhất `{ "code": <status>, "message": "<thông báo>", "data": null }`:

| HTTP Status | Nguyên nhân xảy ra | Cách xử lý logic ở Frontend |
| :--- | :--- | :--- |
| **`400 Bad Request`** | • `name` rỗng hoặc vượt quá 200 ký tự.<br>• `price <= 0` hoặc `advanceBookingDays` ngoài khoảng `1..60`.<br>• `effectiveTo < effectiveFrom`.<br>• `daysOfWeek` rỗng hoặc chứa số ngoài `0..6`.<br>• Sơ đồ ghế của xe không chứa mã ghế hợp lệ.<br>• Gọi `POST /{id}/generate-now` khi lịch mẫu đang tạm dừng (`isActive = false`). | Kiểm tra điều kiện hợp lệ của dữ liệu đầu vào trước khi gửi request; nếu gọi `generate-now` thì cần kích hoạt lịch mẫu (`isActive: true`) trước. |
| **`401 Unauthorized`** | Token hết hạn, thiếu Token, hoặc trong Token không có claim `companyId` / `userId`. | Chạy luồng làm mới token (`refresh-token`) hoặc yêu cầu đăng nhập lại bằng tài khoản nhà xe. |
| **`403 Forbidden`** | Tài khoản đăng nhập không có quyền `ADMIN_COMPANY`. | Chặn truy cập route quản lý lịch chạy định kỳ đối với các role khác (`User`, `Driver`, `STAFF_COMPANY`). |
| **`404 Not Found`** | • Không tìm thấy `id` lịch mẫu thuộc nhà xe hiện tại (hoặc đã bị xóa).<br>• `routeId`, `companyVehicleId`, `companyDriverId` không thuộc nhà xe hoặc danh mục đó đã bị xóa mềm. | Tải lại danh sách lịch mẫu (`GET /bus-schedule-templates`) hoặc tải lại 3 danh mục Tuyến / Xe / Tài xế để loại bỏ bản ghi cũ đã xóa. |
