# IPCManagement

**English** · [Tiếng Việt](#tiếng-việt)

IPCManagement helps industrial kitchens turn a customer's weekly menu into a purchasing and warehouse plan. Planners enter dishes and serving counts, the system calculates ingredient demand from recipes, and purchasing staff use the resulting shortages to prepare orders for approval.

## How it works

| Workflow | What the team records |
| --- | --- |
| Kitchen operations (`DEFAULT`) | Staff plan meals, approve purchases, receive ingredients and issue stock to the kitchen. Warehouse receipts and issues update physical inventory. |
| Material reconciliation (`MATERIAL_RECONCILIATION`) | A planner freezes the expected ingredient quantities for a customer and hands the batch to the warehouse. Staff record daily issues against its ingredient lines and review differences before closing the batch. These entries leave physical stock unchanged. |

Both workflows use the same ingredient catalog. A reconciliation issue belongs to a specific batch and service date, so staff can trace a discrepancy back to the requirement that produced it. [Business workflows](docs/FLOWS.md) · [Reconciliation rules](docs/domain/material-reconciliation.md)

## Architecture

The React and TypeScript frontend uses Vite and calls an ASP.NET Core API targeting .NET 10. The API groups controllers and services by business feature and persists data in MySQL through Entity Framework Core. The frontend's shared TypeScript contract is generated from the API's OpenAPI specification. [Frontend features](frontend/src/features) · [Backend features](backend/src/IPCManagement.Api/Features) · [API contracts](frontend/src/shared/api/contracts)

Reconciliation issues use a batch version to detect concurrent edits. If another operator has updated the batch since the screen loaded, the API rejects the stale issue. A regression test captures the database state before the attempt and checks it again after the rejection. [Issue service](backend/src/IPCManagement.Api/Features/Inventory/Services/ReconciliationInventoryIssueCreator.cs) · [Warehouse issue tests](backend/tests/IPCManagement.Api.Tests/ReconciliationWarehouseIssueApplicationPathTests.cs)

## Run locally

You need Node.js 22.19+, npm, MySQL 8.0 and the [.NET SDK specified in global.json](global.json).

1. Configure the API with a dedicated local MySQL database. In Development, the API applies pending migrations at startup. Set `ConnectionStrings__DefaultConnection`, `JwtSettings__SecretKey` (at least 32 characters), `JwtSettings__Issuer` and `JwtSettings__Audience` in your local environment. [Configuration example](backend/src/IPCManagement.Api/appsettings.json.example) · [Environment guide](docs/ENGINEERING.md#environment-and-local-run)
2. From the repository root, install dependencies and start the API.

   ```sh
   npm ci
   dotnet restore backend/IPCManagement.slnx
   npm run be
   ```

3. In a second terminal at the repository root, start the frontend.

   ```sh
   npm run fe
   ```

Open the address printed by Vite (default `http://localhost:5173`). With the default API profile, `http://localhost:5262/health/ready` reports backend readiness.

## Tests

From the repository root, run the backend CI selection (xUnit) and frontend unit suite (Vitest).

```sh
npm run test:be:ci
npm run test:fe:unit
```

Playwright browser tests have separate environment requirements. [Testing guide](docs/ENGINEERING.md) · [CI workflow](.github/workflows/verify.yml)

## Documentation

- [Architecture and module boundaries](docs/ARCHITECTURE.md)
- [Deployment and operating limits](docs/OPERATIONS.md)
- [Documentation index](docs/README.md)

---

## Tiếng Việt

[English](#ipcmanagement) · **Tiếng Việt**

IPCManagement giúp bếp ăn công nghiệp lập kế hoạch mua hàng và xuất kho từ thực đơn tuần của từng khách hàng. Nhân viên lập kế hoạch nhập món ăn và số suất. Hệ thống tính nhu cầu nguyên liệu theo định mức từng món. Bộ phận mua hàng dựa vào lượng còn thiếu để lập đơn và trình duyệt.

## Quy trình nghiệp vụ

| Quy trình | Công việc và chứng từ |
| --- | --- |
| Vận hành bếp (`DEFAULT`) | Nhân viên lập thực đơn, duyệt mua hàng, nhận nguyên liệu và xuất kho cho bếp. Phiếu nhập và phiếu xuất cập nhật số lượng tồn kho thực tế. |
| Đối soát nguyên liệu (`MATERIAL_RECONCILIATION`) | Nhân viên lập kế hoạch chốt nhu cầu nguyên liệu của khách hàng rồi bàn giao lô cho kho. Thủ kho ghi lượng xuất hằng ngày theo từng dòng nguyên liệu. Các bên kiểm tra chênh lệch trước khi chốt lô. Phiếu xuất trong quy trình này chỉ ghi vào sổ đối soát. |

Hai quy trình dùng chung danh mục nguyên liệu. Mỗi phiếu xuất đối soát gắn với một lô và một ngày phục vụ cụ thể, giúp nhân viên truy ngược khoản chênh lệch về đúng dòng nhu cầu ban đầu. [Luồng nghiệp vụ](docs/FLOWS.md) · [Quy tắc đối soát](docs/domain/material-reconciliation.md)

## Kiến trúc

Frontend viết bằng React và TypeScript, dùng Vite và gọi API ASP.NET Core trên .NET 10. Backend tổ chức controller và service theo phân hệ nghiệp vụ, dùng Entity Framework Core để lưu dữ liệu vào MySQL. Các kiểu TypeScript dùng chung ở frontend được sinh từ đặc tả OpenAPI của backend. [Các phân hệ frontend](frontend/src/features) · [Các phân hệ backend](backend/src/IPCManagement.Api/Features) · [Hợp đồng API](frontend/src/shared/api/contracts)

Khi thủ kho gửi phiếu xuất đối soát, API kiểm tra phiên bản lô để phát hiện thay đổi đồng thời. Nếu người khác đã cập nhật lô sau khi thủ kho mở màn hình, API từ chối phiếu dùng phiên bản cũ. Bài kiểm thử hồi quy so sánh trạng thái dữ liệu trước và sau lần gửi để xác nhận lệnh bị từ chối không làm thay đổi dữ liệu. [Xử lý phiếu xuất](backend/src/IPCManagement.Api/Features/Inventory/Services/ReconciliationInventoryIssueCreator.cs) · [Kiểm thử xuất kho](backend/tests/IPCManagement.Api.Tests/ReconciliationWarehouseIssueApplicationPathTests.cs)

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
