import { RouteWorkbenchLoadingFallback } from '../routes/RouteWorkbenchLoadingFallback';
import { describe, it, expect, beforeEach, vi } from 'vitest';
import { render, screen } from '@testing-library/react';
import { MemoryRouter, Routes, Route } from 'react-router-dom';
import { AuthProvider } from '../store/authContext';
import { serverStateCache } from '../store/serverStateCache';
import { workspaceSessionStore } from '../store/workspaceSessionStore';
import { MrxDailyIssueWorkbench } from '../features/warehouse/MrxDailyIssueWorkbench';
import { ReconciliationPage } from '../features/reconciliation/ReconciliationPage';
import { MrxBatchWorkbench } from '../features/weekly-menu/MrxBatchWorkbench';
import { WeeklyMenuPage } from '../features/weekly-menu/WeeklyMenuPage';
import { MealOrdersPage } from '../features/coordination/MealOrdersPage';
import { ChefDashboardPage } from '../features/chef/ChefDashboardPage';
import { PurchasingPage } from '../features/purchasing/PurchasingPage';
import { AdminDataPage } from '../features/admin/AdminDataPage';
import { ApprovalPage } from '../features/approvals/ApprovalPage';
import {
  MOCK_WEEKLY_MENU_DATA,
  MOCK_COORDINATION_DATA,
  MOCK_CHEF_DATA,
  MOCK_PURCHASE_ORDERS,
  MOCK_SUPPLIERS,
  MOCK_APPROVALS,
} from '../test/fixtures';
import { currentWeekStart, todayInBusinessTimezone } from '../utils/dates';
import { systemApi } from '../api/systemApi';
import { mrxApi, type MrxWarehouseDaily, type MrxIssuePage, type MrxWeeklySource, type MrxBatch, type ReconciliationBatchSummary } from '../api/mrxApi';
import { weeklyMenuApi } from '../api/weeklyMenuApi';
import { coordinationApi } from '../api/coordinationApi';
import { chefApi } from '../api/chefApi';
import { purchasingApi } from '../api/purchasingApi';
import { adminApi } from '../api/adminApi';
import { bomApi } from '../api/bomApi';
import * as approvalClient from '../api/client';

describe('Gate 4: Synchronous Render #1 Cache-Hit & Anti-Skeleton Verification', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    serverStateCache.clearAll();
    workspaceSessionStore.clearScope();

    localStorage.setItem('ipc_v3_mode', 'MATERIAL_RECONCILIATION');
    localStorage.setItem(
      'ipc_v3_user',
      JSON.stringify({
        userId: 'u-admin-1',
        username: 'admin',
        fullName: 'Admin User',
        roleCode: 'ADMIN',
        roleName: 'Admin',
        isActive: true,
        isAdminFullAccess: true,
        permissions: ['*'],
      })
    );

    vi.spyOn(systemApi, 'getOperationalMode').mockResolvedValue({
      mode: 'MATERIAL_RECONCILIATION',
      label: 'Đối chiếu nguyên liệu',
      version: 1,
      updatedAt: '2026-10-26T00:00:00Z',
      reasonRequired: false,
      capabilities: { navigation: [], pageTabs: {} },
    });
  });

  it('MrxDailyIssueWorkbench: Render #1 synchronously mounts cached batch data without skeleton flash or empty state when clicked from naked sidebar link', () => {
    const testBatchId = 'batch-daily-test-1';
    const testDate = '2026-10-26';
    const mockDaily: MrxWarehouseDaily = {
      batchId: testBatchId,
      batchStatus: 'IN_PROGRESS',
      sourceVersion: 3,
      weeklyStatus: 'IN_PROGRESS',
      compatibility: { canRead: true, canIssueByDate: true },
      dates: [
        {
          serviceDate: testDate,
          status: 'PARTIAL',
          isApplicable: true,
          requiredQuantity: 15,
          issuedQuantity: 10,
          returnedQuantity: 0,
          remainingQuantity: 5,
          lines: [
            { frozenBaselineQuantity: 15, approvedSupplementalQuantity: 0,
              dailyLineId: 'dl-1',
              batchLineId: 'bl-1',
              ingredientId: 'ing-1',
              ingredientCode: 'NL-THIT-HEO',
              ingredientName: 'Thịt heo nạc đùi',
              canonicalUnitId: 'u-kg',
              canonicalUnitName: 'kg',
              requiredQuantity: 15,
              issuedQuantity: 10,
              returnedQuantity: 0,
              remainingQuantity: 5,
              quantityStatus: 'UNDER_ISSUED',
              hasValidDisposition: false,
            },
          ],
        },
      ],
    };
    const mockHistory: MrxIssuePage = {
      items: [],
      totalCount: 0,
      pageNumber: 1,
      pageSize: 25,
      totalPages: 0,
      hasPrev: false,
      hasNext: false,
    };

    // 1. Pre-seed serverStateCache & workspaceSessionStore
    vi.spyOn(mrxApi, 'getWarehouseDaily').mockResolvedValue(mockDaily);
    vi.spyOn(mrxApi, 'getIssues').mockResolvedValue(mockHistory);
    vi.spyOn(mrxApi, 'getBatchPage').mockResolvedValue({
      items: [
        {
          batchId: testBatchId,
          customerId: 'c-anv',
          customerCode: 'ANV',
          customerName: 'AMANN',
          weekStartDate: '2026-10-26',
          weekEndDate: '2026-11-01',
          status: 'IN_PROGRESS',
          version: 3,
          createdAt: '2026-10-25T00:00:00Z',
        },
      ],
      totalCount: 1,
      pageNumber: 1,
      pageSize: 50,
      totalPages: 1,
      hasPrev: false,
      hasNext: false,
    });
    serverStateCache.set(`mrx_daily_${testBatchId}`, { daily: mockDaily, history: mockHistory, isCompatibilityBlocked: false });
    serverStateCache.set('mrx_daily_batches', [
      {
        batchId: testBatchId,
        customerId: 'c-anv',
        customerCode: 'ANV',
        customerName: 'AMANN',
        weekStartDate: '2026-10-26',
        weekEndDate: '2026-11-01',
        status: 'IN_PROGRESS',
        version: 3,
        createdAt: '2026-10-25T00:00:00Z',
      },
    ]);

    workspaceSessionStore.setScope({
      customerId: 'c-anv',
      customerCode: 'ANV',
      customerName: 'AMANN',
      serviceDate: testDate,
      weekStartDate: '2026-10-26',
      batchId: testBatchId,
    });

    // 2. Render from naked sidebar URL (NO ?batchId=... in query params!)
    render(
      <AuthProvider>
        <MemoryRouter initialEntries={['/warehouse?view=mrx-daily']}>
          <Routes>
            <Route path="/warehouse" element={<MrxDailyIssueWorkbench />} />
          </Routes>
        </MemoryRouter>
      </AuthProvider>
    );

    // 3. SYNCHRONOUS ASSERTIONS AT RENDER #1:
    // • Zero skeleton
    expect(screen.queryByRole('status', { name: 'Đang tải nội dung' })).not.toBeInTheDocument();
    // • Zero premature empty state
    expect(screen.queryByText('Không có định lượng cho ngày đã chọn')).not.toBeInTheDocument();
    // • Real data rendered synchronously
    expect(screen.getByText('Thịt heo nạc đùi')).toBeInTheDocument();
    expect(screen.getByText('NL-THIT-HEO')).toBeInTheDocument();
    // • Selector in header is synchronously populated with active batch
    const select = screen.getByRole('combobox', { name: 'Chọn lô đối soát xuất kho' });
    expect(select).toHaveValue(testBatchId);
  });

  it('ReconciliationPage: Render #1 synchronously mounts cached reconciliation summary without skeleton flash or empty state when clicked from naked sidebar link', () => {
    const testBatchId = 'batch-recon-test-1';
    const testDate = '2026-10-26';

    const mockSummary: ReconciliationBatchSummary = {
      batchId: testBatchId,
      customerId: 'c-anv',
      customerCode: 'ANV',
      customerName: 'AMANN',
      weekStartDate: '2026-10-26',
      weekEndDate: '2026-11-01',
      version: 5,
      status: 'IN_PROGRESS',
      weeklyStatus: 'IN_PROGRESS',
      lines: [
        {
          id: 'rl-1',
          dailyLineId: 'dl-1',
          ingredientId: 'ing-1',
          unitId: 'u-1',
          version: 1,
          materialCode: 'NL-CA-LOC',
          materialName: 'Cá lóc tươi làm sạch',
          unit: 'kg',
          requiredQuantity: 25.5,
          issuedQuantity: 25.5,
          issuedRequiredDifference: 0,
          status: 'MATCHED',
          triggers: [],
          notes: [],
        },
      ],
    };

    vi.spyOn(weeklyMenuApi, 'getCustomers').mockResolvedValue([
      { customerId: 'c-anv', customerCode: 'ANV', customerName: 'AMANN' },
    ]);
    vi.spyOn(mrxApi, 'getBatchPage').mockResolvedValue({
      items: [
        {
          batchId: testBatchId,
          customerId: 'c-anv',
          customerCode: 'ANV',
          customerName: 'AMANN',
          weekStartDate: '2026-10-26',
          weekEndDate: '2026-11-01',
          status: 'IN_PROGRESS',
          version: 5,
          createdAt: '2026-10-25T00:00:00Z',
        },
      ],
      totalCount: 1,
      pageNumber: 1,
      pageSize: 100,
      totalPages: 1,
      hasPrev: false,
      hasNext: false,
    });
    vi.spyOn(mrxApi, 'getBatchSummary').mockResolvedValue(mockSummary);
    serverStateCache.set(`mrx_recon_${testBatchId}_${testDate}`, mockSummary);
    serverStateCache.set('catalog_customers', [
      { customerId: 'c-anv', customerCode: 'ANV', customerName: 'AMANN' },
    ]);
    serverStateCache.set(`mrx_batches_c-anv_2026-10-26`, [
      {
        batchId: testBatchId,
        customerId: 'c-anv',
        customerCode: 'ANV',
        customerName: 'AMANN',
        weekStartDate: '2026-10-26',
        weekEndDate: '2026-11-01',
        status: 'IN_PROGRESS',
        version: 5,
        createdAt: '2026-10-25T00:00:00Z',
      },
    ]);

    workspaceSessionStore.setScope({
      customerId: 'c-anv',
      customerCode: 'ANV',
      customerName: 'AMANN',
      serviceDate: testDate,
      weekStartDate: '2026-10-26',
      batchId: testBatchId,
    });

    render(
      <AuthProvider>
        <MemoryRouter initialEntries={['/reconciliation']}>
          <Routes>
            <Route path="/reconciliation" element={<ReconciliationPage />} />
          </Routes>
        </MemoryRouter>
      </AuthProvider>
    );

    // SYNCHRONOUS ASSERTIONS AT RENDER #1:
    expect(screen.queryByRole('status', { name: 'Đang tải nội dung' })).not.toBeInTheDocument();
    expect(screen.queryByText('Chưa có dữ liệu rà soát dòng ngày')).not.toBeInTheDocument();
    expect(screen.getByText('Cá lóc tươi làm sạch')).toBeInTheDocument();
    expect(screen.getByRole('combobox', { name: 'Chọn khách hàng đối soát' })).toHaveValue('ANV');
  });

  it('MrxBatchWorkbench: Render #1 mounts a fully cached source, batch and edit scope without a cold skeleton', () => {
    const testCustomerId = 'c-anv';
    const testWeek = '2026-10-26';

    const mockSource: MrxWeeklySource = {
      customerId: testCustomerId,
      customerCode: 'ANV',
      customerName: 'AMANN',
      weekStartDate: testWeek,
      weekEndDate: '2026-11-01',
      menuVersionId: 'mv-published-1',
      menuVersionNo: 4,
      menuVersionStatus: 'PUBLISHED',
      warnings: [],
      validation: { isValid: true, hasCriticalErrors: false, errorCount: 0, warningCount: 0, issues: [] },
    };

    const mockBatch: MrxBatch = {
      batchId: 'batch-weekly-1',
      menuVersionId: 'mv-published-1',
      quantityImportBatchId: 'qib-1',
      status: 'DRAFT',
      version: 1,
      createdAt: '2026-10-25T00:00:00Z',
      lines: [],
    };

    vi.spyOn(weeklyMenuApi, 'getCustomers').mockResolvedValue([
      { customerId: 'c-anv', customerCode: 'ANV', customerName: 'AMANN' },
    ]);
    vi.spyOn(mrxApi, 'getWeeklySource').mockResolvedValue(mockSource);
    vi.spyOn(bomApi, 'getMrxWeeklyCoverage').mockResolvedValue({
      customerId: testCustomerId, weekStartDate: testWeek, menuVersionId: 'mv-published-1',
      priceTierAmount: 25000, missingDishes: [],
    });
    vi.spyOn(mrxApi, 'getBatchPage').mockResolvedValue({
      items: [
        {
          batchId: 'batch-weekly-1',
          customerId: testCustomerId,
          customerCode: 'ANV',
          customerName: 'AMANN',
          weekStartDate: testWeek,
          weekEndDate: '2026-11-01',
          status: 'DRAFT',
          version: 1,
          createdAt: '2026-10-25T00:00:00Z',
        },
      ],
      totalCount: 1,
      pageNumber: 1,
      pageSize: 1,
      totalPages: 1,
      hasPrev: false,
      hasNext: false,
    });
    vi.spyOn(mrxApi, 'getBatch').mockResolvedValue(mockBatch);
    vi.spyOn(mrxApi, 'getEditScope').mockResolvedValue({
      batchId: 'batch-weekly-1',
      batchStatus: 'DRAFT',
      batchVersion: 1,
      menuVersionId: 'mv-published-1',
      days: [],
    });
    vi.spyOn(mrxApi, 'getSourceChangeInbox').mockResolvedValue([]);
    vi.spyOn(mrxApi, 'previewQuantityImport').mockResolvedValue({
      token: 'preview-1',
      expiresAt: '2026-10-26T01:00:00Z',
      contentFingerprint: 'fp-1',
      fingerprintFormatVersion: 3,
      plans: [],
      diagnostics: [],
    });
    vi.spyOn(adminApi, 'getDishes').mockResolvedValue({
      items: [],
      totalCount: 0,
      pageNumber: 1,
      pageSize: 100,
      totalPages: 0,
      hasPrev: false,
      hasNext: false,
    });
    vi.spyOn(bomApi, 'getSupportedPriceTiers').mockResolvedValue([]);
    serverStateCache.set(`mrx_source_${testCustomerId}_${testWeek}`, { source: mockSource, batch: mockBatch });
    serverStateCache.set(`mrx_edit_scope_${testCustomerId}_${testWeek}_mv-published-1:1`, {
      batchId: 'batch-weekly-1', batchStatus: 'DRAFT', batchVersion: 1,
      menuVersionId: 'mv-published-1', days: [],
    });
    serverStateCache.set('catalog_customers', [
      { customerId: 'c-anv', customerCode: 'ANV', customerName: 'AMANN' },
    ]);

    workspaceSessionStore.setScope({
      customerId: testCustomerId,
      customerCode: 'ANV',
      customerName: 'AMANN',
      serviceDate: testWeek,
      weekStartDate: testWeek,
      batchId: 'batch-weekly-1',
    });

    render(
      <AuthProvider>
        <MemoryRouter initialEntries={['/weekly-menu?view=mrx-batch']}>
          <Routes>
            <Route path="/weekly-menu" element={<MrxBatchWorkbench />} />
          </Routes>
        </MemoryRouter>
      </AuthProvider>
    );

    // SYNCHRONOUS ASSERTIONS AT RENDER #1:
    expect(screen.queryByRole('status', { name: 'Đang tải nội dung' })).not.toBeInTheDocument();
    expect(screen.queryByText('Chưa có nguồn thực đơn đã phát hành')).not.toBeInTheDocument();
    expect(screen.getByText('Phiên bản nguồn:')).toBeInTheDocument();
    expect(screen.getByText('v4')).toBeInTheDocument();
    expect(screen.getByRole('combobox', { name: 'Chọn khách hàng MRX' })).toHaveValue(testCustomerId);
  });

  it('WeeklyMenuPage: Render #1 synchronously mounts cached menu schedule without skeleton flash', () => {
    localStorage.setItem('ipc_v3_mode', 'DEFAULT');
    const testWeek = currentWeekStart();
    vi.spyOn(weeklyMenuApi, 'getCustomers').mockResolvedValue([
      { customerId: 'c-1', customerCode: 'DAV', customerName: 'Draxlmaier' },
    ]);
    vi.spyOn(weeklyMenuApi, 'getWeeklyMenuData').mockResolvedValue({
      ...MOCK_WEEKLY_MENU_DATA,
      weekStartDate: testWeek,
    });
    serverStateCache.set('catalog_customers', [
      { customerId: 'c-1', customerCode: 'DAV', customerName: 'Draxlmaier' },
    ]);
    serverStateCache.set(`weekly_menu_DAV_${testWeek}`, {
      ...MOCK_WEEKLY_MENU_DATA,
      weekStartDate: testWeek,
    });

    render(
      <AuthProvider>
        <MemoryRouter initialEntries={['/weekly-menu']}>
          <Routes>
            <Route path="/weekly-menu" element={<WeeklyMenuPage />} />
          </Routes>
        </MemoryRouter>
      </AuthProvider>
    );

    // SYNCHRONOUS ASSERTIONS AT RENDER #1:
    expect(screen.queryByRole('status', { name: 'Đang tải nội dung' })).not.toBeInTheDocument();
    expect(screen.queryByText('Chưa có thực đơn cho tuần này')).not.toBeInTheDocument();
    expect(screen.getByText('Thịt kho trứng cút')).toBeInTheDocument();
  });

  it('MealOrdersPage: Render #1 synchronously mounts cached meal orders without skeleton flash', () => {
    localStorage.setItem('ipc_v3_mode', 'DEFAULT');
    const testDate = todayInBusinessTimezone();
    vi.spyOn(weeklyMenuApi, 'getCustomers').mockResolvedValue([
      { customerId: 'c-1', customerCode: 'DAV', customerName: 'Draxlmaier' },
    ]);
    vi.spyOn(coordinationApi, 'getOrders').mockResolvedValue({
      ...MOCK_COORDINATION_DATA,
      serviceDate: testDate,
    });
    serverStateCache.set('catalog_customers', [
      { customerId: 'c-1', customerCode: 'DAV', customerName: 'Draxlmaier' },
    ]);
    serverStateCache.set(`meal_orders_DAV_${testDate}_MORNING`, {
      ...MOCK_COORDINATION_DATA,
      serviceDate: testDate,
    });

    render(
      <AuthProvider>
        <MemoryRouter initialEntries={['/meal-orders']}>
          <Routes>
            <Route path="/meal-orders" element={<MealOrdersPage />} />
          </Routes>
        </MemoryRouter>
      </AuthProvider>
    );

    expect(screen.queryByRole('status', { name: 'Đang tải nội dung' })).not.toBeInTheDocument();
    expect(screen.queryByText('Chưa có kế hoạch suất ăn')).not.toBeInTheDocument();
    expect(screen.getByText('Khô gà lá chanh')).toBeInTheDocument();
  });

  it('ChefDashboardPage: Render #1 synchronously mounts cached chef plans without skeleton flash', () => {
    localStorage.setItem('ipc_v3_mode', 'DEFAULT');
    const testDate = todayInBusinessTimezone();
    vi.spyOn(weeklyMenuApi, 'getCustomers').mockResolvedValue([
      { customerId: 'customer-1', customerCode: 'DAV', customerName: 'Draxlmaier' },
    ]);
    vi.spyOn(chefApi, 'getChefDashboardData').mockResolvedValue({
      ...MOCK_CHEF_DATA,
      serviceDate: testDate,
    });
    serverStateCache.set('catalog_customers', [
      { customerId: 'customer-1', customerCode: 'DAV', customerName: 'Draxlmaier' },
    ]);
    serverStateCache.set(`chef_customer-1_${testDate}_MORNING_1`, {
      ...MOCK_CHEF_DATA,
      serviceDate: testDate,
    });

    render(
      <AuthProvider>
        <MemoryRouter initialEntries={['/chef?view=plans']}>
          <Routes>
            <Route path="/chef" element={<ChefDashboardPage />} />
          </Routes>
        </MemoryRouter>
      </AuthProvider>
    );

    expect(screen.queryByRole('status', { name: 'Đang tải nội dung' })).not.toBeInTheDocument();
    expect(screen.queryByText('Chưa có kế hoạch sản xuất')).not.toBeInTheDocument();
    expect(screen.getByText('Khô gà lá chanh')).toBeInTheDocument();
  });

  it('PurchasingPage: Render #1 synchronously mounts cached POs and suppliers without skeleton flash', () => {
    localStorage.setItem('ipc_v3_mode', 'DEFAULT');
    const orderPage = { items: MOCK_PURCHASE_ORDERS, totalCount: MOCK_PURCHASE_ORDERS.length,
      pageNumber: 1, pageSize: 20, totalPages: 1, hasPrev: false, hasNext: false };
    vi.spyOn(purchasingApi, 'getPurchaseOrders').mockResolvedValue(orderPage);
    vi.spyOn(purchasingApi, 'getSuppliers').mockResolvedValue(MOCK_SUPPLIERS);
    serverStateCache.set('purchase_order_page_{"supplierId":"ALL","status":"ALL","pageNumber":1}', orderPage);
    serverStateCache.set('purchasing_suppliers', MOCK_SUPPLIERS);

    render(
      <AuthProvider>
        <MemoryRouter initialEntries={['/purchasing']}>
          <Routes>
            <Route path="/purchasing" element={<PurchasingPage />} />
          </Routes>
        </MemoryRouter>
      </AuthProvider>
    );

    expect(screen.queryByRole('status', { name: 'Đang tải nội dung' })).not.toBeInTheDocument();
    expect(screen.queryByText('Không tìm thấy đơn mua hàng')).not.toBeInTheDocument();
    expect(screen.getByText('PO-20260721-0858')).toBeInTheDocument();
  });

  it('AdminDataPage: Render #1 synchronously mounts cached ingredients without skeleton flash', () => {
    const scopeKey = JSON.stringify(['admin', 'ingredients', 'u-admin-1', 'ADMIN', 'MATERIAL_RECONCILIATION']);
    const cacheKey = JSON.stringify([scopeKey, '', 1, 25]);
    vi.spyOn(adminApi, 'getIngredients').mockResolvedValue({
      items: [{ ingredientId: 'ing-1', ingredientCode: 'NL-THIT', ingredientName: 'Thịt heo nạc', unitId: 'u-1', unitName: 'kg', warehouseId: 'wh-1', referencePrice: 80000, isActive: true }],
      totalCount: 1,
      pageNumber: 1,
      pageSize: 25,
      totalPages: 1,
      hasPrev: false,
      hasNext: false,
    });
    serverStateCache.set(cacheKey, {
      requestKey: cacheKey,
      items: [{ ingredientId: 'ing-1', ingredientCode: 'NL-THIT', ingredientName: 'Thịt heo nạc', unitId: 'u-1', unitName: 'kg', warehouseId: 'wh-1', referencePrice: 80000, isActive: true }],
      pageInfo: { totalCount: 1, pageNumber: 1, pageSize: 25, totalPages: 1, hasPrev: false, hasNext: false },
    });

    render(
      <AuthProvider>
        <MemoryRouter initialEntries={['/admin-data?view=ingredients']}>
          <Routes>
            <Route path="/admin-data" element={<AdminDataPage />} />
          </Routes>
        </MemoryRouter>
      </AuthProvider>
    );

    expect(screen.queryByRole('status', { name: 'Đang tải nội dung' })).not.toBeInTheDocument();
    expect(screen.queryByText('Chưa có danh mục nguyên liệu')).not.toBeInTheDocument();
    expect(screen.getByText('Thịt heo nạc')).toBeInTheDocument();
  });

  it('ApprovalPage: Render #1 synchronously mounts cached inbox items without skeleton flash', () => {
    localStorage.setItem('ipc_v3_mode', 'DEFAULT');
    const actor = JSON.parse(localStorage.getItem('ipc_v3_user')!);
    const page = { items: MOCK_APPROVALS, mode: 'DEFAULT', modeVersion: 1, targets: [], limit: 20, hasNext: false, nextCursor: null };
    vi.spyOn(approvalClient, 'apiClient').mockImplementation(async url => {
      if (url.startsWith('/operational-approvals/inbox')) return page as never;
      throw new Error(`Unexpected approval request: ${url}`);
    });
    const scope = JSON.stringify([actor.userId, actor.roleCode, actor.permissions, 'DEFAULT', 1]);
    serverStateCache.set(`operational-approvals:DEFAULT:${scope}:${JSON.stringify({ type: 'ALL', cursor: '', search: '', state: 'PENDING' })}`, page);

    render(
      <AuthProvider>
        <MemoryRouter initialEntries={['/approvals']}>
          <Routes>
            <Route path="/approvals" element={<ApprovalPage />} />
          </Routes>
        </MemoryRouter>
      </AuthProvider>
    );

    expect(screen.queryByRole('status', { name: 'Đang tải nội dung' })).not.toBeInTheDocument();
    expect(screen.queryByText('Hàng đợi phê duyệt đang trống')).not.toBeInTheDocument();
    expect(screen.getAllByText('MR-DAV-20260921-FULLDAY').length).toBeGreaterThanOrEqual(1);
  });

  it('Cold Start Guard: Displays loading skeleton and does NOT flash premature Empty State while parent catalog is bootstrapping', () => {
    // Both serverStateCache and workspaceSessionStore are completely empty.
    // Component is bootstrapping: must show loading skeleton and NOT flash empty state!
    vi.spyOn(mrxApi, 'getBatchPage').mockImplementation(() => new Promise(() => {}));
    render(
      <AuthProvider>
        <MemoryRouter initialEntries={['/warehouse?view=mrx-daily']}>
          <Routes>
            <Route path="/warehouse" element={<MrxDailyIssueWorkbench />} />
          </Routes>
        </MemoryRouter>
      </AuthProvider>
    );

    expect(screen.getByRole('status', { name: 'Đang tải nội dung' })).toBeInTheDocument();
    expect(screen.queryByText('Không có định lượng cho ngày đã chọn')).not.toBeInTheDocument();
  });

  it('L2 Cache Persistence: Rehydrates cached items from sessionStorage on fresh module initialization (evicting L1 memory)', () => {
    const testBatchId = 'batch-l2-test-refresh';
    const mockData = { batchId: testBatchId, status: 'COMPLETED' };
    const cacheKey = `mrx_recon_${testBatchId}_2026-09-21`;

    // Set item in serverStateCache (populates L1 Map + L2 sessionStorage)
    serverStateCache.set(cacheKey, mockData);
    expect(sessionStorage.getItem(`ipc_l2_cache:${cacheKey}`)).toBeTruthy();

    // Evict L1 memory and rehydrate strictly from L2 sessionStorage without splitting module singletons
    const internal = serverStateCache as unknown as {
      store: Map<string, unknown>;
      hydrateFromSession(): void;
    };
    internal.store.clear();
    expect(serverStateCache.get(cacheKey)).toBeNull();
    internal.hydrateFromSession();

    const cached = serverStateCache.get<typeof mockData>(cacheKey);
    expect(cached?.data).toEqual(mockData);
    expect(cached?.isStale).toBe(false);
  });

  it('E2: useWorkbenchQuery warm-cache transition synchronizes stateData and resolvedCacheKey so TTL expiry never reverts to previous cacheKey data', async () => {
    vi.useFakeTimers();
    try {
      const { useWorkbenchQuery } = await import('../hooks/useWorkbenchQuery');
      serverStateCache.set('mrx_test_a', { label: 'Data A' });
      serverStateCache.set('mrx_test_b', { label: 'Data B' });

      function Probe({ activeKey, tick }: { activeKey: string; tick: number }) {
        const query = useWorkbenchQuery({
          scopeKey: 'mrx_test',
          cacheKey: activeKey,
          queryFn: async () => ({ label: activeKey === 'mrx_test_a' ? 'Data A' : 'Data B' }),
        });
        return (
          <div>
            <span data-testid="probe-label">{query.data?.label ?? 'none'}</span>
            <span data-testid="probe-prev">{String(query.stateProps.isPreviousData)}</span>
            <span data-testid="probe-tick">{tick}</span>
          </div>
        );
      }

      const { rerender } = render(<Probe activeKey="mrx_test_a" tick={0} />);
      expect(screen.getByTestId('probe-label')).toHaveTextContent('Data A');

      // Switch to B (warm cache hit), then force B into stateData by advancing 61s and triggering B's fetch, or let B resolve
      vi.advanceTimersByTime(61_000);
      rerender(<Probe activeKey="mrx_test_b" tick={1} />);
      await vi.runAllTimersAsync();
      expect(screen.getByTestId('probe-label')).toHaveTextContent('Data B');

      // Refresh A in cache so A is warm (!isStale), then switch from B -> A
      serverStateCache.set('mrx_test_a', { label: 'Data A Fresh' });
      rerender(<Probe activeKey="mrx_test_a" tick={2} />);
      expect(screen.getByTestId('probe-label')).toHaveTextContent('Data A Fresh');
      expect(screen.getByTestId('probe-prev')).toHaveTextContent('false');

      // Advance past the 60s TTL while still on A and trigger an unrelated re-render (tick=3)
      vi.advanceTimersByTime(61_000);
      rerender(<Probe activeKey="mrx_test_a" tick={3} />);

      // Must still show Data A Fresh with isPreviousData=false, NOT revert to Data B!
      expect(screen.getByTestId('probe-label')).toHaveTextContent('Data A Fresh');
      expect(screen.getByTestId('probe-prev')).toHaveTextContent('false');
    } finally {
      vi.useRealTimers();
    }
  });

  it('G4: useWorkbenchQuery survives React.StrictMode double-mount without aborting the in-flight request', async () => {
    const React = await import('react');
    const { useWorkbenchQuery } = await import('../hooks/useWorkbenchQuery');
    let aborted = false;
    let callCount = 0;

    function StrictProbe() {
      const query = useWorkbenchQuery({
        scopeKey: 'mrx_strict_probe',
        cacheKey: 'mrx_strict_probe_1',
        queryFn: async (_scopeId, signal) => {
          callCount += 1;
          signal?.addEventListener('abort', () => {
            aborted = true;
          });
          await new Promise((r) => setTimeout(r, 15));
          return { status: 'OK_NO_ABORT' };
        },
      });
      return <div data-testid="strict-val">{query.data?.status ?? 'LOADING'}</div>;
    }

    render(
      <React.StrictMode>
        <StrictProbe />
      </React.StrictMode>
    );

    expect(await screen.findByText('OK_NO_ABORT')).toBeInTheDocument();
    expect(aborted).toBe(false);
    expect(callCount).toBe(1);
  });

  it('G8: AppShell keeps sidebar mounted while a suspending child route resolves and App mounts ReconciliationDashboardPage without a full-screen Suspense skeleton flash', async () => {
    const { AppShell } = await import('../components/workbench/AppShell');
    const { DirtyNavigationProvider } = await import('../components/workbench/DirtyNavigation');
    const { App } = await import('../App');

    let resolveSuspendingRoute!: () => void;
    let isResolved = false;
    const suspendingPromise = new Promise<void>((resolve) => {
      resolveSuspendingRoute = () => {
        isResolved = true;
        resolve();
      };
    });

    function SuspendingChildRoute() {
      if (!isResolved) {
        throw suspendingPromise;
      }
      return <div data-testid="resolved-child-route">Trạm đã tải xong</div>;
    }

    const { unmount } = render(
      <AuthProvider>
        <MemoryRouter initialEntries={['/']}>
          <DirtyNavigationProvider>
            <Routes>
              <Route element={<AppShell loadingFallback={<RouteWorkbenchLoadingFallback />} navigation={[{ path: '/', title: 'Tổng quan MRX' }]} homePath="/" />}>
                <Route path="/" element={<SuspendingChildRoute />} />
              </Route>
            </Routes>
          </DirtyNavigationProvider>
        </MemoryRouter>
      </AuthProvider>
    );

    // Sidebar MUST stay visible even while the child route inside <Outlet /> is suspended!
    expect(screen.getByRole('complementary', { name: 'Thanh điều hướng chính' })).toBeInTheDocument();

    resolveSuspendingRoute();
    expect(await screen.findByTestId('resolved-child-route')).toBeInTheDocument();
    unmount();

    // Now verify App mounts ReconciliationDashboardPage on / in MRX mode immediately after getOperationalMode resolves,
    // without flashing a full-screen 6-column WorkbenchSkeleton without sidebar
    localStorage.setItem('ipc_v3_token', 'admin-jwt-token');
    vi.spyOn(mrxApi, 'getOperationalSummary').mockResolvedValue({
      queueCounts: {}, queuePageNumber: 1, queuePageSize: 10, queueTotalCount: 0, queueTotalPages: 0,
      pendingSourceChangesCount: 1,
      awaitingWarehouseBatchesCount: 2,
      unresolvedVariancesCount: 0,
      completionReadyBatchesCount: 0,
      items: [],
      customerOptions: [],
    });
    vi.spyOn(mrxApi, 'getBatchPage').mockResolvedValue({
      items: [],
      totalCount: 0,
      pageNumber: 1,
      pageSize: 20,
      totalPages: 0,
      hasPrev: false,
      hasNext: false,
    });

    window.history.pushState({}, '', '/');
    render(<App />);

    // Wait for ProtectedRoute's getOperationalMode to finish and mount the MRX dashboard
    expect(await screen.findByRole('heading', { name: 'Bàn điều hành đối soát' })).toBeInTheDocument();
    expect(screen.getByRole('complementary', { name: 'Thanh điều hướng chính' })).toBeInTheDocument();
  });
});
