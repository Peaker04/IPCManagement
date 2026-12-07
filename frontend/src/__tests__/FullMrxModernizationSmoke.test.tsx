import { describe, it, expect, vi, beforeEach } from 'vitest';
import { render, screen, within } from '@testing-library/react';
import { MemoryRouter, Routes, Route } from 'react-router-dom';

import { AuthProvider } from '../store/authContext';
import { MrxBatchWorkbench } from '../features/weekly-menu/MrxBatchWorkbench';
import { ReconciliationReportTables } from '../features/reconciliation/ReconciliationReportTables';
import { ReconciliationPage } from '../features/reconciliation/ReconciliationPage';
import { clearAllServerCache } from '../store/serverStateCache';
import userEvent from '@testing-library/user-event';
import * as apiTransport from '../api/client';
import { mrxApi, type MrxMaterialInspectionPage } from '../api/mrxApi';
import { adminApi } from '../api/adminApi';
import { MrxQuantityInspectionPage } from '../features/weekly-menu/MrxQuantityInspectionPage';
import { weeklyMenuApi } from '../api/weeklyMenuApi';
import { systemApi } from '../api/systemApi';
import { bomApi } from '../api/bomApi';
import { buildUserInfoDto } from '../test/mrxFixtureFactories';

describe('Full MRX Modernization & Anti-Slop Suite (Zero-Skeleton, Truthful Stepper, Actionable Empty Canvas)', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    localStorage.clear();
    clearAllServerCache();

    localStorage.setItem('ipc_v3_mode', 'MATERIAL_RECONCILIATION');
    localStorage.setItem(
      'ipc_v3_user',
      JSON.stringify(
        buildUserInfoDto('COORDINATOR', {
          userId: 'u-coordinator',
          username: 'coord',
          roleName: 'Điều phối',
        })
      )
    );

    vi.spyOn(systemApi, 'getOperationalMode').mockResolvedValue({
      mode: 'MATERIAL_RECONCILIATION',
      label: 'Đối chiếu nguyên liệu',
      version: 1,
      updatedAt: '2026-10-25T00:00:00Z',
      reasonRequired: false,
      capabilities: { navigation: [], pageTabs: {} },
    });

    vi.spyOn(weeklyMenuApi, 'getCustomers').mockResolvedValue([
      { customerId: 'c-anv', customerCode: 'ANV', customerName: 'AMANN' },
      { customerId: 'c-dav', customerCode: 'DAV', customerName: 'Draxlmaier' },
    ]);
    vi.spyOn(bomApi, 'getMrxWeeklyCoverage').mockImplementation(async (customerId, weekStartDate, menuVersionId) =>
      ({ customerId, weekStartDate, menuVersionId, priceTierAmount: 25000, missingDishes: [] }));

    vi.spyOn(mrxApi, 'getDraftSources').mockResolvedValue([
      {
        menuVersionId: 'mv-w42',
        menuLabel: 'Thực đơn tuần 42 (19/10/2026)',
        importBatchLabel: 'Lô nhập 01',
        quantityImportBatchId: 'qib-1',
      },
    ]);
  });

  it('keeps quantity review focused on materials without repeating the source menu or borrowing a recipe rate', async () => {
    const material = { dishBomId: 'bom-1', ingredientId: 'i-1', ingredientCode: 'ING-1', ingredientName: 'Đậu phụ',
      grossQuantityPerServing: 0.002586, sourceUnitId: 'kg', sourceUnitName: 'kg', requiredQuantity: 2.586,
      canonicalUnitId: 'kg', canonicalUnitName: 'kg' };
    const inspection: MrxMaterialInspectionPage = {
      menuVersionId: 'mv-w42', contentFingerprint: 'fingerprint', fingerprintFormatVersion: 3, diagnostics: [],
      page: { items: [
        { ingredientId: 'i-1', ingredientCode: 'ING-1', ingredientName: 'Đậu phụ', canonicalUnitId: 'kg', canonicalUnitName: 'kg', requiredQuantity: 7.586,
          contributions: [
            { serviceDate: '2026-10-19', shift: 'MORNING', quantityPlanLineId: 'line-1', dishId: 'dish-1', dishName: 'Đậu chay xào', dishSlot: 'main', finalServings: 1000, material },
            { serviceDate: '2026-10-19', shift: 'MORNING', quantityPlanLineId: 'line-1', dishId: 'dish-2', dishName: 'Canh đậu', dishSlot: 'vegetarian-soup', finalServings: 1000,
              material: { ...material, dishBomId: 'bom-2', grossQuantityPerServing: 5, sourceUnitId: 'g', sourceUnitName: 'g', requiredQuantity: 5 } },
          ] },
        { ingredientId: 'i-2', ingredientCode: 'ING-2', ingredientName: 'Gia vị', canonicalUnitId: 'kg', canonicalUnitName: '', requiredQuantity: 0.000123,
          contributions: [{ serviceDate: '2026-10-19', shift: 'MORNING', quantityPlanLineId: 'line-1', dishId: 'dish-1', dishName: 'Đậu chay xào', dishSlot: 'main', finalServings: 1,
            material: { ...material, dishBomId: 'bom-3', ingredientId: 'i-2', ingredientCode: 'ING-2', ingredientName: 'Gia vị', grossQuantityPerServing: 0.0000004, sourceUnitId: 'g', sourceUnitName: 'g', requiredQuantity: 0.000123, canonicalUnitName: '' } }] },
      ], totalCount: 2, pageNumber: 1, pageSize: 50, totalPages: 1, hasPrev: false, hasNext: false },
    };
    const transport = vi.spyOn(apiTransport, 'apiClient').mockImplementation(async path => {
      if (path.startsWith('/reconciliation/weekly-menu?')) return { customerId: 'c-anv', weekStartDate: '2026-10-19', menuVersionId: 'mv-w42', menuVersionStatus: 'PUBLISHED', menuVersionNo: 1, warnings: [] };
      if (path.startsWith('/reconciliation/batches/quantity-import/materials?')) return inspection;
      throw new Error(`Unexpected inspection request ${path}`);
    });
    render(<MemoryRouter initialEntries={['/weekly-menu?view=mrx-materials&customerId=c-anv&weekStartDate=2026-10-19']}><MrxQuantityInspectionPage view="materials" /></MemoryRouter>);
    const aggregate = await screen.findByRole('row', { name: /Đậu phụ/ });
    expect(screen.queryByRole('tab')).not.toBeInTheDocument();
    expect(within(aggregate).queryByText('0,002586 kg', { exact: true })).not.toBeInTheDocument();
    expect(within(aggregate).getByText('7,586', { exact: true })).toBeVisible();
    await userEvent.click(aggregate);
    expect(screen.getByText('0,002586 kg', { exact: true })).toBeVisible();
    expect(screen.getByText('5 g', { exact: true })).toBeVisible();
    const missingUnit = screen.getByRole('row', { name: /Gia vị/ });
    expect(within(missingUnit).getByText('Chưa rõ đơn vị', { exact: true })).toBeVisible();
    await userEvent.click(missingUnit);
    expect(screen.getByText('0,0000004 g', { exact: true })).toBeVisible();
    expect(screen.getByText('0,000123 Chưa rõ đơn vị', { exact: true })).toBeVisible();
    transport.mockRestore();
  });

  it('formats Kilogram as kg and clears stale header and pagination when switching to an empty customer', async () => {
    const material = { dishBomId: 'bom-k1', ingredientId: 'i-1', ingredientCode: 'ING-1', ingredientName: 'Ba chỉ lóc sườn',
      grossQuantityPerServing: 0.015, sourceUnitId: 'u-kg', sourceUnitName: 'Kilogram', requiredQuantity: 0.18,
      canonicalUnitId: 'u-kg', canonicalUnitName: 'Kilogram' };
    const inspection: MrxMaterialInspectionPage = {
      menuVersionId: 'mv-w47', contentFingerprint: 'fp-47', fingerprintFormatVersion: 3, diagnostics: [],
      page: { items: [
        { ingredientId: 'i-1', ingredientCode: 'ING-1', ingredientName: 'Ba chỉ lóc sườn', canonicalUnitId: 'u-kg', canonicalUnitName: 'Kilogram', requiredQuantity: 0.18,
          contributions: [{ serviceDate: '2026-11-23', shift: 'MORNING', quantityPlanLineId: 'l-1', dishId: 'd-1', dishName: 'Thịt kho', dishSlot: 'main', finalServings: 12, material }] },
      ], totalCount: 70, pageNumber: 1, pageSize: 50, totalPages: 2, hasPrev: false, hasNext: true },
    };
    const transport = vi.spyOn(apiTransport, 'apiClient').mockImplementation(async path => {
      if (path.startsWith('/reconciliation/weekly-menu?') && path.includes('customerId=c-anv')) {
        return { customerId: 'c-anv', weekStartDate: '2026-11-23', menuVersionId: 'mv-w47', menuVersionStatus: 'PUBLISHED', menuVersionNo: 4, warnings: [] };
      }
      if (path.startsWith('/reconciliation/weekly-menu?') && path.includes('customerId=c-dav')) {
        throw new apiTransport.ApiError(404, 'Not found');
      }
      if (path.startsWith('/reconciliation/batches/quantity-import/materials?')) return inspection;
      throw new Error(`Unexpected request ${path}`);
    });
    render(
      <MemoryRouter initialEntries={['/weekly-menu?view=mrx-materials&customerId=c-anv&weekStartDate=2026-11-23']}>
        <Routes>
          <Route path="/weekly-menu" element={<MrxQuantityInspectionPage view="materials" />} />
        </Routes>
      </MemoryRouter>
    );
    const row = await screen.findByRole('row', { name: /Ba chỉ lóc sườn/ });
    expect(within(row).getByText('kg', { exact: true })).toBeVisible();
    expect(within(row).queryByText('Kilogram')).not.toBeInTheDocument();
    await userEvent.click(row);
    expect(screen.getByText('0,015 kg', { exact: true })).toBeVisible();
    expect(screen.getByText('0,18 kg', { exact: true })).toBeVisible();
    expect(screen.getByLabelText('Nguồn định lượng')).toHaveTextContent('v4');
    await userEvent.selectOptions(screen.getByRole('combobox', { name: 'Chọn khách hàng MRX' }), 'c-dav');
    expect(await screen.findByRole('heading', { name: 'Chưa có nguồn thực đơn cho tuần này' })).toBeVisible();
    expect(screen.getByLabelText('Nguồn định lượng')).not.toHaveTextContent('v4');
    expect(screen.queryByText(/70 kết quả/)).not.toBeInTheDocument();
    transport.mockRestore();
  });

  // 1. Kiểm tra SWR Cache: Lần 1 tải về, Lần 2 (khi quay lại từ trang khác) nạp 0ms từ RAM, không chớp Skeleton
  it('Task 1: SWR memory cache serves data in 0ms on revisit without re-rendering skeleton', async () => {
    let apiCalls = 0;
    vi.spyOn(mrxApi, 'getWeeklySource').mockImplementation(async () => {
      apiCalls++;
      await new Promise((resolve) => setTimeout(resolve, 50));
      return {
        customerId: 'c-dav',
        customerCode: 'DAV',
        customerName: 'Draxlmaier',
        weekStartDate: '2026-10-19',
        weekEndDate: '2026-10-25',
        menuVersionId: 'mv-w42',
        menuVersionNo: 3,
        menuVersionStatus: 'PUBLISHED',
        warnings: [],
        validation: { isValid: true, hasCriticalErrors: false, errorCount: 0, warningCount: 0, issues: [] },
      };
    });

    vi.spyOn(mrxApi, 'getBatchPage').mockResolvedValue({
      items: [],
      totalCount: 0,
      pageNumber: 1,
      pageSize: 1,
      totalPages: 0,
      hasPrev: false,
      hasNext: false,
    });
    vi.spyOn(mrxApi, 'getEditScope').mockResolvedValue({
      batchId: null,
      batchStatus: null,
      batchVersion: null,
      menuVersionId: 'mv-w42',
      days: [],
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

    // First visit: loads from network
    const { unmount } = render(
      <AuthProvider>
        <MemoryRouter initialEntries={['/weekly-menu?view=mrx-batch&customerId=c-dav&weekStartDate=2026-10-19']}>
          <Routes>
            <Route path="/weekly-menu" element={<MrxBatchWorkbench />} />
          </Routes>
        </MemoryRouter>
      </AuthProvider>
    );

    expect(await screen.findByText('v3')).toBeInTheDocument();
    expect(apiCalls).toBe(1);

    // Unmount (user navigates away to another route)
    unmount();

    // Revisit same route: Cache hit -> 0ms instant display, no initial skeleton!
    render(
      <AuthProvider>
        <MemoryRouter initialEntries={['/weekly-menu?view=mrx-batch&customerId=c-dav&weekStartDate=2026-10-19']}>
          <Routes>
            <Route path="/weekly-menu" element={<MrxBatchWorkbench />} />
          </Routes>
        </MemoryRouter>
      </AuthProvider>
    );

    // Instant cache hit: already rendered immediately in DOM!
    expect(screen.getByText('Phiên bản nguồn:')).toBeInTheDocument();
    expect(screen.getByText('v3')).toBeInTheDocument();
  });

  // 2. Tiêu diệt AI Slop: Khi chưa có menu, Nút Primary là "Nhập thực đơn Excel", KHÔNG CÓ dead-click "Kiểm tra định lượng"
  it('Task 2: Sets "Nhập thực đơn Excel" as Primary CTA when menu is absent, eliminating dead clicks', async () => {
    vi.spyOn(mrxApi, 'getWeeklySource').mockRejectedValue({
      status: 404,
      message: 'Not found',
    });

    render(
      <AuthProvider>
        <MemoryRouter initialEntries={['/weekly-menu?view=mrx-batch&customerId=c-anv&weekStartDate=2026-10-26']}>
          <Routes>
            <Route path="/weekly-menu" element={<MrxBatchWorkbench />} />
          </Routes>
        </MemoryRouter>
      </AuthProvider>
    );

    // Must show empty state cleanly without red crash alert
    expect(await screen.findByText('Chưa có nguồn thực đơn đã phát hành')).toBeInTheDocument();

    // The primary action button (black bg-slate-900) MUST be "Nhập thực đơn Excel", NOT "Kiểm tra định lượng"
    const primaryBtn = screen.getByRole('button', { name: 'Nhập thực đơn Excel' });
    expect(primaryBtn).toBeInTheDocument();
    expect(primaryBtn.className).toContain('bg-slate-900');

    // "Kiểm tra định lượng" is NOT rendered as primary dead-click
    expect(screen.queryByRole('button', { name: 'Kiểm tra định lượng' })).not.toBeInTheDocument();
  });

  // 3. Khóa cứng quy tắc: Empty Canvas tinh gọn, XÓA BỎ hoàn toàn các khối ngày cũ gây nhiễu thông tin
  it('Task 3: Clean Empty Canvas does NOT render noisy historical weeks and shows clean CTA', async () => {
    vi.spyOn(mrxApi, 'getWeeklySource').mockRejectedValue({
      status: 404,
      message: 'Not found',
    });

    render(
      <AuthProvider>
        <MemoryRouter initialEntries={['/weekly-menu?view=mrx-batch&customerId=c-anv&weekStartDate=2026-10-26']}>
          <Routes>
            <Route path="/weekly-menu" element={<MrxBatchWorkbench />} />
          </Routes>
        </MemoryRouter>
      </AuthProvider>
    );

    // Empty state is rendered cleanly
    expect(await screen.findByText('Chưa có nguồn thực đơn đã phát hành')).toBeInTheDocument();

    // NO noisy historical draftSources box
    expect(screen.queryByText(/Các tuần thực đơn đã sẵn sàng để lập lô/)).not.toBeInTheDocument();
  });

  // 4. Stepper Vòng đời Thật: Khi chưa có lô, Stepper hiển thị "Chưa khởi tạo lô đối soát"
  it('Task 4: Renders truthful neutral state "Chưa khởi tạo lô đối soát" when no batch exists', async () => {
    vi.spyOn(mrxApi, 'getWeeklySource').mockResolvedValue(null);
    vi.spyOn(mrxApi, 'getBatchPage').mockResolvedValue({ items: [], totalCount: 0, pageNumber: 1, pageSize: 1, totalPages: 0, hasPrev: false, hasNext: false });

    render(
      <AuthProvider>
        <MemoryRouter initialEntries={['/weekly-menu?view=mrx-batch']}>
          <Routes>
            <Route path="/weekly-menu" element={<MrxBatchWorkbench />} />
          </Routes>
        </MemoryRouter>
      </AuthProvider>
    );

    // Truthful lifecycle state
    expect(await screen.findByText('Chưa khởi tạo lô đối soát')).toBeInTheDocument();
  });

  // 5. Triệt tiêu vòng lặp tải vô tận: Khi chưa có batchId, ReconciliationReportTables lập tức hiển thị Empty State
  it('Task 5: Report tables with empty batchId display actionable empty state immediately without infinite loading loop', () => {
    const { rerender } = render(
      <ReconciliationReportTables
        activeTab="variances"
        batchId=""
        isReportLoading={false}
        variancesReport={null}
        transactionsReport={null}
        transactionPage={1}
        onTransactionPageChange={vi.fn()}
        auditReport={null}
      />
    );

    expect(screen.getByText('Chưa chọn lô đối soát')).toBeInTheDocument();
    expect(screen.getByText(/sổ theo dõi chênh lệch/)).toBeInTheDocument();
    expect(screen.queryByText(/Đang tải số liệu báo cáo đối soát/)).not.toBeInTheDocument();

    // Transactions view
    rerender(
      <ReconciliationReportTables
        activeTab="transactions"
        batchId=""
        isReportLoading={false}
        variancesReport={null}
        transactionsReport={null}
        transactionPage={1}
        onTransactionPageChange={vi.fn()}
        auditReport={null}
      />
    );
    expect(screen.getByText(/lịch sử giao dịch kho/)).toBeInTheDocument();
    expect(screen.queryByText(/Đang tải số liệu báo cáo đối soát/)).not.toBeInTheDocument();

    // Audit view
    rerender(
      <ReconciliationReportTables
        activeTab="audit"
        batchId=""
        isReportLoading={false}
        variancesReport={null}
        transactionsReport={null}
        transactionPage={1}
        onTransactionPageChange={vi.fn()}
        auditReport={null}
      />
    );
    expect(screen.getByText(/nhật ký kiểm toán/)).toBeInTheDocument();
    expect(screen.queryByText(/Đang tải số liệu báo cáo đối soát/)).not.toBeInTheDocument();
  });

  // 6. ReconciliationPage Header: Khi không có lô, dropdown hiển thị (Chưa có lô đối soát) và không rớt dòng
  it('Task 6: ReconciliationPage renders "(Chưa có lô đối soát)" placeholder when batch list is empty', async () => {
    vi.spyOn(mrxApi, 'getBatchPage').mockResolvedValue({
      items: [],
      totalCount: 0,
      pageNumber: 1,
      pageSize: 20,
      totalPages: 0,
      hasPrev: false,
      hasNext: false,
    });

    render(
      <AuthProvider>
        <MemoryRouter initialEntries={['/reconciliation?customerId=c-anv']}>
          <Routes>
            <Route path="/reconciliation" element={<ReconciliationPage />} />
          </Routes>
        </MemoryRouter>
      </AuthProvider>
    );

    expect(await screen.findByRole('heading', { name: /Chưa có lô đối soát cho tháng/ })).toBeVisible();
    expect(screen.getByRole('combobox', { name: 'Tháng đối soát' })).toBeEnabled();
    expect(screen.getByRole('combobox', { name: 'Chọn lô đối soát' })).toBeDisabled();
  });

  // 7. Tab view=completed: Tự động ẩn Stepper tiến trình và thanh đếm số râu ria của lô đang chạy
  it('Task 7: view=completed hides lifecycle stepper and active batch queue cards', async () => {
    vi.spyOn(mrxApi, 'getCompletedRegister').mockResolvedValue({
      rows: [],
      totalCount: 0,
    });

    render(
      <AuthProvider>
        <MemoryRouter initialEntries={['/reconciliation?view=completed']}>
          <Routes>
            <Route path="/reconciliation" element={<ReconciliationPage />} />
          </Routes>
        </MemoryRouter>
      </AuthProvider>
    );

    expect(await screen.findByRole('combobox', { name: 'Kỳ thời gian' })).toHaveValue('ALL');
    expect(screen.getByRole('combobox', { name: 'Khách hàng hồ sơ hoàn tất' })).toBeVisible();

    // Hides active batch lifecycle stepper
    expect(screen.queryByText('Đang xuất ca')).not.toBeInTheDocument();
    expect(screen.queryByText('Đóng băng')).not.toBeInTheDocument();
  });
});
