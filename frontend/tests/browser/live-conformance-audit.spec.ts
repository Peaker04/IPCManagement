import { test, expect } from '@playwright/test';

test.describe('Live Web Runtime Conformance Audit (Direct Web Inspection)', () => {
  let authToken = '';
  let serverMode = 'MATERIAL_RECONCILIATION';

  test.beforeAll(async ({ request }) => {
    const res = await request.post('http://127.0.0.1:5262/api/auth/login', {
      data: { username: 'admin', password: 'Admin@123456' },
    });
    expect(res.ok(), `Live backend login failed with HTTP ${res.status()}`).toBe(true);
    const json = await res.json();
    expect(json.success && json.data?.accessToken, 'Missing live accessToken').toBeTruthy();
    authToken = json.data.accessToken;

    const modeRes = await request.get('http://127.0.0.1:5262/api/system-operation-mode', {
      headers: { Authorization: `Bearer ${authToken}` },
    });
    expect(modeRes.ok(), `Mode read failed with HTTP ${modeRes.status()}`).toBe(true);
    const modeJson = await modeRes.json();
    expect(modeJson.success && modeJson.data?.mode, 'Missing operational mode').toBeTruthy();
    serverMode = modeJson.data.mode;
  });

  test.beforeEach(async ({ page }) => {
    await page.addInitScript(({ token, mode }) => {
      localStorage.setItem('ipc_v3_token', token);
      localStorage.setItem(
        'ipc_v3_user',
        JSON.stringify({
          userId: '10000000-0000-0000-0000-000000000001',
          username: 'admin',
          fullName: 'Admin User',
          roleCode: 'ADMIN',
          roleName: 'Admin',
          isActive: true,
          isAdminFullAccess: true,
          permissions: ['*'],
        })
      );
      localStorage.setItem('ipc_v3_mode', mode);
    }, { token: authToken, mode: serverMode });
  });

  // Test 1: Real Login Flow via UI Form into running Backend & Database
  test('Live Auth: User logs in with real credentials and receives valid JWT token', async ({ page }) => {
    // Clear storage to test clean login form
    await page.addInitScript(() => {
      localStorage.clear();
    });

    await page.goto('/login');
    await expect(page.getByRole('heading', { name: 'IPC MANAGEMENT' })).toBeVisible();

    const usernameInput = page.getByRole('textbox', { name: 'Tên đăng nhập' });
    const passwordInput = page.locator('input[type="password"]');

    await expect(usernameInput).toHaveValue('');
    await expect(passwordInput).toHaveValue('');

    await usernameInput.fill('admin');
    await passwordInput.fill('Admin@123456');

    const submitBtn = page.getByRole('button', { name: 'Đăng nhập vào hệ thống' });
    await submitBtn.click();

    if (serverMode === 'MATERIAL_RECONCILIATION') {
      await expect(page).toHaveURL('/', { timeout: 15_000 });
      await expect(page.getByRole('heading', { name: 'Bàn điều hành đối soát' })).toBeVisible();
    } else {
      await expect(page).toHaveURL('/', { timeout: 15_000 });
      await expect(page.getByRole('heading', { name: 'Bàn điều hành hôm nay' })).toBeVisible();
    }

    const token = await page.evaluate(() => localStorage.getItem('ipc_v3_token'));
    expect(token).toBeTruthy();
    expect(token).toMatch(/^eyJ/);
  });

  // Test 2: Live 3-Zone Geometry Audit (Pixel measurement)
  test('Live Geometry: Physical pixel measurement of 3-Zone layout matches design contracts', async ({ page }) => {
    await page.goto('/admin-data');
    await expect(page.getByRole('heading', { name: 'Quản trị dữ liệu & Danh mục' })).toBeVisible();

    // Zone 1: WorkspaceHeader height must be exactly 56px (h-14)
    const header = page.locator('header.h-14');
    await expect(header).toBeVisible();
    const headerBox = await header.boundingBox();
    expect(headerBox?.height).toBeCloseTo(56, 1);

    // Zone 2: TelemetrySubbar height must be exactly 44px (h-11)
    const subbar = page.locator('div.h-11');
    await expect(subbar).toBeVisible();
    const subbarBox = await subbar.boundingBox();
    expect(subbarBox?.height).toBeCloseTo(44, 1);

    // Zone 3: DataGrid table headers must be sticky (frozen header Rule T7)
    const stickyThead = page.locator('thead.sticky');
    await expect(stickyThead).toBeVisible();
  });

  // Test 3: Live Mode Surface & Operational Settings Verification
  test('Live Mode: Advanced Settings renders real server mode and governs Reconciliation access', async ({ page }) => {
    await page.goto('/settings/advanced?view=mode');
    await expect(page.getByRole('heading', { name: 'Cấu hình hệ thống & Vận hành' })).toBeVisible();
    await expect(page.getByText('Thiết lập Chế độ Vận hành')).toBeVisible();

    await page.goto('/reconciliation');
    if (serverMode === 'MATERIAL_RECONCILIATION') {
      await expect(page.getByRole('heading', { name: 'Đối soát nguyên liệu' })).toBeVisible();
    } else {
      await expect(page).toHaveURL(/\/forbidden/);
    }
  });

  // Test 5: Live Primary Work Object vs Sub-Tab Navigation Audit
  test('Live Navigation: Primary work objects possess unique URL leaves on Sidebar v2', async ({ page }) => {
    const landing = serverMode === 'MATERIAL_RECONCILIATION' ? '/weekly-menu?view=mrx-batch' : '/';
    await page.goto(landing);

    const sidebar = page.locator('aside');
    await expect(sidebar).toBeVisible();

    if (serverMode === 'MATERIAL_RECONCILIATION') {
      // Check MRX Weekly Menu leaves (auto-expanded since we are on weekly-menu)
      await expect(sidebar.getByRole('link', { name: 'Chuẩn bị lô đối soát' })).toBeVisible();

      // Expand and check MRX Warehouse leaves
      await sidebar.getByRole('button', { name: 'Kho nguyên liệu' }).click();
      await expect(sidebar.getByRole('link', { name: /Xuất kho định lượng ngày|Định lượng xuất theo ngày/ })).toBeVisible();
      await expect(sidebar.getByRole('link', { name: 'Chuẩn bị và xuất Excel', exact: true })).toBeVisible();
      await expect(sidebar.getByRole('link', { name: /Lịch sử thay đổi nguồn/ })).toBeVisible();

      // Expand and check Reconciliation leaves
      await sidebar.getByRole('button', { name: 'Đối soát nguyên liệu' }).click();
      await expect(sidebar.getByRole('link', { name: 'Rà soát dòng ngày' })).toBeVisible();
    } else {
      // Check Weekly Menu leaves
      await expect(sidebar.getByRole('link', { name: 'Kế hoạch tuần' })).toBeVisible();
      await expect(sidebar.getByRole('link', { name: 'Bàn giao nguyên liệu' })).toBeVisible();
      await expect(sidebar.getByRole('link', { name: 'Kế hoạch sản xuất' }).first()).toBeVisible();
      await expect(sidebar.getByRole('link', { name: 'Giá vốn & Định mức BOM' })).toBeVisible();

      // Check Warehouse leaves
      await expect(sidebar.getByRole('link', { name: 'Phiếu xuất kho' })).toBeVisible();
      await expect(sidebar.getByRole('link', { name: 'Phiếu nhập kho' })).toBeVisible();
      await expect(sidebar.getByRole('link', { name: 'Tồn kho hiện tại' }).first()).toBeVisible();
    }

    // Check Admin leaves (always SHARED)
    await sidebar.getByRole('button', { name: 'Quản trị hệ thống' }).click();
    await expect(sidebar.getByRole('link', { name: 'Danh mục nguyên liệu' })).toBeVisible();
    await expect(sidebar.getByRole('link', { name: 'Danh mục món ăn' })).toBeVisible();
  });
});
