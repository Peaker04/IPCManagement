# MRX Full Audit Remediation & 6-Layer Local Verification Plan

**Date:** 2026-12-05  
**Branch:** `codex/mrx-full-audit-remediation-20261205` (branched cleanly from `origin/main` @ `7a5a2b723`)  
**Worktree:** `.worktrees/mrx-full-audit-remediation-20261205`  
**Mode Scope:** `MATERIAL_RECONCILIATION` (`DOM-MODE-1` strict isolation from `DEFAULT`)

---

## 1. Executive Audit Summary (Verified 2026-12-05)

A 4-track swarm audit + targeted verification across **207 MRX-related test/fixture/evidence files** and all backend/frontend MRX modules confirmed:
- **Test Integrity Breakdown (207 files)**: **80 `[R]` Real (38.6%)**, **15 `[F]` Fake/Tautological (+6 embedded)**, **6 `[C]` Circular/Self-mocked (+1 embedded)**, **106 `[D]` Degraded/Silent-skip/DTO-drifted/SQLite-blindspot (51.2%)**.
- **Production TA-5 Pollution**: 19+ backend production files contain ~70 `InMemory`/`Sqlite`/`!IsRelational()`/test-only branches (`sqlite_master`, `InMemoryIssueLineLocks`, divergent `MrxAuditScopeQuery`, unprotected `requestContext == null` fallbacks).
- **Backend Conflicts (`P0/P1`)**:
  - `C1 [P0]`: `SystemOperationEligibility.ExcludedControllers` lists stale controller names leaving live DEFAULT controllers (`MaterialDemand`, `ProductionPlans`, `CoordinationOrders`, `ServiceRunVarianceDeclarations`, `InventoryReceipts`, `Stocktakes`, `LegacyLineageDispositions`, 8 DEFAULT `WeeklyMenuImportsController.Amendments` actions, `ReconciliationConfigurationController`) unguarded across modes.
  - `C2 [P0]`: `MenuAmendment` lacks `OriginMode`, causing 4-way cross-mode contamination across Dashboard, MRX Inbox, MRX Reject, and DEFAULT Execute/BreakGlass.
  - `C3 [P0]`: `InventoryReturnService.ConfirmReceiptAsync` unconditionally mutates physical `CurrentStock`/`StockMovement` on MRX returns and allows return confirmation on `COMPLETED` batches.
  - `C4 [P0]`: `AuditReportService` breaks fail-closed MRX default/invalid `sourceFamily`, stamps `"NOT_APPLICABLE"` on non-issue MRX records, caps CSV export at 1,000 rows, and hides `MRX_CATALOG`.
  - `C5 [P0]`: RBAC §9.1 violations (`ReconciliationReadAccess` grants Chef/Warehouse access to restricted reports/registers; `InventoryIssuesController` GET exposes MRX issues to Chef/Procurement/Manager; `/batches/{id}/dishes` blocks Coordinator & Manager).
  - `D1 [P0]`: Missing `AuditLog` writes on MRX batch lifecycle (`CreateDraft`, `Ready`, `Transfer`, `Complete`) and dispositions; single-batch vs multi-batch `MrxAuditScopeQuery` divergence and incomplete MRX amendment scope.
  - `C6–C10`, `D2–D3`, `R1–R5 [P1/P2]`: Cross-mode document invalidation (`WeeklyMenuImportPersistence` & `MealQuantityPlanService`), `ROLLED_BACK` `MenuVersion` selection + shared `MenuCode` deletion, `TRANSFERRED` omitted in `HasWorkInProgressAsync`, stale post-return disposition trap, unit/rounding/shift/calendar/sunday/export divergences, missing `ExecuteProtectedAsync`/unique `(CustomerId, WeekStartDate)` fence, dashboard N*daily recompute, 3x duplicate import analysis, and dead paths.
- **Frontend Conflicts (`P0/P1`)**:
  - `P0-1`: Weekly warehouse summary cancels opposite daily over/under variances (`remainingQuantity += l.remainingQuantity` signed float math).
  - `P0-2`: 409 conflict reload in Reconciliation uses stale `mrx_raw_batch_*` within 60s TTL (`forceRefresh = false`) and modal holds static snapshot `selectedDispositionLine`.
  - `P0-3`: Legacy batch Warehouse `"Lịch sử phiếu"` tab blocked inside `isLineageMissing409` boundary; Reconciliation completion disabled for legacy batches (`weeklyStatus === undefined` + blocked under-issue disposition).
  - `P0-4`: Operational mode switch (`DEFAULT <-> MATERIAL_RECONCILIATION`) does not purge `serverStateCache`, `queryClient`, `workspaceSessionStore`, or `idempotencyManager`.
  - `P0-5`: `"Món & BOM đã đóng băng"` button shown to Coordinator/Manager despite `ReconciliationWarehouseReadAccess` (`403`).
  - `P1-1..P1-8`: `useWorkbenchQuery` cross-scope leak & `visibilitychange` draft wipe, `MRX_DAY_LOCKED` missing reload keeping open drafts, `useMrxBatchWorkspace` 409/stale-preview recovery, Sunday history unreachable + single-day `needsReviewCount` misattribution + completion modal closed on 409, supplemental 409 missing reload/invalidation + 0-required lines filtered out, missing `invalidateMrxCaches()` on shared writes, RBAC/mode guard gaps, and Chef raw `fetch` CSV export + leaked version/Sunday.

---

## 2. Complete 6-Layer Local MRX Test Taxonomy (PowerShell 5.1)

*(Run inside `$WT = ".worktrees/mrx-full-audit-remediation-20261205"`. Never touch `ipcmanagement` directly; MySQL tests run ONLY against `ipc_lane8`/`ipc_lane9` or disposable clone `ipc_mrx_evidence_<runId>`.)*

- **Layer 0 (Static, OpenAPI, Schema Parity, Zero-Fake-API & EF Model Gates)**:
  - `npm run verify:quick`
  - `npm run check:architecture-growth`
  - `npm run test:conformance-contracts`
  - `npm run check:workflow-api-boundary -w frontend`
  - `npm run check:route-budgets -w frontend`
  - `npm run test:phase05-fixture-determinism`
  - `dotnet build backend/src/IPCManagement.Api/IPCManagement.Api.csproj -c Release --no-restore`
  - `dotnet ef migrations has-pending-model-changes --project backend/src/IPCManagement.Api/IPCManagement.Api.csproj --startup-project backend/src/IPCManagement.Api/IPCManagement.Api.csproj --no-build -- --no-connect`
  - `npm run check:api-contract`
- **Layer 1 (Backend Unit & CI-Safe Core)**:
  - `npm run test:be:ci`
  - `dotnet test backend/tests/IPCManagement.Application.Tests/IPCManagement.Application.Tests.csproj`
- **Layer 2 (Windows PowerShell Safety Contracts, OpenXML Schema, Disposable MySQL Tests & Sequential Migration Replay)**:
  - `npm run test:be:windows`
  - `dotnet test backend/tests/IPCManagement.Api.Tests/IPCManagement.Api.Tests.csproj --filter "FullyQualifiedName~PreparationWorkbookSchemaTests|FullyQualifiedName~MrxAuditQueryPlanCaptureTests"`
  - Real MySQL integration/concurrency suite (`MySqlDisposableTestFixture` collection)
  - Sequential MySQL replay on `ipc_lane8` (`IPC_RUN_MYSQL_MIGRATION_TESTS=1`)
- **Layer 3 (Frontend Lint, Depcruise, Build, Vitest Unit & Contract Suite)**:
  - `npm run lint:fe`
  - `npm run depcruise:fe`
  - `npm run build:fe`
  - `npm run test:fe:unit`
- **Layer 4 (Browser Mocked Specs on Dedicated Worktree Vite + Real-MySQL Playwright E2E via `Invoke-MrxDisposableEvidence.ps1` on Ports `5263`/`5174`)**:
  - `powershell -NoProfile -ExecutionPolicy Bypass -File scripts/mrx-evidence/Invoke-MrxDisposableEvidence.ps1 -Mode Preflight -Profile Qualification -Diagnostic Golden`
  - `-Diagnostic LifecycleAcceptance`
  - `-Diagnostic ExportConsistency`
  - `-Diagnostic MenuReimport`
  - `-Diagnostic CustomerWorstCase`
  - `-Diagnostic UiAcceptance`
- **Layer 5 (Performance, Desktop Reflow, CDP GC Memory & Multi-User Endurance)**:
  - `-Diagnostic MeasurementCheck` (`@G7-Desktop` + `@G7-Memory` + 2m `@G8-Five-User` smoke)
  - `-Diagnostic HttpBaseline` (when a multi-customer ANV/DAV/FU snapshot is available)

---

## 3. Execution Phases

1. **Phase 0**: Isolated clean worktree (`origin/main`), real `npm ci`, plan artifact & `.planning/WORK.md` active state, pre-fix baseline capture.
2. **Phase 1**: Shared C#-grounded `mrxFixtureFactories.ts`, elimination/rewrite of all `[F]`/`[C]`/`[D]` fake tests & tautologies across FE/BE/Browser, zero-fail E2E gates (`g7`, `g8`, `mrx-divider`, `g2`, `g5`), fail-closed `EXPLAIN FORMAT=JSON` post-seeding query-plan gate in `Invoke-MrxDisposableEvidence.ps1`, AST upgrade to `ZeroFakeApiAndTestAuditGuard.test.ts`, and creation of missing `operationalPageContracts.test.ts`.
3. **Phase 2**: Backend P0 (`C1`–`C5`, `D1`), Backend P1/redundancy (`C6`–`C10`, `D2`–`D3`, `R1`–`R5`), migration `AddMenuAmendmentOriginMode`, OpenAPI/TS contract regeneration, and Frontend P0/P1/cache fixes (`P0-1`..`P0-5`, `P1-1`..`P1-8`, `P2-1`..`P2-4`).
4. **Phase 3**: Shared disposable migrated-MySQL test fixture (`MySqlDisposableTestFixture`), migration of `[C]`/`[D]` persistence/concurrency tests to real MySQL, and complete removal of ~70 production TA-5 `InMemory`/`Sqlite`/`sqlite_master`/`InMemoryIssueLineLocks` branches + silent `requestContext == null` downgrades.
5. **Phase 4**: Complete coverage gaps from `docs/domain/material-reconciliation.md` (including 6th RBAC role `PURCHASING`, supplier groups E2E, post-return disposition chain, legacy actuals `410 Gone`, supplemental demand workflow, audit journal E2E), run full 6-layer local verification with MySQL clone proof, execute mandatory review gates (`ipc-test-audit`, `ipc-ui-review`, `ipc-code-review`), update `.planning/WORK.md`, and emit final evidence report.
