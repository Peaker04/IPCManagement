import { expect, test } from '@playwright/test';
import { MOCK_RECONCILIATION_BATCH_DTO } from '../../src/test/fixtures';

for (const width of [390, 834, 1024, 1440]) {
  test.describe(`Nhật ký MRX ${width}px`, () => {
    test.use({ viewport: { width, height: 900 }, hasTouch: width < 1000 });

    test('keeps batch, issue detail, search and export on the correct scope', async ({ page }) => {
      const batch = MOCK_RECONCILIATION_BATCH_DTO;
      const next = { ...batch, batchId: 'audit-next-batch' };
      const catalog = Promise.withResolvers<void>();
      const nextReport = Promise.withResolvers<void>();
      const auditReads: Array<string | null> = [];
      const actor = 'Admin User';
      const reason = 'Tăng suất ăn đột xuất';
      const created = {
        auditId: 'audit-created', changedAt: '2026-09-13T05:57:00Z', changedBy: actor,
        businessArea: 'Lifecycle', entityName: 'InventoryIssue', entityId: batch.batchId,
        fieldName: 'Transition', oldValue: 'IN_PROGRESS', newValue: 'SUPPLEMENTAL_ISSUED',
        reason: 'Tạo phiếu xuất thêm ISS-ONE cho lô đối chiếu.',
      };
      const quantities = {
        ...created, auditId: 'audit-line', businessArea: 'Inventory', entityName: 'InventoryIssueLine',
        entityId: 'issue-line-1', fieldName: 'IssuedQty', oldValue: '796.03236', newValue: '0.38793',
        ingredientName: 'Gạo', ingredientCode: 'GAO', unitName: 'kg', reason,
      };
      const report = {
        rows: [created], totalCount: 1,
        issueGroups: [{ summaryAuditId: created.auditId, issueId: 'issue-1', issueCode: 'ISS-ONE', issueDate: '2026-09-21',
          lineCount: 2, events: [created, quantities, { ...quantities, auditId: 'audit-line-2', entityId: 'issue-line-2',
            ingredientName: 'Muối', ingredientCode: 'MUOI', oldValue: '10', newValue: '0.1' }] }],
      };

      await page.addInitScript(() => {
        localStorage.setItem('ipc_v3_token', 'isolated-audit-fixture');
        localStorage.setItem('ipc_v3_mode', 'MATERIAL_RECONCILIATION');
        localStorage.setItem('ipc_v3_user', JSON.stringify({ userId: 'fixture-user', username: 'admin', fullName: 'Admin User',
          roleCode: 'ADMIN', roleName: 'Admin', isActive: true, isAdminFullAccess: true, permissions: ['*'] }));
      });
      await page.route(url => url.pathname.startsWith('/api/'), async route => {
        const url = new URL(route.request().url());
        let data: unknown;
        if (url.pathname.endsWith('/system-operation-mode')) data = { mode: 'MATERIAL_RECONCILIATION', label: 'Đối soát MRX',
          version: 1, updatedAt: batch.createdAt, reasonRequired: false, capabilities: { navigation: [], pageTabs: {} } };
        else if (url.pathname.endsWith('/coordination/customers')) data = [{ customerId: batch.customerId, customerCode: batch.customerCode, customerName: batch.customerName }];
        else if (url.pathname.endsWith('/batches')) {
          await catalog.promise;
          data = { items: [batch, next], pageNumber: 1, pageSize: 5, totalCount: 2, totalPages: 1, hasPrev: false, hasNext: false };
        } else if (url.pathname.endsWith('/reports/audit-trail')) {
          const batchId = url.searchParams.get('batchId');
          auditReads.push(batchId);
          if (batchId === next.batchId) await nextReport.promise;
          data = batchId === batch.batchId ? report : { rows: [], totalCount: 0, issueGroups: [] };
        } else if (url.pathname.endsWith('/reports/source-changes')) {
          data = { items: [{ changeId: 'source-1', changedAt: created.changedAt, actor, businessArea: 'Coordination',
            entityName: 'MealQuantityPlan', entityId: 'plan-1', fieldName: 'QuickCompleteServings',
            oldValue: null, newValue: '2026-09-21|MORNING|844', reason: 'Cập nhật số suất' }],
          totalCount: 1, pageNumber: 1, pageSize: 50, totalPages: 1, hasPrev: false, hasNext: false };
        } else if (url.pathname.endsWith('/reports/audit-trail/xlsx')) {
          return route.fulfill({ contentType: 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet', body: 'test response' });
        } else return route.fulfill({ status: 403, json: { success: false, message: 'Endpoint ngoài phạm vi kiểm thử.' } });
        return route.fulfill({ json: { success: true, data } });
      });

      try {
        await page.goto(`/reconciliation?view=audit&batchId=${batch.batchId}&date=${batch.weekStartDate}`);
        const exportButton = page.getByRole('button', { name: 'Xuất Excel toàn bộ nhật ký lô' });
        const batchSelect = page.getByRole('combobox', { name: 'Chọn lô đối soát' });
        await expect(batchSelect).toBeDisabled();
        await expect(exportButton).toBeDisabled();
        expect(auditReads).toEqual([]);
        catalog.resolve();

        const row = page.getByRole('row', { name: /ISS-ONE/ });
        await expect(row).toHaveCount(1);
        await expect(row.getByText('2 dòng nguyên liệu')).toBeVisible();
        await expect(row.getByText(reason)).toBeVisible();
        const trigger = row.getByRole('button', { name: 'Chi tiết' });
        await expect(row.getByRole('cell').last().getByRole('button', { name: 'Chi tiết' })).toBeVisible();
        await expect(page.getByRole('columnheader').last()).toHaveText('Thao tác');
        await expect(trigger).toBeInViewport({ ratio: 1 });
        if (width < 1000) expect((await trigger.boundingBox())?.height).toBeGreaterThanOrEqual(44);
        const tabs = page.getByRole('tablist', { name: 'Nhóm nhật ký kiểm toán' });
        await expect(tabs).toHaveCSS('border-top-width', '1px');
        for (const tab of await tabs.getByRole('tab').all()) await expect(tab).toHaveCSS('border-top-width', '0px');
        await page.screenshot({ path: test.info().outputPath('nhat-ky-lo.png') });
        await trigger.click();
        const dialog = page.getByRole('dialog', { name: 'Phiếu xuất kho ISS-ONE' });
        await expect(dialog.getByText('Định lượng theo nguồn').first()).toBeVisible();
        await expect(dialog.getByText('796,03236 kg')).toBeVisible();
        await expect(dialog.getByText('0,38793 kg')).toBeVisible();
        await expect(dialog.getByText('Muối')).toBeVisible();
        await page.screenshot({ path: test.info().outputPath('chi-tiet-phieu.png') });
        await page.keyboard.press('Escape');
        await expect(dialog).toHaveCount(0);
        await expect(trigger).toBeFocused();

        await tabs.getByRole('tab', { name: 'Nhật ký lô', selected: true }).focus();
        await page.keyboard.press('ArrowRight');
        await expect(tabs.getByRole('tab', { name: /Nguồn & BOM/, selected: true })).toBeFocused();
        await expect(page.getByText('21/09/2026 · Ca sáng · 844 suất')).toBeVisible();
        const filtered = page.waitForResponse(response => new URL(response.url()).searchParams.get('searchKeyword') === 'ca sang');
        await page.getByRole('searchbox', { name: 'Tìm trong lịch sử nguồn và BOM' }).fill('ca sang');
        await filtered;
        await expect(exportButton).toBeEnabled();
        const request = page.waitForRequest(url => url.url().includes('/reports/audit-trail/xlsx'));
        await exportButton.click();
        const exportParams = new URL((await request).url()).searchParams;
        expect(exportParams.get('batchId')).toBe(batch.batchId);
        expect(exportParams.has('search')).toBe(false);

        await tabs.getByRole('tab', { name: 'Nhật ký lô' }).click();
        await expect(row).toBeVisible();
        await batchSelect.selectOption(next.batchId);
        await expect.poll(() => auditReads.includes(next.batchId)).toBe(true);
        await expect(row).toHaveCount(0);
        await expect(exportButton).toBeDisabled();
        nextReport.resolve();
        await expect(page.getByText('Chưa có nhật ký kiểm toán nào cho phạm vi này.')).toBeVisible();
      } finally {
        catalog.resolve();
        nextReport.resolve();
      }
    });
  });
}
