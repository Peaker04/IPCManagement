# IPCManagement

**English** · [Tiếng Việt](README.vi.md)

IPCManagement is an ERP for industrial kitchens. Teams use it to plan meals, hand ingredient requirements to the warehouse and trace differences between planned and issued quantities back to individual slips.

## Material reconciliation dashboard

![MRX dashboard showing batch counts, discrepancies awaiting review and the four steps from menu planning to reconciliation](docs/media/mrx-dashboard.png)

## Material reconciliation demo

[![Preview of the daily menu, ingredient calculation and signed-off batch](docs/media/mrx-preview.gif)](https://cdn.jsdelivr.net/gh/Peaker04/IPCManagement@db73a12ba4e7d7170448bad18c9e550b5fc8ab25/docs/media/mrx-demo.mp4)

[Watch the demo (4 min 03 sec, Vietnamese audio and captions)](https://cdn.jsdelivr.net/gh/Peaker04/IPCManagement@db73a12ba4e7d7170448bad18c9e550b5fc8ab25/docs/media/mrx-demo.mp4)

- **0:00 · Batch lifecycle.** Twelve regular servings and four vegetarian servings require 1,280 g of bottle gourd. Follow the warehouse issues and the manager’s decision on the extra 67 g.
- **2:22 · Records and handoff.** Trace the quantities back to recipes, see the exported records and check the supplementary issue slip that explains why the kitchen needed more.

## How it works

| Workflow | What the team records |
| --- | --- |
| Kitchen operations (`DEFAULT`) | Staff plan meals, approve purchases, receive ingredients and issue stock to the kitchen. Warehouse receipts and issues update physical inventory. |
| Material reconciliation (`MATERIAL_RECONCILIATION`) | A planner freezes the expected ingredient quantities for a customer and hands the batch to the warehouse. Staff record daily issues against its ingredient lines and review differences before closing the batch. These entries leave physical stock unchanged. |

Both workflows use the same ingredient catalog. A reconciliation issue belongs to a specific batch and service date, so staff can trace a discrepancy back to the requirement that produced it. [Business workflows](docs/FLOWS.md) · [Reconciliation rules](docs/domain/material-reconciliation.md)

## Architecture

Explore the [web application](frontend/src/features), [API modules](backend/src/IPCManagement.Api/Features) and [system architecture](docs/ARCHITECTURE.md).

The React and TypeScript frontend uses Vite and calls an ASP.NET Core API targeting .NET 10. The API groups controllers and services by business feature and persists data in MySQL through Entity Framework Core. The frontend's shared TypeScript contract is generated from the API's OpenAPI specification. [API contracts](frontend/src/shared/api/contracts)

Reconciliation issues use a batch version to detect concurrent edits. If another operator has updated the batch since the screen loaded, the API rejects the stale issue. A regression test captures the database state before the attempt and checks it again after the rejection. [Issue service](backend/src/IPCManagement.Api/Features/Inventory/Services/ReconciliationInventoryIssueCreator.cs) · [Warehouse issue tests](backend/tests/IPCManagement.Api.Tests/ReconciliationWarehouseIssueApplicationPathTests.cs)

Run one API replica for MRX. Excel import preview tickets are held in process memory. [Deployment constraints](docs/OPERATIONS.md#mrx-replica-gate)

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
