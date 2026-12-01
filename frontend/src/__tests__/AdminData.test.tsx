import { beforeEach, afterEach, describe, expect, it, vi } from 'vitest';
import { render, screen, fireEvent, act, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, Route, Routes, createMemoryRouter, RouterProvider } from 'react-router-dom';
import { AdminDataPage } from '../features/admin/AdminDataPage';
import { AuthProvider } from '../store/authContext';
import { adminApi, type PagedQueryParams, type PagedResult, type IngredientItem, type DishItem } from '../api/adminApi';
import * as transport from '../api/client';

function renderPage(initialEntry = '/admin-data') {
  return render(
    <AuthProvider>
      <MemoryRouter initialEntries={[initialEntry]}>
        <Routes>
          <Route path="/admin-data" element={<AdminDataPage />} />
        </Routes>
      </MemoryRouter>
    </AuthProvider>
  );
}

describe('AdminDataPage — Conformance & Behavioral Audit', () => {
  const mockIngredientsPage1: PagedResult<IngredientItem> = {
    items: [
      {
        ingredientId: '00000000-0000-0000-0000-000000000001',
        ingredientCode: 'NL-GAO',
        ingredientName: 'Gạo tẻ ST25',
        unitId: '00000000-0000-0000-0000-000000000010',
        unitName: 'kg',
        warehouseId: '00000000-0000-0000-0000-000000000100',
        warehouseName: 'Kho Lương Thực',
        referencePrice: 28000,
        isFreshDaily: false,
        isActive: true,
      },
    ],
    totalCount: 30,
    pageNumber: 1,
    pageSize: 25,
    totalPages: 2,
    hasPrev: false,
    hasNext: true,
  };

  const mockIngredientsPage2: PagedResult<IngredientItem> = {
    items: [
      {
        ingredientId: '00000000-0000-0000-0000-000000000002',
        ingredientCode: 'NL-THIT',
        ingredientName: 'Thịt heo nạc dăm',
        unitId: '00000000-0000-0000-0000-000000000010',
        unitName: 'kg',
        warehouseId: '00000000-0000-0000-0000-000000000100',
        warehouseName: 'Kho Lạnh',
        referencePrice: 110000,
        isFreshDaily: true,
        isActive: true,
      },
    ],
    totalCount: 30,
    pageNumber: 2,
    pageSize: 25,
    totalPages: 2,
    hasPrev: true,
    hasNext: false,
  };

  const mockDishesPage: PagedResult<DishItem> = {
    items: [
      {
        dishId: '00000000-0000-0000-0000-000000000003',
        dishCode: 'M-THIT-KHO',
        dishName: 'Thịt kho tàu nước dừa',
        dishType: 'Món chính',
        dishGroup: 'Món mặn',
        isActive: true,
      },
    ],
    totalCount: 1,
    pageNumber: 1,
    pageSize: 25,
    totalPages: 1,
    hasPrev: false,
    hasNext: false,
  };

  const ingredientResponse = vi.fn<(params?: PagedQueryParams, signal?: AbortSignal) => Promise<PagedResult<IngredientItem>>>();
  const dishResponse = vi.fn<(params?: PagedQueryParams, signal?: AbortSignal) => Promise<PagedResult<DishItem>>>();
  let unexpected: string[];
  beforeEach(() => {
    vi.restoreAllMocks();
    ingredientResponse.mockReset().mockResolvedValue(mockIngredientsPage1);
    dishResponse.mockReset().mockResolvedValue(mockDishesPage);
    unexpected = [];
    vi.spyOn(transport, 'apiClient').mockImplementation(async <T,>(endpoint: string, options?: RequestInit): Promise<T> => {
      if (endpoint === '/system-operation-mode') return {
        mode: 'DEFAULT', label: 'Mặc định', version: 1, updatedAt: '2026-11-05T00:00:00Z', reasonRequired: false,
        capabilities: { navigation: [], pageTabs: {} },
      } as T;
      if (endpoint === '/Dishes/bom-price-tiers') return [25000, 30000, 34000] as T;
      if (endpoint === '/Dishes/bom-coverage') return {
        generatedAt: '2026-11-05T00:00:00Z', totalDishes: 0, completeDishes: 0, missingBomDishes: 0, totalBomLines: 0, dishes: [],
      } as T;
      const url = new URL(endpoint, 'http://unit.test');
      const params: PagedQueryParams = {
        pageNumber: url.searchParams.has('pageNumber') ? Number(url.searchParams.get('pageNumber')) : undefined,
        pageSize: url.searchParams.has('pageSize') ? Number(url.searchParams.get('pageSize')) : undefined,
        searchKeyword: url.searchParams.get('searchKeyword') ?? undefined,
      };
      if (url.pathname === '/ingredients') return await ingredientResponse(params, options?.signal ?? undefined) as T;
      if (url.pathname === '/Dishes') return await dishResponse(params, options?.signal ?? undefined) as T;
      unexpected.push(endpoint);
      throw new Error(`Unexpected API in catalogue test: ${endpoint}`);
    });
  });
  afterEach(() => { expect(unexpected).toEqual([]); });

  it('changes and explicitly clears a group in MRX after reconciling a stale selection', async () => {
    const user = userEvent.setup();
    const ingredient = mockIngredientsPage1.items[0];
    const itemEndpoint = `/ingredients/${ingredient.ingredientId}`;
    const updates: unknown[] = [];
    let group = { code: 'RICE' as string | null, label: 'NCC Gạo' };
    let stale = true;
    let verifyFails = true;
    ingredientResponse.mockImplementation(async () => ({
      ...mockIngredientsPage1, items: [{ ...ingredient, mrxSupplierGroup: group }],
    }));
    const originalApi = vi.mocked(transport.apiClient).getMockImplementation()!;
    vi.mocked(transport.apiClient).mockImplementation(async <T,>(endpoint: string, options?: RequestInit) => {
      if (endpoint === '/system-operation-mode') return {
        mode: 'MATERIAL_RECONCILIATION', version: 2, capabilities: { navigation: [], pageTabs: {} },
      } as T;
      if (endpoint === '/ingredients/mrx-supplier-groups')
        return [{ code: 'RICE', label: 'NCC Gạo' }, { code: 'DAIRY', label: 'NCC Sữa và chế phẩm' }] as T;
      if (endpoint === `${itemEndpoint}/mrx-supplier-group`) {
        updates.push(JSON.parse(String(options?.body)));
        if (stale) {
          stale = false;
          group = { code: 'DAIRY', label: 'NCC Sữa và chế phẩm' };
          throw new transport.ApiError(409, 'Nhóm NCC đã thay đổi.');
        }
        group = { code: null, label: 'Chưa phân nhóm' };
        return group as T;
      }
      if (endpoint === itemEndpoint) {
        if (group.code === null && verifyFails) {
          verifyFails = false;
          throw new transport.ApiError(503, 'Dịch vụ chưa sẵn sàng.');
        }
        return { ...ingredient, mrxSupplierGroup: group } as T;
      }
      if (endpoint === `${itemEndpoint}/mrx-supplier-group/history?pageNumber=1&pageSize=5`) {
        const items = [
          { auditId: '00000000-0000-0000-0000-000000000019', changedAt: '2026-11-27T10:30:00Z', changedByName: 'Quản trị kho', previousGroupLabel: 'Chưa phân nhóm', newGroupLabel: 'NCC Gạo' },
        ];
        if (group.code === 'DAIRY') items.unshift({
          auditId: '00000000-0000-0000-0000-000000000020', changedAt: '2026-11-27T10:31:00Z', changedByName: 'Quản trị danh mục', previousGroupLabel: 'NCC Gạo', newGroupLabel: 'NCC Sữa và chế phẩm',
        });
        return {
          items, totalCount: items.length, pageNumber: 1, pageSize: 5, totalPages: 1, hasPrev: false, hasNext: false,
        } as T;
      }
      return originalApi(endpoint, options) as Promise<T>;
    });
    localStorage.setItem('ipc_v3_mode', 'MATERIAL_RECONCILIATION');
    renderPage('/admin-data?view=ingredients');
    expect(await screen.findByRole('cell', { name: 'NCC Gạo' })).toBeVisible();
    expect(screen.getByRole('columnheader', { name: 'Nhóm NCC' })).toBeVisible();
    expect(screen.queryByRole('columnheader', { name: 'Kho quản lý' })).not.toBeInTheDocument();
    expect(screen.queryByRole('columnheader', { name: 'Loại hàng' })).not.toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: `Đổi nhóm NCC ${ingredient.ingredientName}` }));
    await user.click(screen.getByRole('button', { name: 'Lịch sử đổi nhóm' }));
    expect(await screen.findByText('Quản trị kho')).toBeVisible();
    const groupSelect = await screen.findByRole('combobox', { name: 'Nhóm NCC' });
    await user.selectOptions(groupSelect, '');
    await user.click(screen.getByRole('button', { name: 'Lưu nhóm' }));
    await user.click(await screen.findByRole('button', { name: 'Tải lại nhóm' }));
    expect(groupSelect).toHaveValue('');
    expect(await screen.findByText('Quản trị danh mục')).toBeVisible();
    await user.click(screen.getByRole('button', { name: 'Lưu nhóm' }));
    const verifyButton = await screen.findByRole('button', { name: 'Kiểm tra lại' });
    expect(screen.getByRole('button', { name: 'Lưu nhóm' })).toBeDisabled();
    expect(screen.queryByText('Đã cập nhật nhóm NCC')).not.toBeInTheDocument();
    await user.click(verifyButton);
    expect(await screen.findByText('Đã cập nhật nhóm NCC')).toBeVisible();
    expect(await screen.findByRole('cell', { name: 'Chưa phân nhóm' })).toBeVisible();
    expect(updates).toEqual([{ expectedCode: 'RICE', code: null }, { expectedCode: 'DAIRY', code: null }]);
  });

  it('keeps the MRX group editor usable after a group list request fails', async () => {
    const user = userEvent.setup();
    const ingredient = mockIngredientsPage1.items[0];
    ingredientResponse.mockResolvedValue({
      ...mockIngredientsPage1,
      items: [{ ...ingredient, mrxSupplierGroup: { code: null, label: 'Chưa phân nhóm' } }],
    });
    let calls = 0;
    const originalApi = vi.mocked(transport.apiClient).getMockImplementation()!;
    vi.mocked(transport.apiClient).mockImplementation(async <T,>(endpoint: string, options?: RequestInit) => {
      if (endpoint === '/system-operation-mode') return {
        mode: 'MATERIAL_RECONCILIATION', version: 2, capabilities: { navigation: [], pageTabs: {} },
      } as T;
      if (endpoint === '/ingredients/mrx-supplier-groups') {
        calls += 1;
        if (calls === 1) throw new transport.ApiError(503, 'Dịch vụ chưa sẵn sàng.');
        return [{ code: 'RICE', label: 'NCC Gạo' }] as T;
      }
      return originalApi(endpoint, options) as Promise<T>;
    });
    localStorage.setItem('ipc_v3_mode', 'MATERIAL_RECONCILIATION');
    renderPage('/admin-data?view=ingredients');
    await user.click(await screen.findByRole('button', { name: `Đổi nhóm NCC ${ingredient.ingredientName}` }));
    expect(await screen.findByText('Không tải được danh sách nhóm NCC.')).toBeVisible();
    expect(screen.getByRole('button', { name: 'Lưu nhóm' })).toBeDisabled();
    await user.click(screen.getByRole('button', { name: 'Thử lại' }));
    expect(await screen.findByRole('option', { name: 'NCC Gạo' })).toBeInTheDocument();
    expect(screen.getByRole('combobox', { name: 'Nhóm NCC' })).toHaveValue('');
    expect(calls).toBe(2);
  });

  it('creates an ingredient from the catalog and refreshes the list', async () => {
    const created = { ...mockIngredientsPage1.items[0], ingredientId: '00000000-0000-0000-0000-000000000004', ingredientCode: 'NL-RAU-RAM', ingredientName: 'Rau răm', referencePrice: 0, isFreshDaily: true };
    ingredientResponse.mockImplementation(async params => params?.searchKeyword === 'NL-RAU-RAM'
      ? { ...mockIngredientsPage1, items: [created], totalCount: 1, totalPages: 1, hasNext: false }
      : mockIngredientsPage1);
    const originalApi = vi.mocked(transport.apiClient).getMockImplementation()!;
    vi.mocked(transport.apiClient).mockImplementation(async <T,>(endpoint: string, options?: RequestInit): Promise<T> => {
      if (endpoint === '/Units') return [{ unitId: '00000000-0000-0000-0000-000000000010', unitCode: 'KG', unitName: 'Kilôgam', baseUnitCode: null, convertRateToBase: 1 }] as T;
      if (endpoint === '/ingredients' && options?.method === 'POST') return { ingredientId: '00000000-0000-0000-0000-000000000004', ingredientCode: 'NL-RAU-RAM', ingredientName: 'Rau răm', unitId: '00000000-0000-0000-0000-000000000010', unitName: 'Kilôgam', warehouseId: '00000000-0000-0000-0000-000000000100', referencePrice: 0, isFreshDaily: true, isActive: true } as T;
      return originalApi(endpoint, options) as Promise<T>;
    });
    renderPage('/admin-data?view=ingredients&q=Gạo');
    fireEvent.click(await screen.findByRole('button', { name: 'Thêm nguyên liệu' }));
    expect(screen.queryByRole('textbox', { name: 'Mã nguyên liệu' })).not.toBeInTheDocument();
    fireEvent.change(screen.getByRole('textbox', { name: 'Tên nguyên liệu' }), { target: { value: 'Rau răm' } });
    fireEvent.focus(screen.getByRole('combobox', { name: 'Đơn vị tính nguyên liệu' }));
    fireEvent.click(await screen.findByRole('option', { name: 'Kilôgam' }));
    fireEvent.click(screen.getByRole('dialog').querySelector('button[type="submit"]') as HTMLElement);
    await waitFor(() => expect(vi.mocked(transport.apiClient).mock.calls.some(([url, options]) => url === '/ingredients' && options?.method === 'POST')).toBe(true));
    const body = vi.mocked(transport.apiClient).mock.calls.find(([url, options]) => url === '/ingredients' && options?.method === 'POST')?.[1]?.body;
    expect(JSON.parse(String(body))).toMatchObject({ ingredientName: 'Rau răm', unitId: '00000000-0000-0000-0000-000000000010', referencePrice: 0 });
    expect(JSON.parse(String(body))).not.toHaveProperty('ingredientCode');
    await waitFor(() => expect(screen.getByRole('searchbox', { name: 'Tìm kiếm danh mục' })).toHaveValue('NL-RAU-RAM'));
    expect(await screen.findByText('Rau răm')).toBeVisible();
  });

  it('edits an existing ingredient without changing its generated code or unit', async () => {
    const existing = mockIngredientsPage1.items[0];
    const updated = { ...existing, ingredientName: 'Gạo tẻ ST25 mới', referencePrice: 30000, preparationGroupCode: 'RICE' };
    ingredientResponse.mockImplementation(async params => params?.searchKeyword === existing.ingredientCode
      ? { ...mockIngredientsPage1, items: [updated], totalCount: 1 }
      : mockIngredientsPage1);
    const originalApi = vi.mocked(transport.apiClient).getMockImplementation()!;
    vi.mocked(transport.apiClient).mockImplementation(async <T,>(endpoint: string, options?: RequestInit): Promise<T> => {
      if (endpoint === `/ingredients/${existing.ingredientId}` && options?.method === 'PUT') return updated as T;
      return originalApi(endpoint, options) as Promise<T>;
    });
    renderPage('/admin-data?view=ingredients');
    fireEvent.click(await screen.findByRole('button', { name: 'Sửa nguyên liệu Gạo tẻ ST25' }));
    expect(screen.getByRole('dialog')).toHaveTextContent(existing.ingredientCode);
    expect(screen.getByRole('textbox', { name: 'Đơn vị tính nguyên liệu' })).toBeDisabled();
    for (const label of ['Gạo', 'Bún, mỳ & phở', 'Trứng', 'Sữa & chế phẩm', 'Bánh', 'Nước giải khát', 'Bao bì', 'Nước đá']) {
      expect(screen.getByRole('option', { name: label })).toBeInTheDocument();
    }
    fireEvent.change(screen.getByRole('combobox', { name: 'Nhóm cung ứng' }), { target: { value: 'RICE' } });
    fireEvent.change(screen.getByRole('textbox', { name: 'Tên nguyên liệu' }), { target: { value: updated.ingredientName } });
    fireEvent.change(screen.getByRole('spinbutton', { name: 'Giá tham chiếu' }), { target: { value: '30000' } });
    fireEvent.click(screen.getByRole('button', { name: 'Lưu thay đổi' }));
    await waitFor(() => expect(vi.mocked(transport.apiClient).mock.calls.some(([url, options]) => url === `/ingredients/${existing.ingredientId}` && options?.method === 'PUT')).toBe(true));
    const body = vi.mocked(transport.apiClient).mock.calls.find(([url, options]) => url === `/ingredients/${existing.ingredientId}` && options?.method === 'PUT')?.[1]?.body;
    expect(JSON.parse(String(body))).toMatchObject({ ingredientName: updated.ingredientName, referencePrice: 30000, preparationGroupCode: 'RICE' });
    expect(JSON.parse(String(body))).not.toHaveProperty('ingredientCode');
    expect(JSON.parse(String(body))).not.toHaveProperty('unitId');
    expect(await screen.findByText(updated.ingredientName)).toBeVisible();
  });

  it('edits MRX ingredient details without sending either group field', async () => {
    const ingredient = {
      ...mockIngredientsPage1.items[0],
      preparationGroupCode: 'RICE',
      mrxSupplierGroup: { code: 'SEASONING', label: 'NCC Gia vị' },
      isFreshDaily: true,
    };
    const itemEndpoint = `/ingredients/${ingredient.ingredientId}`;
    let persisted = ingredient;
    ingredientResponse.mockImplementation(async () => ({ ...mockIngredientsPage1, items: [persisted] }));
    const originalApi = vi.mocked(transport.apiClient).getMockImplementation()!;
    vi.mocked(transport.apiClient).mockImplementation(async <T,>(endpoint: string, options?: RequestInit): Promise<T> => {
      if (endpoint === '/system-operation-mode') return {
        mode: 'MATERIAL_RECONCILIATION', version: 2, capabilities: { navigation: [], pageTabs: {} },
      } as T;
      if (endpoint === itemEndpoint && options?.method === 'PUT') {
        persisted = { ...persisted, ...JSON.parse(String(options.body)) };
        return persisted as T;
      }
      return originalApi(endpoint, options) as Promise<T>;
    });
    localStorage.setItem('ipc_v3_mode', 'MATERIAL_RECONCILIATION');
    renderPage('/admin-data?view=ingredients');

    await userEvent.click(await screen.findByRole('button', { name: `Sửa nguyên liệu ${ingredient.ingredientName}` }));
    expect(screen.queryByRole('combobox', { name: 'Nhóm cung ứng' })).not.toBeInTheDocument();
    expect(screen.getByRole('checkbox', { name: 'Yêu cầu ngày sản xuất và hạn sử dụng khi nhận hàng' })).toBeChecked();
    fireEvent.change(screen.getByRole('spinbutton', { name: 'Giá tham chiếu' }), { target: { value: '30000' } });
    await userEvent.click(screen.getByRole('button', { name: 'Lưu thay đổi' }));

    const writes = vi.mocked(transport.apiClient).mock.calls.filter(([, options]) => options?.method === 'PUT');
    expect(writes.map(([endpoint, options]) => [endpoint, JSON.parse(String(options?.body))])).toEqual([
      [itemEndpoint, { referencePrice: 30000, isFreshDaily: true }],
    ]);
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Sửa nguyên liệu' })).not.toBeInTheDocument());
    expect(await screen.findByRole('cell', { name: 'NCC Gia vị' })).toBeVisible();
  });

  it('does not offer catalog creation to a read-only role', async () => {
    const user = JSON.parse(localStorage.getItem('ipc_v3_user')!);
    localStorage.setItem('ipc_v3_user', JSON.stringify({ ...user, roleCode: 'CHEF', roleName: 'Chef', isAdminFullAccess: false, permissions: ['catalog.read'] }));
    renderPage('/admin-data?view=ingredients');
    expect(await screen.findByText('Gạo tẻ ST25')).toBeVisible();
    expect(screen.queryByRole('button', { name: 'Thêm nguyên liệu' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Sửa nguyên liệu Gạo tẻ ST25' })).not.toBeInTheDocument();
  });

  it('debounces server search, resets page atomically and keeps actual rows while applying criteria', async () => {
    const get = ingredientResponse.mockResolvedValue(mockIngredientsPage2);
    renderPage('/admin-data?view=ingredients&page=2');
    expect(await screen.findByText('Thịt heo nạc dăm')).toBeVisible();
    get.mockClear();
    get.mockResolvedValue({ ...mockIngredientsPage1, totalCount: 1, totalPages: 1, hasNext: false });
    vi.useFakeTimers();
    try {
      const input = screen.getByRole('searchbox', { name: 'Tìm kiếm danh mục' });
      fireEvent.change(input, { target: { value: 'G' } });
      fireEvent.change(input, { target: { value: 'Gạ' } });
      fireEvent.change(input, { target: { value: 'Gạo' } });
      expect(get).not.toHaveBeenCalled();
      expect(screen.getByText('Thịt heo nạc dăm')).toBeVisible();
      expect(screen.getByRole('button', { name: 'Trang sau' })).toBeDisabled();
      await act(async () => { await vi.advanceTimersByTimeAsync(299); });
      expect(get).not.toHaveBeenCalled();
      await act(async () => { await vi.advanceTimersByTimeAsync(1); });
      expect(get).toHaveBeenCalledTimes(1);
      expect(get).toHaveBeenCalledWith({ pageNumber: 1, pageSize: 25, searchKeyword: 'Gạo' }, expect.any(AbortSignal));
      get.mockClear();
      get.mockResolvedValue({ ...mockIngredientsPage2, pageNumber: 1, totalCount: 1, totalPages: 1, hasPrev: false });
      fireEvent.compositionStart(input);
      fireEvent.change(input, { target: { value: 'Thịt' } });
      await act(async () => { await vi.advanceTimersByTimeAsync(300); });
      expect(get).not.toHaveBeenCalled();
      fireEvent.compositionEnd(input);
      await act(async () => { await vi.advanceTimersByTimeAsync(300); });
      expect(get).toHaveBeenCalledTimes(1);
      expect(get).toHaveBeenCalledWith({ pageNumber: 1, pageSize: 25, searchKeyword: 'Thịt' }, expect.any(AbortSignal));
    } finally { vi.useRealTimers(); }
  });

  it('does not present old filter rows as results after a failed new search, and retries current criteria', async () => {
    ingredientResponse.mockResolvedValueOnce(mockIngredientsPage1).mockRejectedValueOnce(new Error('Tìm kiếm tạm thời thất bại'));
    renderPage('/admin-data?view=ingredients');
    await screen.findByText('Gạo tẻ ST25');
    fireEvent.change(screen.getByRole('searchbox', { name: 'Tìm kiếm danh mục' }), { target: { value: 'Thịt' } });
    await screen.findByText('Tìm kiếm tạm thời thất bại');
    expect(screen.queryByText('Gạo tẻ ST25')).not.toBeInTheDocument();
    expect(screen.getByRole('navigation', { name: 'Phân trang danh mục' })).toHaveTextContent('— kết quả');
    ingredientResponse.mockResolvedValue({ ...mockIngredientsPage2, pageNumber: 1, totalCount: 1, totalPages: 1, hasPrev: false });
    fireEvent.click(screen.getByRole('button', { name: 'Thử lại' }));
    expect(await screen.findByText('Thịt heo nạc dăm')).toBeVisible();
  });

  it('takes search text from URL navigation rather than a stale local copy', async () => {
    ingredientResponse.mockResolvedValue(mockIngredientsPage1);
    const router = createMemoryRouter([{ path: '/admin-data', element: <AdminDataPage /> }], { initialEntries: ['/admin-data?view=ingredients&q=Gạo'] });
    render(<AuthProvider><RouterProvider router={router} /></AuthProvider>);
    expect(await screen.findByText('Gạo tẻ ST25')).toBeVisible();
    await act(async () => { await router.navigate('/admin-data?view=ingredients&q=Thịt'); });
    expect(screen.getByRole('searchbox', { name: 'Tìm kiếm danh mục' })).toHaveValue('Thịt');
    await act(async () => { await router.navigate(-1); });
    expect(screen.getByRole('searchbox', { name: 'Tìm kiếm danh mục' })).toHaveValue('Gạo');
  });

  it('changes server page size and clears only search while retaining view context', async () => {
    const get = ingredientResponse.mockImplementation(async params => ({
      ...(params?.searchKeyword ? mockIngredientsPage2 : mockIngredientsPage1),
      pageNumber: params?.pageNumber ?? 1, pageSize: params?.pageSize ?? 25,
      totalPages: Math.ceil(30 / (params?.pageSize ?? 25)),
      hasPrev: (params?.pageNumber ?? 1) > 1,
      hasNext: (params?.pageNumber ?? 1) < Math.ceil(30 / (params?.pageSize ?? 25)),
    }));
    renderPage('/admin-data?view=ingredients&page=2&q=Thịt');
    expect(await screen.findByText('Thịt heo nạc dăm')).toBeVisible();
    fireEvent.change(screen.getByRole('combobox', { name: 'Số dòng mỗi trang' }), { target: { value: '50' } });
    await waitFor(() => expect(get).toHaveBeenLastCalledWith({ pageNumber: 1, pageSize: 50, searchKeyword: 'Thịt' }, expect.any(AbortSignal)));
    fireEvent.click(screen.getByRole('button', { name: 'Xóa tìm kiếm danh mục' }));
    expect(screen.getByRole('searchbox', { name: 'Tìm kiếm danh mục' })).toHaveValue('');
    await waitFor(() => expect(get).toHaveBeenLastCalledWith({ pageNumber: 1, pageSize: 50, searchKeyword: undefined }, expect.any(AbortSignal)));
  });

  // Kịch bản 1: Success & View-Isolation & DTO Truth
  it('loads ONLY ingredients when viewing ingredients tab and renders authoritative columns without categoryName', async () => {
    const getIngsSpy = ingredientResponse;
    const getDshsSpy = dishResponse;

    renderPage('/admin-data?view=ingredients');

    expect(await screen.findByRole('columnheader', { name: 'Mã nguyên liệu' })).toBeInTheDocument();
    expect(screen.getByText('Gạo tẻ ST25')).toBeInTheDocument();
    expect(screen.getByText('Kho Lương Thực')).toBeInTheDocument();
    expect(screen.getByText('Tiêu chuẩn')).toBeInTheDocument();
    expect(screen.queryByText(/Nhóm thực phẩm/i)).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: /Thêm nguyên liệu/i })).toBeVisible();

    expect(getIngsSpy).toHaveBeenCalledWith({ pageNumber: 1, pageSize: 25 }, expect.any(AbortSignal));
    expect(getDshsSpy).not.toHaveBeenCalled();
  });

  it('loads ONLY dishes when viewing dishes tab', async () => {
    const getIngsSpy = ingredientResponse;
    const getDshsSpy = dishResponse;

    renderPage('/admin-data?view=dishes');

    expect(await screen.findByRole('columnheader', { name: 'Mã món' })).toBeInTheDocument();
    expect(screen.getByText('Thịt kho tàu nước dừa')).toBeInTheDocument();
    expect(screen.getByText('Món chính')).toBeInTheDocument();

    expect(getDshsSpy).toHaveBeenCalledWith({ pageNumber: 1, pageSize: 25 }, expect.any(AbortSignal));
    expect(getIngsSpy).not.toHaveBeenCalled();
  });

  it('recovers an out-of-range URL page using the actual server total', async () => {
    const get = ingredientResponse.mockImplementation(async params => params?.pageNumber === 9
      ? { ...mockIngredientsPage2, items: [], pageNumber: 9, hasNext: false }
      : mockIngredientsPage2);
    renderPage('/admin-data?view=ingredients&page=9');
    expect(await screen.findByText('Thịt heo nạc dăm')).toBeVisible();
    expect(get).toHaveBeenLastCalledWith({ pageNumber: 2, pageSize: 25, searchKeyword: undefined }, expect.any(AbortSignal));
    expect(screen.queryByText('Chưa có danh mục nguyên liệu')).not.toBeInTheDocument();
  });

  // Kịch bản 2: Server Pagination Navigation
  it('navigates server pages with correct disabled boundaries', async () => {
    const user = userEvent.setup();
    const getIngsSpy = ingredientResponse
      .mockResolvedValueOnce(mockIngredientsPage1)
      .mockResolvedValueOnce(mockIngredientsPage2);

    renderPage('/admin-data?view=ingredients');

    expect(await screen.findByText('Gạo tẻ ST25')).toBeInTheDocument();
    expect(screen.getByText(/Trang 1\/2/)).toBeInTheDocument();

    const prevBtn = screen.getByRole('button', { name: 'Trang trước' });
    const nextBtn = screen.getByRole('button', { name: 'Trang sau' });

    expect(prevBtn).toBeDisabled();
    expect(nextBtn).toBeEnabled();

    await user.click(nextBtn);

    expect(getIngsSpy).toHaveBeenCalledWith({ pageNumber: 2, pageSize: 25 }, expect.any(AbortSignal));
    expect(await screen.findByText('Thịt heo nạc dăm')).toBeInTheDocument();
    expect(screen.getByText(/Trang 2\/2/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Trang sau' })).toBeDisabled();
    expect(screen.getByRole('button', { name: 'Trang trước' })).toBeEnabled();
  });

  // Kịch bản 3: Empty State (totalCount = 0)
  it('renders clean empty state when totalCount is 0 without pagination errors', async () => {
    ingredientResponse.mockResolvedValue({
      items: [],
      totalCount: 0,
      pageNumber: 1,
      pageSize: 25,
      totalPages: 0,
      hasPrev: false,
      hasNext: false,
    });

    renderPage('/admin-data?view=ingredients');

    expect(await screen.findByText('Chưa có danh mục nguyên liệu')).toBeInTheDocument();
    expect(screen.getByRole('navigation', { name: 'Phân trang danh mục' })).toHaveTextContent('0 kết quả');
    expect(screen.queryByRole('button', { name: 'Trang trước' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Trang sau' })).not.toBeInTheDocument();
    expect(screen.getByRole('combobox', { name: 'Số dòng mỗi trang' })).toBeEnabled();
  });

  // Kịch bản 4: Error Handling & Retry
  it('displays API error and retries upon clicking retry button', async () => {
    const user = userEvent.setup();
    let resolveRetry!: (value: PagedResult<IngredientItem>) => void;
    const pendingRetry = new Promise<PagedResult<IngredientItem>>(resolve => { resolveRetry = resolve; });
    const getIngsSpy = ingredientResponse
      .mockRejectedValueOnce(new Error('Lỗi kết nối cơ sở dữ liệu danh mục'))
      .mockReturnValueOnce(pendingRetry);

    renderPage('/admin-data?view=ingredients');

    expect(await screen.findByText('Không thể tải dữ liệu')).toBeInTheDocument();
    expect(screen.getByText('Lỗi kết nối cơ sở dữ liệu danh mục')).toBeInTheDocument();

    const retryBtn = screen.getByRole('button', { name: 'Thử lại' });
    await user.click(retryBtn);
    try {
      expect(await screen.findByRole('status', { name: 'Đang tải nội dung' })).toBeVisible();
      await act(async () => { resolveRetry(mockIngredientsPage1); });
      expect(await screen.findByText('Gạo tẻ ST25')).toBeInTheDocument();
      expect(getIngsSpy).toHaveBeenCalledTimes(2);
    } finally { resolveRetry(mockIngredientsPage1); }
  });

  // Kịch bản 6: Tab view=bom renders BOM coverage workbench
  it('renders AdminBomBranch when navigating to /admin-data?view=bom', async () => {
    renderPage('/admin-data?view=bom');
    expect(await screen.findByText('Hệ thống · Quản trị dữ liệu · Định mức BOM')).toBeInTheDocument();
  });

  it('H5: switching /admin-data?view=ingredients to /admin-data?view=dishes retains previous catalog table rows via isPreviousData instead of unmounting into WorkbenchSkeleton', async () => {
    ingredientResponse.mockResolvedValue(mockIngredientsPage1);
    let resolveDishes!: (value: PagedResult<DishItem>) => void;
    dishResponse.mockImplementation(() => new Promise((resolve) => { resolveDishes = resolve; }));

    const router = createMemoryRouter([{ path: '/admin-data', element: <AdminDataPage /> }], {
      initialEntries: ['/admin-data?view=ingredients'],
    });
    render(<AuthProvider><RouterProvider router={router} /></AuthProvider>);
    expect(await screen.findByText('Gạo tẻ ST25')).toBeInTheDocument();

    await act(async () => {
      await router.navigate('/admin-data?view=dishes');
    });

    // Previous table rows stay mounted while dishes query is in flight!
    expect(screen.getByText('Gạo tẻ ST25')).toBeInTheDocument();
    expect(screen.queryByRole('status', { name: 'Đang tải nội dung' })).not.toBeInTheDocument();

    await act(async () => {
      resolveDishes(mockDishesPage);
    });
    expect(await screen.findByText('Thịt kho tàu nước dừa')).toBeInTheDocument();
  });

  it('L2 & L3: keeps DataGrid table and sticky thead mounted when catalog search returns 0 items or when switching to an empty approval-rules tab', async () => {
    ingredientResponse.mockImplementation(async (params) =>
      params?.searchKeyword
        ? { items: [], totalCount: 0, pageNumber: 1, pageSize: 25, totalPages: 0, hasPrev: false, hasNext: false }
        : mockIngredientsPage1
    );
    const { unmount } = renderPage('/admin-data?view=ingredients&q=KhongCo');
    expect(await screen.findByText('Không tìm thấy danh mục phù hợp')).toBeInTheDocument();
    expect(screen.getByRole('table')).toBeInTheDocument();
    expect(screen.getByRole('columnheader', { name: 'Mã nguyên liệu' })).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Xóa từ khóa tìm kiếm' }));
    expect(await screen.findByText('Gạo tẻ ST25')).toBeInTheDocument();
    unmount();

    vi.spyOn(adminApi, 'getApprovalRules').mockResolvedValue([
      { ruleId: 'R-01', ruleName: 'Duyệt PO', documentType: 'purchase-order', minAmount: 0, maxAmount: 1000000, slaHours: 24, isActive: true },
    ]);
    const { ApprovalRulesPage } = await import('../features/admin/ApprovalRulesPage');
    render(<AuthProvider><ApprovalRulesPage /></AuthProvider>);
    expect(await screen.findByText('Duyệt PO')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('tab', { name: /Điều chỉnh thực đơn/i }));
    expect(await screen.findByText('Chưa có quy tắc phê duyệt')).toBeInTheDocument();
    expect(screen.getByRole('table')).toBeInTheDocument();
    expect(screen.getByRole('columnheader', { name: 'Mã quy tắc' })).toBeInTheDocument();
  });
});
