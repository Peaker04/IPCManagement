import { expect, test } from '@playwright/test';

test.use({ video: 'off' });

const ADMIN_USER = {
  userId: '40000000-0000-4000-8000-000000000001',
  username: 'admin',
  fullName: 'Quản trị hệ thống',
  roleCode: 'ADMIN',
  roleName: 'Admin',
  isActive: true,
  isAdminFullAccess: true,
  permissions: ['*'],
};

const PURCHASING_USER = {
  userId: '40000000-0000-4000-8000-000000000002',
  username: 'purchasing',
  fullName: 'Nhân viên thu mua',
  roleCode: 'PURCHASING',
  roleName: 'Thu mua',
  isActive: true,
  isAdminFullAccess: false,
  permissions: [
    'auth.profile.read',
    'dashboard.read',
    'inventory.read',
    'purchase.read',
    'purchase.generate',
    'purchase.quotation.manage',
    'inventory.receipt.approve',
    'report.read',
  ],
};

const ALL_17_GROUPS = [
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

const MODE_RESPONSE = {
  mode: 'MATERIAL_RECONCILIATION',
  label: 'Đối chiếu nguyên liệu',
  version: 5,
  updatedAt: '2026-11-20T00:00:00Z',
  reasonRequired: false,
  capabilities: { navigation: [], pageTabs: {} },
};

test('Gap 1: Purchasing user is blocked from /reconciliation in MATERIAL_RECONCILIATION mode', async ({ page }) => {
  await page.addInitScript((user) => {
    localStorage.setItem('ipc_v3_token', 'isolated-ui-test-token');
    localStorage.setItem('ipc_v3_user', JSON.stringify(user));
    localStorage.setItem('ipc_v3_mode', 'MATERIAL_RECONCILIATION');
  }, PURCHASING_USER);

  await page.route((url) => url.pathname.startsWith('/api/'), async (route) => {
    const path = new URL(route.request().url()).pathname;
    if (path === '/api/system-operation-mode') {
      return route.fulfill({ json: { success: true, data: MODE_RESPONSE } });
    }
    if (path === '/api/auth/me') {
      return route.fulfill({ json: { success: true, data: PURCHASING_USER } });
    }
    return route.fulfill({ status: 403, json: { success: false, message: 'Forbidden' } });
  });

  await page.goto('/reconciliation');
  await expect(page).toHaveURL(/\/forbidden$/);
  await expect(page.getByText(/Không có quyền|403/i).first()).toBeVisible();
});

test('Gap 2: Admin views all 17 MRX supplier groups and updates an ingredient to ICE', async ({ page }) => {
  const ingredientId = '40000000-0000-4000-8000-000000000011';
  let currentGroup = { code: 'RICE', label: 'NCC Gạo' };
  const updates: Array<{ expectedCode: string | null; code: string | null }> = [];

  await page.addInitScript((user) => {
    localStorage.setItem('ipc_v3_token', 'isolated-ui-test-token');
    localStorage.setItem('ipc_v3_user', JSON.stringify(user));
    localStorage.setItem('ipc_v3_mode', 'MATERIAL_RECONCILIATION');
  }, ADMIN_USER);

  await page.route((url) => url.pathname.startsWith('/api/'), async (route) => {
    const req = route.request();
    const url = new URL(req.url());
    const path = url.pathname;
    if (path === '/api/system-operation-mode') return route.fulfill({ json: { success: true, data: MODE_RESPONSE } });
    if (path === '/api/auth/me') return route.fulfill({ json: { success: true, data: ADMIN_USER } });
    if (path === '/api/Units') {
      return route.fulfill({ json: { success: true, data: [{ unitId: '40000000-0000-4000-8000-000000000090', unitCode: 'KG', unitName: 'Kilôgam', convertRateToBase: 1 }] } });
    }
    if (path === '/api/warehouses/selector') {
      return route.fulfill({ json: { success: true, data: [{ warehouseId: '40000000-0000-4000-8000-000000000080', warehouseCode: 'WH-01', warehouseName: 'Kho chính' }] } });
    }
    if (path === '/api/ingredients/mrx-supplier-groups') {
      return route.fulfill({ json: { success: true, data: ALL_17_GROUPS } });
    }
    if (path === `/api/ingredients/${ingredientId}/mrx-supplier-group` && req.method() === 'PUT') {
      const body = req.postDataJSON() as { expectedCode: string | null; code: string | null };
      updates.push(body);
      currentGroup = ALL_17_GROUPS.find((g) => g.code === body.code) ?? { code: null as never, label: 'Chưa phân nhóm' };
      return route.fulfill({ json: { success: true, data: currentGroup } });
    }
    if (path === `/api/ingredients/${ingredientId}`) {
      return route.fulfill({
        json: {
          success: true,
          data: {
            ingredientId,
            ingredientCode: 'ING-ICE-001',
            ingredientName: 'Nước đá cây',
            unitId: '40000000-0000-4000-8000-000000000090',
            unitName: 'Kilôgam',
            warehouseId: '40000000-0000-4000-8000-000000000080',
            referencePrice: 4000,
            isFreshDaily: false,
            isActive: true,
            mrxSupplierGroup: currentGroup,
          },
        },
      });
    }
    if (path === '/api/ingredients') {
      return route.fulfill({
        json: {
          success: true,
          data: {
            items: [{
              ingredientId,
              ingredientCode: 'ING-ICE-001',
              ingredientName: 'Nước đá cây',
              unitId: '40000000-0000-4000-8000-000000000090',
              unitName: 'Kilôgam',
              warehouseId: '40000000-0000-4000-8000-000000000080',
              referencePrice: 4000,
              isFreshDaily: false,
              isActive: true,
              mrxSupplierGroup: currentGroup,
            }],
            totalCount: 1,
            pageNumber: 1,
            pageSize: 20,
            totalPages: 1,
            hasPrev: false,
            hasNext: false,
          },
        },
      });
    }
    return route.fulfill({ status: 404, json: { success: false, message: `Unhandled ${path}` } });
  });

  await page.goto('/admin-data?view=ingredients');
  await page.getByRole('button', { name: 'Đổi nhóm NCC Nước đá cây' }).click();
  const select = page.getByRole('combobox', { name: 'Nhóm NCC' });
  await expect(select.locator('option')).toHaveCount(18);
  await select.selectOption('ICE');
  await page.getByRole('button', { name: 'Lưu nhóm' }).click();
  await expect(page.getByText('Đã cập nhật nhóm NCC')).toBeVisible();
  await expect(page.getByRole('cell', { name: 'NCC Nước đá', exact: true })).toBeVisible();
  expect(updates).toEqual([{ expectedCode: 'RICE', code: 'ICE' }]);
});

test('Gaps 3, 4 & 6: Post-return invalidation blocks completion until re-disposed, zero retired actuals calls, audit keeps batchId across page 2', async ({ page }) => {
  const customerId = '40000000-0000-4000-8000-000000000101';
  const batchId = '40000000-0000-4000-8000-000000000102';
  const batchLineId = '40000000-0000-4000-8000-000000000103';
  const dailyLineId = '40000000-0000-4000-8000-000000000104';

  const retiredCalls: string[] = [];
  const auditRequests: Array<{ batchId: string | null; pageNumber: string | null }> = [];
  let hasDisposition = false;
  let batchStatus: 'IN_PROGRESS' | 'COMPLETED' = 'IN_PROGRESS';
  let batchVersion = 3;

  const makeBatchDto = () => {
    const disposition = hasDisposition
      ? { category: 'ACCEPTED_VARIANCE', reason: 'Chấp nhận sau trả kho 1kg', version: 2, disposedAt: '2026-09-21T08:30:00Z' }
      : null;
    const line = {
      batchLineId,
      ingredientId: '40000000-0000-4000-8000-000000000105',
      ingredientCode: 'ING-PORK-01',
      ingredientName: 'Thịt heo nạc',
      canonicalUnitId: '40000000-0000-4000-8000-000000000106',
      canonicalUnitName: 'kg',
      requiredQuantity: 2,
      frozenTolerance: 0,
      purchasedQuantity: null,
      purchasedVersion: null,
      purchasedRequiredDifference: null,
      purchasedIssuedDifference: null,
      issuedQuantity: 4,
      issuedVersion: null,
      issuedRequiredDifference: 2,
      status: 'NEEDS_REVIEW',
      triggers: ['ISSUED_REQUIRED'],
      disposition,
      dailyLineId,
      serviceDate: '2026-09-21',
      returnedQuantity: 1,
      hasValidDisposition: hasDisposition,
      issueNotes: ['Xuất dư trước khi trả lại 1kg'],
    };
    return {
      batchId,
      menuVersionId: '40000000-0000-4000-8000-000000000107',
      quantityImportBatchId: '40000000-0000-4000-8000-000000000108',
      customerId,
      customerCode: 'ANV',
      customerName: 'AMANN',
      weekStartDate: '2026-09-21',
      weekEndDate: '2026-09-26',
      status: batchStatus,
      version: batchVersion,
      canComplete: hasDisposition && batchStatus === 'IN_PROGRESS',
      completionBlocker: hasDisposition ? null : 'Còn 1 dòng chênh lệch sau trả kho chưa xử lý.',
      createdAt: '2026-09-20T01:00:00Z',
      lines: [line],
      dailyReview: { weeklyStatus: 'OVER_ISSUED', lines: [line] },
    };
  };

  await page.addInitScript((user) => {
    localStorage.setItem('ipc_v3_token', 'isolated-ui-test-token');
    localStorage.setItem('ipc_v3_user', JSON.stringify(user));
    localStorage.setItem('ipc_v3_mode', 'MATERIAL_RECONCILIATION');
  }, ADMIN_USER);

  await page.route((url) => url.pathname.startsWith('/api/'), async (route) => {
    const req = route.request();
    const url = new URL(req.url());
    const path = url.pathname;

    if (/\/api\/reconciliation\/lines\/[^/]+\/(purchased|issued)$/.test(path)) {
      retiredCalls.push(`${req.method()} ${path}`);
      return route.fulfill({ status: 410, json: { success: false, message: 'Gone' } });
    }
    if (path === '/api/system-operation-mode') return route.fulfill({ json: { success: true, data: MODE_RESPONSE } });
    if (path === '/api/auth/me') return route.fulfill({ json: { success: true, data: ADMIN_USER } });
    if (path === '/api/coordination/customers') {
      return route.fulfill({ json: { success: true, data: [{ customerId, customerCode: 'ANV', customerName: 'AMANN' }] } });
    }
    if (path === '/api/reconciliation/batches') {
      const dto = makeBatchDto();
      return route.fulfill({ json: { success: true, data: { items: [dto], totalCount: 1, pageNumber: 1, pageSize: 100, totalPages: 1, hasPrev: false, hasNext: false } } });
    }
    if (path === `/api/reconciliation/batches/${batchId}`) {
      return route.fulfill({ json: { success: true, data: makeBatchDto() } });
    }
    if (path === '/api/reconciliation/lines/disposition-categories') {
      return route.fulfill({ json: { success: true, data: [{ value: 'ACCEPTED_VARIANCE', label: 'Chấp nhận chênh lệch' }] } });
    }
    if (path === `/api/reconciliation/daily-lines/${dailyLineId}/disposition` && req.method() === 'PUT') {
      hasDisposition = true;
      return route.fulfill({ status: 204, body: '' });
    }
    if (path === `/api/reconciliation/batches/${batchId}/complete` && req.method() === 'POST') {
      batchStatus = 'COMPLETED';
      batchVersion += 1;
      return route.fulfill({ json: { success: true, data: makeBatchDto() } });
    }
    if (path === '/api/reconciliation/reports/audit-trail') {
      const pageNumber = url.searchParams.get('pageNumber') ?? '1';
      auditRequests.push({ batchId: url.searchParams.get('batchId'), pageNumber });
      const rows = pageNumber === '2'
        ? [{ auditId: 'audit-page-2', changedAt: '2026-09-21T09:00:00Z', changedBy: 'Quản lý', businessArea: 'RECONCILIATION', entityName: 'ReconciliationBatch', entityId: batchId, fieldName: 'Status', oldValue: 'IN_PROGRESS', newValue: 'COMPLETED', reason: 'Hoàn tất lô trang 2' }]
        : [{ auditId: 'audit-page-1', changedAt: '2026-09-21T08:00:00Z', changedBy: 'Quản lý', businessArea: 'RECONCILIATION', entityName: 'ReconciliationDailyDisposition', entityId: dailyLineId, fieldName: 'Disposition', oldValue: null, newValue: 'ACCEPTED_VARIANCE', reason: 'Quyết định trang 1' }];
      return route.fulfill({
        json: { success: true, data: { rows, issueGroups: [], totalCount: 60, pageNumber: Number(pageNumber), pageSize: 50 } },
      });
    }
    return route.fulfill({ json: { success: true, data: [] } });
  });

  await page.goto(`/reconciliation?month=2026-09&date=2026-09-21&batchId=${batchId}`);
  await expect(page.getByText('Thịt heo nạc')).toBeVisible();

  // Before re-disposing after return, header completion button must remain hidden
  await expect(page.getByRole('button', { name: 'Chốt đối soát tuần' })).toHaveCount(0);

  // Re-dispose daily line then complete batch
  await page.getByRole('button', { name: 'Xử lý chênh lệch Thịt heo nạc' }).click();
  await page.getByRole('textbox', { name: 'Lý do xử lý chênh lệch' }).fill('Chấp nhận sau trả kho 1kg');
  await page.getByRole('button', { name: 'Lưu hướng xử lý' }).click();

  await page.getByRole('button', { name: 'Chốt đối soát tuần' }).click();
  const confirmButton = page.getByRole('button', { name: 'Xác nhận khóa chốt tuần' });
  await expect(confirmButton).toBeEnabled();
  await confirmButton.click();
  await expect(page.getByText('Đã chốt sổ · Chỉ xem').first()).toBeVisible();

  // Gap 6: Audit trail pagination retains selected batchId across page 2
  await page.goto(`/reconciliation?view=audit&month=2026-09&date=2026-09-21&batchId=${batchId}`);
  await expect(page.getByText('Quyết định trang 1')).toBeVisible();
  await page.getByRole('navigation', { name: 'Phân trang nhật ký kiểm toán' }).getByRole('button', { name: 'Trang sau' }).click();
  await expect(page.getByText('Hoàn tất lô trang 2')).toBeVisible();
  expect(auditRequests.some((entry) => entry.batchId === batchId && entry.pageNumber === '2')).toBe(true);
  expect(retiredCalls).toEqual([]);
});
