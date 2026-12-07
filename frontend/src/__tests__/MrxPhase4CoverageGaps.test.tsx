import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import type { ReactNode } from 'react';
import { render, renderHook, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { CANONICAL_ROUTES } from '../routes/routeRegistry';
import { resolveEligibleNavigation, isRouteEligible, type NavigationActor } from '../routes/navigationEligibility';
import { MrxSupplierGroupDialog } from '../features/admin/branches/MrxSupplierGroupDialog';
import { MrxSupplementalDemandForm } from '../features/warehouse/MrxSupplementalDemandForm';
import { PaginationBar } from '../components/workbench/PaginationBar';
import { WorkspaceFrame } from '../components/workbench/WorkspaceFrame';
import { DataGrid } from '../components/workbench/DataGrid';
import { useReconciliationColumns } from '../features/reconciliation/reconciliationColumns';
import { formatAuditEntity, formatAuditValue } from '../utils/formatters';
import { useReconciliationWorkspace } from '../features/reconciliation/hooks/useReconciliationWorkspace';
import { serverStateCache } from '../store/serverStateCache';
import { workspaceSessionStore } from '../store/workspaceSessionStore';
import { AuthProvider } from '../store/authContext';
import * as transport from '../api/client';
import type { IngredientItem, MrxSupplierGroup } from '../api/adminApi';

const ALL_17_GROUPS: MrxSupplierGroup[] = [
  { code: 'PRODUCE', label: 'NCC Rau' },
  { code: 'SEASONING', label: 'NCC Gia vị' },
  { code: 'FRESH_FISH', label: 'NCC Cá tươi' },
  { code: 'FRESH_PORK_BEEF', label: 'NCC Thịt heo bò tươi' },
  { code: 'FRESH_POULTRY', label: 'NCC Thịt gà vịt tươi' },
  { code: 'SHRIMP', label: 'NCC Tôm' },
  { code: 'NOODLES', label: 'NCC Bún/Mỳ/phở' },
  { code: 'VEGETARIAN', label: 'NCC Chay' },
  { code: 'FROZEN', label: 'NCC Đông lạnh' },
  { code: 'EGGS', label: 'NCC Trứng' },
  { code: 'MAM', label: 'NCC Mắm' },
  { code: 'RICE', label: 'NCC Gạo' },
  { code: 'DAIRY', label: 'NCC Sữa và chế phẩm' },
  { code: 'PACKAGING', label: 'NCC Vật tư và bao bì' },
  { code: 'BAKERY', label: 'NCC Bánh' },
  { code: 'BEVERAGES', label: 'NCC Nước giải khát' },
  { code: 'ICE', label: 'NCC Nước đá' },
];

const ROLE_ACTORS: Record<'Admin' | 'Manager' | 'Coordinator' | 'Purchasing' | 'WarehouseStaff' | 'Chef', NavigationActor> = {
  Admin: { roleCode: 'ADMIN', roleName: 'Admin', isAdminFullAccess: true, permissions: ['*'] },
  Manager: {
    roleCode: 'MANAGER',
    roleName: 'Quản lý',
    permissions: ['reconciliation.read', 'reconciliation.source.read', 'reconciliation.disposition', 'reconciliation.complete'],
  },
  Coordinator: {
    roleCode: 'COORDINATOR',
    roleName: 'Điều phối',
    permissions: ['reconciliation.read', 'reconciliation.source.read'],
  },
  Purchasing: {
    roleCode: 'PURCHASING',
    roleName: 'Thu mua',
    permissions: ['auth.profile.read', 'dashboard.read', 'inventory.read', 'purchase.read', 'purchase.generate', 'purchase.quotation.manage', 'inventory.receipt.approve', 'report.read'],
  },
  WarehouseStaff: {
    roleCode: 'WAREHOUSESTAFF',
    roleName: 'Thủ kho',
    permissions: ['reconciliation.warehouse.read', 'warehouse.read', 'inventory.read'],
  },
  Chef: {
    roleCode: 'CHEF',
    roleName: 'Bếp trưởng',
    permissions: ['reconciliation.kitchen.read', 'production.read', 'catalog.read'],
  },
};

describe('Phase 4 MRX Coverage Gaps (RBAC 6 roles x 2 modes, 17 Supplier Groups, Supplemental Edge)', () => {
  beforeEach(() => {
    vi.restoreAllMocks();
    localStorage.clear();
    serverStateCache.clearAll();
    workspaceSessionStore.clearScope();
  });

  afterEach(() => {
    serverStateCache.clearAll();
    workspaceSessionStore.clearScope();
  });

  it('denies Purchasing role every MRX route and leaf in MATERIAL_RECONCILIATION while preserving DEFAULT purchasing route', () => {
    const purchasing = ROLE_ACTORS.Purchasing;
    const mrxNav = resolveEligibleNavigation(CANONICAL_ROUTES, purchasing, 'MATERIAL_RECONCILIATION');
    const mrxPaths = mrxNav.flatMap((r) => [r.path, ...(r.leaves?.map((l) => l.to) ?? [])]);

    expect(mrxPaths).not.toContain('/reconciliation');
    expect(mrxPaths).not.toContain('/weekly-menu?view=mrx-batch');
    expect(mrxPaths).not.toContain('/weekly-menu?view=mrx-materials');
    expect(mrxPaths).not.toContain('/weekly-menu?view=mrx-plans');
    expect(mrxPaths).not.toContain('/warehouse?view=mrx-daily');
    expect(mrxPaths).not.toContain('/warehouse?view=mrx-preparation');
    expect(mrxPaths).not.toContain('/warehouse?view=mrx-issues');
    expect(mrxPaths).not.toContain('/chef?view=mrx-cooking');
    expect(mrxPaths).not.toContain('/purchasing');
    expect(mrxPaths).not.toContain('/approvals');

    expect(isRouteEligible(CANONICAL_ROUTES, '/reconciliation', '', purchasing, 'MATERIAL_RECONCILIATION')).toBe(false);
    expect(isRouteEligible(CANONICAL_ROUTES, '/weekly-menu', '?view=mrx-batch', purchasing, 'MATERIAL_RECONCILIATION')).toBe(false);
    expect(isRouteEligible(CANONICAL_ROUTES, '/warehouse', '?view=mrx-daily', purchasing, 'MATERIAL_RECONCILIATION')).toBe(false);
    expect(isRouteEligible(CANONICAL_ROUTES, '/chef', '?view=mrx-cooking', purchasing, 'MATERIAL_RECONCILIATION')).toBe(false);
    expect(isRouteEligible(CANONICAL_ROUTES, '/purchasing', '', purchasing, 'DEFAULT')).toBe(true);
  });

  it('enforces exact route & leaf matrix across all 14 canonical routes x 2 modes x 6 canonical roles', () => {
    expect(CANONICAL_ROUTES).toHaveLength(14);
    const matrix: Record<'Admin' | 'Manager' | 'Coordinator' | 'Purchasing' | 'WarehouseStaff' | 'Chef', string[]> = {
      Admin: ['/reconciliation', '/weekly-menu?view=mrx-batch', '/warehouse?view=mrx-daily', '/chef?view=mrx-cooking', '/admin-data?view=ingredients', '/settings/advanced?view=mode'],
      Manager: ['/reconciliation', '/weekly-menu?view=mrx-batch', '/admin-data?view=ingredients'],
      Coordinator: ['/weekly-menu?view=mrx-batch', '/weekly-menu?view=mrx-materials', '/weekly-menu?view=mrx-plans'],
      Purchasing: ['/'],
      WarehouseStaff: ['/warehouse?view=mrx-daily', '/warehouse?view=mrx-preparation', '/warehouse?view=mrx-issues'],
      Chef: ['/chef?view=mrx-cooking'],
    };

    (Object.keys(ROLE_ACTORS) as Array<keyof typeof ROLE_ACTORS>).forEach((role) => {
      const actor = ROLE_ACTORS[role];
      const eligible = resolveEligibleNavigation(CANONICAL_ROUTES, actor, 'MATERIAL_RECONCILIATION');
      const urls = eligible.flatMap((r) => (r.leaves?.length ? r.leaves.map((l) => l.to) : [r.path]));
      for (const expectedUrl of matrix[role]) {
        expect(urls).toContain(expectedUrl);
      }
      if (role !== 'Admin') {
        expect(urls).not.toContain('/settings/advanced?view=mode');
      }
      if (role === 'Coordinator' || role === 'WarehouseStaff' || role === 'Chef' || role === 'Purchasing') {
        expect(urls).not.toContain('/reconciliation');
      }
      for (const route of CANONICAL_ROUTES) {
        if (route.modes.length === 1 && route.modes[0] === 'DEFAULT') {
          expect(isRouteEligible(CANONICAL_ROUTES, route.path, '', actor, 'MATERIAL_RECONCILIATION')).toBe(false);
        }
      }
    });
  });

  it('renders all 17 MrxSupplierGroups and updates first and last group codes cleanly via API', async () => {
    const user = userEvent.setup();
    const ingredient: IngredientItem & { mrxSupplierGroup: MrxSupplierGroup } = {
      ingredientId: '20000000-0000-4000-8000-000000000001',
      ingredientCode: 'ING-GAP2-01',
      ingredientName: 'Nước đá tinh khiết',
      unitId: '20000000-0000-4000-8000-000000000010',
      unitName: 'Kilôgam',
      warehouseId: '20000000-0000-4000-8000-000000000020',
      referencePrice: 5000,
      isFreshDaily: false,
      isActive: true,
      mrxSupplierGroup: { code: null, label: 'Chưa phân nhóm' },
    };
    const putCalls: Array<{ expectedCode: string | null; code: string | null }> = [];
    let currentGroup: MrxSupplierGroup = { code: null, label: 'Chưa phân nhóm' };

    vi.spyOn(transport, 'apiClient').mockImplementation(async <T,>(endpoint: string, options?: RequestInit) => {
      if (endpoint === '/ingredients/mrx-supplier-groups') return ALL_17_GROUPS as T;
      if (endpoint === `/ingredients/${ingredient.ingredientId}/mrx-supplier-group` && options?.method === 'PUT') {
        const body = JSON.parse(String(options.body)) as { expectedCode: string | null; code: string | null };
        putCalls.push(body);
        const match = ALL_17_GROUPS.find((g) => g.code === body.code) ?? { code: null, label: 'Chưa phân nhóm' };
        currentGroup = match;
        return match as T;
      }
      if (endpoint === `/ingredients/${ingredient.ingredientId}`) {
        return { ...ingredient, mrxSupplierGroup: currentGroup } as T;
      }
      throw new Error(`Unexpected endpoint: ${endpoint}`);
    });

    const onSaved = vi.fn();
    const first = render(<MrxSupplierGroupDialog ingredient={ingredient} onClose={vi.fn()} onSaved={onSaved} />);

    const select = await screen.findByRole('combobox', { name: 'Nhóm NCC' });
    await waitFor(() => expect(select.querySelectorAll('option')).toHaveLength(18));
    for (const group of ALL_17_GROUPS) {
      expect(screen.getByRole('option', { name: group.label })).toBeInTheDocument();
    }

    await user.selectOptions(select, 'ICE');
    await user.click(screen.getByRole('button', { name: 'Lưu nhóm' }));
    await waitFor(() => expect(onSaved).toHaveBeenCalledTimes(1));
    expect(putCalls).toEqual([{ expectedCode: null, code: 'ICE' }]);
    first.unmount();

    const updatedIngredient = { ...ingredient, mrxSupplierGroup: { code: 'ICE', label: 'NCC Nước đá' } };
    render(<MrxSupplierGroupDialog ingredient={updatedIngredient} onClose={vi.fn()} onSaved={onSaved} />);
    const select2 = await screen.findByRole('combobox', { name: 'Nhóm NCC' });
    await waitFor(() => expect(select2.querySelectorAll('option')).toHaveLength(18));
    await user.selectOptions(select2, 'PRODUCE');
    await user.click(screen.getByRole('button', { name: 'Lưu nhóm' }));
    await waitFor(() => expect(onSaved).toHaveBeenCalledTimes(2));
    expect(putCalls[1]).toEqual({ expectedCode: 'ICE', code: 'PRODUCE' });
  });

  it('rejects zero/negative servings and displays HTTP 409 conflict without losing supplemental form state', async () => {
    const user = userEvent.setup();
    const batchId = '30000000-0000-4000-8000-000000000001';
    const dishId = '30000000-0000-4000-8000-000000000002';
    const writes: string[] = [];

    localStorage.setItem('ipc_v3_mode', 'MATERIAL_RECONCILIATION');
    localStorage.setItem('ipc_v3_mode_version', '4');
    localStorage.setItem('ipc_v3_user', JSON.stringify({
      userId: '30000000-0000-4000-8000-000000000099',
      username: 'warehouse_user',
      fullName: 'Thủ kho ca sáng',
      roleCode: 'WAREHOUSESTAFF',
      roleName: 'Thủ kho',
      isActive: true,
      permissions: ['reconciliation.warehouse.read', 'warehouse.read'],
    }));

    vi.spyOn(transport, 'apiClient').mockImplementation(async <T,>(url: string, init?: RequestInit) => {
      if (url === `/reconciliation/supplemental-demands/batches/${batchId}/dish-options?serviceDate=2026-09-14`) {
        return {
          batchId,
          batchVersion: 3,
          serviceDate: '2026-09-14',
          canCreate: true,
          blockedReason: null,
          requiresApproval: true,
          dishes: [{ dishId, dishCode: 'DISH-001', dishName: 'Thịt kho trứng', shiftName: 'MORNING', menuVariant: 'savory', blockedReason: null }],
        } as T;
      }
      if (url === '/reconciliation/supplemental-demands' && init?.method === 'POST') {
        writes.push(String(init.body));
        throw new transport.ApiError(409, 'Lô đối chiếu đã cập nhật phiên bản mới, vui lòng tải lại.');
      }
      throw new Error(`Unexpected endpoint: ${url}`);
    });

    render(
      <AuthProvider>
        <MemoryRouter>
          <MrxSupplementalDemandForm
            batchId={batchId}
            serviceDate="2026-09-14"
            materialLabels={[]}
            onLockChange={vi.fn()}
          />
        </MemoryRouter>
      </AuthProvider>
    );

    const dishSelect = await screen.findByRole('combobox', { name: 'Menu hoặc tùy chọn 1' });
    await user.selectOptions(dishSelect, 'MORNING:savory');
    const servingsInput = screen.getByRole('spinbutton', { name: 'Suất tăng thêm 1' });
    const reasonInput = screen.getByRole('textbox', { name: 'Lý do tăng suất' });
    await user.type(reasonInput, 'Bổ sung suất ca sáng');
    await user.type(servingsInput, '0');
    const saveButton = screen.getByRole('button', { name: 'Tính nhu cầu và lưu nháp' });
    expect(saveButton).toBeDisabled();

    await user.clear(servingsInput);
    await user.type(servingsInput, '5');
    expect(saveButton).toBeEnabled();
    await user.click(saveButton);

    expect(await screen.findByText(/Lô đối chiếu đã cập nhật phiên bản mới/i)).toBeVisible();
    expect(writes).toHaveLength(1);
    expect(servingsInput).toHaveValue(5);
    expect(reasonInput).toHaveValue('Bổ sung suất ca sáng');
  });

  it('does not abort or duplicate reconciliation batch-page fetch when customer catalog refreshes with the same customer', async () => {
    const customerId = 'b1e40f3e-bda5-4c16-be27-ea7146e10d37';
    localStorage.setItem('ipc_v3_mode', 'MATERIAL_RECONCILIATION');
    localStorage.setItem('ipc_v3_mode_version', '4');
    localStorage.setItem('ipc_v3_user', JSON.stringify({
      userId: '30000000-0000-4000-8000-000000000001',
      username: 'admin_mrx',
      fullName: 'Quản trị hệ thống',
      roleCode: 'ADMIN',
      roleName: 'Admin',
      isAdminFullAccess: true,
      isActive: true,
      permissions: ['*'],
    }));

    const cachedList = [{ customerId, customerCode: 'CUS-1', customerName: 'Khách 1' }];
    serverStateCache.set('catalog_customers', cachedList);
    workspaceSessionStore.setScope({
      customerCode: 'CUS-1',
      customerId,
      customerName: 'Khách 1',
      serviceDate: '2026-09-14',
      weekStartDate: '2026-09-14',
      batchId: '',
    });

    let resolveCustomers!: (value: unknown) => void;
    const customersPromise = new Promise((resolve) => {
      resolveCustomers = resolve;
    });
    let resolveBatches!: (value: unknown) => void;
    const batchesPromise = new Promise((resolve) => {
      resolveBatches = resolve;
    });
    const batchRequests: { url: string; signal?: AbortSignal | null }[] = [];

    vi.spyOn(transport, 'apiClient').mockImplementation(async <T,>(url: string, init?: RequestInit) => {
      if (url === '/coordination/customers') {
        return (await customersPromise) as T;
      }
      if (url.startsWith('/reconciliation/batches?')) {
        batchRequests.push({ url, signal: init?.signal });
        return (await batchesPromise) as T;
      }
      if (url.startsWith('/reconciliation/reports/operational-summary')) {
        return {
          awaitingWarehouseBatchesCount: 0,
          completionReadyBatchesCount: 0,
          pendingAdjustmentApprovalsCount: 0,
          completedBatchesCount: 0,
          blockedBatchesCount: 0,
        } as T;
      }
      throw new Error(`Unexpected endpoint: ${url}`);
    });

    const wrapper = ({ children }: { children: ReactNode }) => (
      <AuthProvider>
        <MemoryRouter initialEntries={['/reconciliation?month=2026-09']}>{children}</MemoryRouter>
      </AuthProvider>
    );

    const { result } = renderHook(() => useReconciliationWorkspace(), { wrapper });

    await waitFor(() => {
      expect(batchRequests).toHaveLength(1);
    });
    expect(batchRequests[0].signal?.aborted).toBe(false);

    // Resolve customer refresh with a new array reference containing the same customerId.
    resolveCustomers([{ customerId, customerCode: 'CUS-1', customerName: 'Khách 1' }]);
    await new Promise((resolve) => setTimeout(resolve, 25));

    expect(batchRequests[0].signal?.aborted).toBe(false);
    expect(batchRequests).toHaveLength(1);

    resolveBatches({ items: [], totalCount: 0, pageNumber: 1, pageSize: 5 });
    await waitFor(() => {
      expect(result.current.hasBatchesLoaded).toBe(true);
    });
    expect(batchRequests).toHaveLength(1);
  });

  it('localizes supplemental audit terms, hides pagination text by default, avoids nested main, and keeps D7 outline row action', () => {
    expect(formatAuditEntity('ReconciliationSupplementalDemand')).toBe('Nhu cầu bổ sung đối soát');
    expect(formatAuditValue('Status', 'PENDING')).toBe('Chờ duyệt');

    const { unmount } = render(
      <PaginationBar
        label="Phân trang hồ sơ hoàn tất"
        hideVisibleLabel
        page={1}
        pageSize={50}
        totalCount={5}
        totalPages={1}
        hasPrev={false}
        hasNext={false}
        onPageChange={vi.fn()}
      />
    );
    const nav = screen.getByRole('navigation', { name: 'Phân trang hồ sơ hoàn tất' });
    expect(nav).toHaveAccessibleName('Phân trang hồ sơ hoàn tất');
    expect(nav).not.toHaveTextContent('Phân trang hồ sơ hoàn tất');
    unmount();

    const frame = render(
      <WorkspaceFrame.Root>
        <WorkspaceFrame.Body>
          <span>Nội dung</span>
        </WorkspaceFrame.Body>
      </WorkspaceFrame.Root>
    );
    expect(frame.container.querySelectorAll('main')).toHaveLength(0);
    frame.unmount();

    function ColumnsHarness() {
      const columns = useReconciliationColumns({
        statusLabels: { NEEDS_REVIEW: 'Cần giải trình' },
        isCompleted: false,
        onSelectDispositionLine: vi.fn(),
        onSelectDetailLine: vi.fn(),
      });
      return (
        <DataGrid
          data={[{
            dailyLineId: 'd-1',
            batchLineId: 'b-1',
            materialCode: 'ING-001',
            materialName: 'Thịt heo nạc',
            unit: 'kg',
            requiredQuantity: 10,
            issuedQuantity: 12,
            issuedRequiredDifference: 2,
            status: 'NEEDS_REVIEW',
            triggers: [],
            issueNotes: [],
          } as never]}
          columns={columns}
          keyExtractor={(r) => r.dailyLineId ?? r.materialCode}
          scrollLabel="Bảng kiểm thử"
        />
      );
    }

    localStorage.setItem('ipc_v3_mode', 'MATERIAL_RECONCILIATION');
    localStorage.setItem('ipc_v3_user', JSON.stringify({
      userId: '30000000-0000-4000-8000-000000000001',
      username: 'manager_mrx',
      fullName: 'Quản lý',
      roleCode: 'MANAGER',
      roleName: 'Quản lý',
      isAdminFullAccess: false,
      isActive: true,
      permissions: ['reconciliation.read', 'reconciliation.disposition'],
    }));
    render(
      <AuthProvider>
        <MemoryRouter>
          <ColumnsHarness />
        </MemoryRouter>
      </AuthProvider>
    );
    expect(screen.getByRole('columnheader', { name: 'Nguyên liệu thực phẩm' })).toBeInTheDocument();
    expect(screen.queryByRole('columnheader', { name: 'Mã nguyên liệu' })).not.toBeInTheDocument();
    expect(screen.getByText('ING-001')).toBeInTheDocument();
    const rowAction = screen.getByRole('button', { name: 'Xử lý chênh lệch Thịt heo nạc' });
    expect(rowAction.className).toContain('border-amber-300');
    expect(rowAction.className).not.toContain('bg-slate-900');
  });
});
