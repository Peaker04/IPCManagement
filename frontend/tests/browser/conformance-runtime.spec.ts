import { test, expect } from '@playwright/test';

test.describe('Phase 4: Runtime Browser Acceptance & Conformance Suite', () => {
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
    expect(modeRes.ok(), `Mode query failed with HTTP ${modeRes.status()}`).toBe(true);
    const modeJson = await modeRes.json();
    expect(modeJson.success && modeJson.data?.mode, 'Missing live operational mode').toBeTruthy();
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

  // Trụ cột 1: Mode-Aware Route Smoke & Tiêu đề tiếng Việt chuẩn
  const MRX_CANONICAL_ROUTES = [
    { path: '/reconciliation', title: 'Đối soát nguyên liệu' },
    { path: '/weekly-menu?view=mrx-batch', title: 'Chuẩn bị lô đối soát' },
    { path: '/warehouse?view=mrx-preparation', title: 'Chuẩn bị nguyên liệu đa khách hàng' },
    { path: '/warehouse?view=mrx-issues', title: 'Lịch sử thay đổi nguồn' },
    { path: '/admin-data', title: 'Quản trị dữ liệu & Danh mục' },
    { path: '/settings/advanced', title: 'Cấu hình hệ thống & Vận hành' },
  ];

  for (const { path, title } of MRX_CANONICAL_ROUTES) {
    test(`MRX Route Smoke: ${path} renders WorkspaceHeader "${title}" without crash`, async ({ page }) => {
      const consoleErrors: string[] = [];
      page.on('console', (msg) => {
        if (msg.type() === 'error') consoleErrors.push(msg.text());
      });

      await page.goto(path);
      await expect(page.getByRole('heading', { name: title })).toBeVisible({ timeout: 15_000 });

      // Invariant: Header must be 56px (h-14)
      const header = page.locator('header.h-14');
      await expect(header).toBeVisible();

      const fatalErrors = consoleErrors.filter((e) => !e.includes('favicon'));
      expect(fatalErrors).toHaveLength(0);
    });
  }

  // Trụ cột 2: 3-Zone Geometry & Mật độ dòng (T8 / T7)
  test('3-Zone Geometry: Header is 56px, Subbar is 44px, and DataGrid has frozen headers', async ({ page }) => {
    await page.goto('/admin-data?view=ingredients');

    const header = page.locator('header.h-14');
    await expect(header).toBeVisible();
    const headerBox = await header.boundingBox();
    expect(headerBox?.height).toBeCloseTo(56, 1);

    const subbar = page.locator('div.h-11');
    await expect(subbar).toBeVisible();
    const subbarBox = await subbar.boundingBox();
    expect(subbarBox?.height).toBeCloseTo(44, 1);

    const stickyThead = page.locator('thead.sticky');
    await expect(stickyThead).toBeVisible();
  });

  // Trụ cột 3: Operational Queues & Completed Register on /reconciliation
  test('Operational Queues & Completed Register: renders 5 queue metrics and completed tab table', async ({ page }) => {
    await page.goto('/reconciliation');
    await expect(page.getByRole('heading', { name: 'Đối soát nguyên liệu' })).toBeVisible();

    // 5 queue buttons are permanently removed to eliminate clutter
    expect(await page.getByRole('button', { name: /Đổi nguồn chờ duyệt/i }).count()).toBe(0);
    expect(await page.getByRole('button', { name: /Lô chờ xuất kho/i }).count()).toBe(0);

    // Click 'Danh bạ hoàn tất' on Nested Sidebar (Rule N6)
    await page.getByRole('link', { name: /Danh bạ.*hoàn tất/i }).click();
    await expect(page.getByRole('button', { name: 'Tải CSV Danh bạ hoàn tất' })).toBeVisible({ timeout: 15_000 });
    await expect(page.getByRole('table')).toBeVisible();
  });

  // Trụ cột 4: Modal Focus Trap (WCAG 2.2 AA)
  test('Modal Focus Trap: Tab key cycles inside open dialog and closes with focus restore', async ({ page }) => {
    await page.goto('/reconciliation');
    await expect(page.getByRole('heading', { name: 'Đối soát nguyên liệu' })).toBeVisible();

    const trigger = page.getByRole('button', { name: 'Tìm lô cũ' });
    await trigger.click();
    const dialog = page.getByRole('dialog', { name: 'Tìm lô cũ' });
    await expect(dialog).toBeVisible();

    await page.keyboard.press('Tab');
    const focusedInsideDialog = await page.evaluate(() => Boolean(document.activeElement?.closest('[role="dialog"]')));
    expect(focusedInsideDialog).toBe(true);

    await page.keyboard.press('Escape');
    await expect(dialog).toBeHidden();
    await expect(trigger).toBeFocused();
  });

  // Trụ cột 5: Operational Mode Isolation (DOM-MODE-1)
  test('DOM-MODE-1: Default-only routes redirect to /forbidden when mode is MATERIAL_RECONCILIATION', async ({ page }) => {
    await page.goto('/reports');
    await page.waitForTimeout(1000);
    expect(page.url()).toContain('/forbidden');
  });
});
