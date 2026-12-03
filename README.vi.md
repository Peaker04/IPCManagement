# IPCManagement

[English](README.md) · **Tiếng Việt**

IPCManagement là hệ thống ERP cho bếp ăn công nghiệp. Điều phối lập thực đơn và bàn giao nhu cầu nguyên liệu cho kho. Khi lượng xuất lệch định mức, quản lý có thể lần về từng phiếu để kiểm tra và chốt lô.

## Bàn điều hành đối soát nguyên liệu

![Tổng quan MRX với số lô, số dòng chênh lệch cần xử lý và bốn bước từ lập lô đến chốt đối soát](docs/media/mrx-dashboard.png)

## Demo đối soát nguyên liệu

[![Xem trước thực đơn, cách tính lượng bầu và hồ sơ lô đã chốt](docs/media/mrx-preview.gif)](https://cdn.jsdelivr.net/gh/Peaker04/IPCManagement@db73a12ba4e7d7170448bad18c9e550b5fc8ab25/docs/media/mrx-demo.mp4)

[Xem video (4 phút 03 giây, thuyết minh và phụ đề tiếng Việt)](https://cdn.jsdelivr.net/gh/Peaker04/IPCManagement@db73a12ba4e7d7170448bad18c9e550b5fc8ab25/docs/media/mrx-demo.mp4)

- **0:00 · Vòng đời lô đối soát.** 12 suất mặn và 4 suất chay cần 1.280 g bầu. Theo dõi hai lần xuất kho và cách quản lý xử lý 67 g xuất vượt.
- **2:22 · Tra cứu và bàn giao.** Đối chiếu định mức món, xem các tệp bàn giao và lần về phiếu xuất bổ sung để biết vì sao bếp cần thêm bầu.

## Quy trình nghiệp vụ

| Quy trình | Công việc và chứng từ |
| --- | --- |
| Vận hành bếp (`DEFAULT`) | Nhân viên lập thực đơn, duyệt mua hàng, nhận nguyên liệu và xuất kho cho bếp. Phiếu nhập và phiếu xuất cập nhật số lượng tồn kho thực tế. |
| Đối soát nguyên liệu (`MATERIAL_RECONCILIATION`) | Nhân viên lập kế hoạch chốt nhu cầu nguyên liệu của khách hàng rồi bàn giao lô cho kho. Thủ kho ghi lượng xuất hằng ngày theo từng dòng nguyên liệu. Các bên kiểm tra chênh lệch trước khi chốt lô. Phiếu xuất trong quy trình này chỉ ghi vào sổ đối soát. |

Hai quy trình dùng chung danh mục nguyên liệu. Mỗi phiếu xuất đối soát gắn với một lô và một ngày phục vụ cụ thể, giúp nhân viên truy ngược khoản chênh lệch về đúng dòng nhu cầu ban đầu. [Luồng nghiệp vụ](docs/FLOWS.md) · [Quy tắc đối soát](docs/domain/material-reconciliation.md)

## Kiến trúc

Xem [các phân hệ giao diện](frontend/src/features), [các phân hệ API](backend/src/IPCManagement.Api/Features) và [kiến trúc hệ thống](docs/ARCHITECTURE.md).

Frontend viết bằng React và TypeScript, dùng Vite và gọi API ASP.NET Core trên .NET 10. Backend tổ chức controller và service theo phân hệ nghiệp vụ, dùng Entity Framework Core để lưu dữ liệu vào MySQL. Các kiểu TypeScript dùng chung ở frontend được sinh từ đặc tả OpenAPI của backend. [Hợp đồng API](frontend/src/shared/api/contracts)

Khi thủ kho gửi phiếu xuất đối soát, API kiểm tra phiên bản lô để phát hiện thay đổi đồng thời. Nếu người khác đã cập nhật lô sau khi thủ kho mở màn hình, API từ chối phiếu dùng phiên bản cũ. Bài kiểm thử hồi quy so sánh trạng thái dữ liệu trước và sau lần gửi để xác nhận lệnh bị từ chối không làm thay đổi dữ liệu. [Xử lý phiếu xuất](backend/src/IPCManagement.Api/Features/Inventory/Services/ReconciliationInventoryIssueCreator.cs) · [Kiểm thử xuất kho](backend/tests/IPCManagement.Api.Tests/ReconciliationWarehouseIssueApplicationPathTests.cs)

Triển khai MRX với một bản sao API. Phiên xem trước khi nhập Excel được lưu trong bộ nhớ của tiến trình. [Điều kiện triển khai](docs/OPERATIONS.md#mrx-replica-gate)

## Chạy trên máy cá nhân

Cần có Node.js từ 22.19 trở lên, npm, MySQL 8.0 và [phiên bản .NET SDK quy định trong global.json](global.json).

1. Cấu hình API để kết nối tới một cơ sở dữ liệu MySQL riêng trên máy. Trong môi trường Development, API tự áp dụng các migration còn chờ khi khởi động. Thiết lập các biến môi trường `ConnectionStrings__DefaultConnection`, `JwtSettings__SecretKey` (ít nhất 32 ký tự), `JwtSettings__Issuer` và `JwtSettings__Audience`. [Cấu hình mẫu](backend/src/IPCManagement.Api/appsettings.json.example) · [Hướng dẫn cấu hình môi trường](docs/ENGINEERING.md#environment-and-local-run)
2. Từ thư mục gốc của dự án, cài đặt các gói phụ thuộc và khởi động API.

   ```sh
   npm ci
   dotnet restore backend/IPCManagement.slnx
   npm run be
   ```

3. Mở terminal thứ hai tại thư mục gốc và khởi động frontend.

   ```sh
   npm run fe
   ```

Mở địa chỉ Vite hiển thị trong terminal (mặc định là `http://localhost:5173`). Với cấu hình khởi chạy mặc định của API, có thể kiểm tra backend đã sẵn sàng tại `http://localhost:5262/health/ready`.

## Kiểm thử

Từ thư mục gốc, chạy nhóm kiểm thử backend dùng trong CI (xUnit) và bộ kiểm thử đơn vị của frontend (Vitest).

```sh
npm run test:be:ci
npm run test:fe:unit
```

Các bài kiểm thử trình duyệt bằng Playwright có yêu cầu môi trường riêng. [Hướng dẫn kiểm thử](docs/ENGINEERING.md) · [Quy trình CI](.github/workflows/verify.yml)

## Tài liệu

- [Kiến trúc và phạm vi từng phân hệ](docs/ARCHITECTURE.md)
- [Triển khai và giới hạn vận hành](docs/OPERATIONS.md)
- [Mục lục tài liệu](docs/README.md)
