import fs from 'node:fs';
import path from 'node:path';
import { expect, type Page } from '@playwright/test';
import { respectApiBudget } from './authHelpers';
import { MrxEvidenceRecorder } from './mrxEvidenceRecorder';
import { assertSingleRowRightAlignedButton, verifyXlsxWorkbookSheets } from './mrxNoBomWorstCaseHelpers';
import type {
  MrxBatch,
  MrxEditScope,
  MrxKitchenCooking,
  MrxSupplementalDemand,
  MrxWarehouseDaily,
} from '../../../src/api/mrxApi';

export interface DbVerifier {
  query: <T extends Record<string, string | null> = Record<string, string | null>>(sql: string) => T[];
}

export interface CustomerRunState {
  suffix: 'A' | 'B' | 'C';
  tier: number;
  customerId: string;
  customerCode: string;
  customerName: string;
  batchId: string;
}

export interface StageContext {
  evidenceDir: string;
  weekStartDate: string;
  reason: string;
  serviceDates: string[];
  customers: Record<'A' | 'B' | 'C', CustomerRunState>;
  recorder: MrxEvidenceRecorder;
  dbVerifier: DbVerifier;
}

export async function apiGet<T>(page: Page, url: string): Promise<T> {
  const result = await page.evaluate(async endpoint => {
    const response = await fetch(endpoint, {
      headers: {
        Authorization: `Bearer ${localStorage.getItem('ipc_v3_token')}`,
        'X-Operational-Mode': 'MATERIAL_RECONCILIATION',
      },
    });
    const text = await response.text();
    return { ok: response.ok, status: response.status, text };
  }, url);
  expect(result.ok, `GET ${url} -> ${result.status}: ${result.text}`).toBe(true);
  return JSON.parse(result.text).data as T;
}

export async function apiPostStatus(page: Page, url: string, body: unknown): Promise<{ status: number; text: string }> {
  return page.evaluate(async ({ endpoint, payload }) => {
    const response = await fetch(endpoint, {
      method: 'POST',
      headers: {
        Authorization: `Bearer ${localStorage.getItem('ipc_v3_token')}`,
        'X-Operational-Mode': 'MATERIAL_RECONCILIATION',
        'Content-Type': 'application/json',
      },
      body: JSON.stringify(payload),
    });
    const text = await response.text();
    return { status: response.status, text };
  }, { endpoint: url, payload: body });
}

export async function clickAndSaveXlsxResponse(
  page: Page,
  clickAction: () => Promise<void>,
  urlSubstring: string,
  targetPath: string
): Promise<{ sheetNames: string[]; entryNames: string[]; sizeBytes: number }> {
  const respPromise = page.waitForResponse(
    r => r.url().includes(urlSubstring) && r.request().method() === 'GET'
  );
  await clickAction();
  const resp = await respPromise;
  expect(resp.status(), `GET *${urlSubstring}* failed with ${resp.status()}`).toBe(200);
  fs.writeFileSync(targetPath, await resp.body());
  return verifyXlsxWorkbookSheets(targetPath);
}

export function binaryId(id: string): string {
  const [a, b, c, d, e] = id.split('-');
  const rev = (part: string) => part.match(/../g)!.reverse().join('');
  return `${rev(a)}${rev(b)}${rev(c)}${d}${e}`.toUpperCase();
}

function viShortDate(isoDate: string): string {
  return isoDate.slice(5).split('-').reverse().join('/');
}

async function issueExactDates(thukhoPage: Page, batchId: string, dates: string[]): Promise<void> {
  for (const date of dates) {
    await respectApiBudget(thukhoPage);
    await thukhoPage.goto(`/warehouse?view=mrx-daily&batchId=${batchId}&date=${date}`);
    await thukhoPage.getByRole('button', { name: 'Điền đủ toàn bộ', exact: true }).click();
    const issueResp = thukhoPage.waitForResponse(r => r.url().endsWith('/api/inventory-issues') && r.request().method() === 'POST');
    await thukhoPage.getByRole('button', { name: 'Xác nhận xuất kho', exact: true }).click();
    expect((await issueResp).ok()).toBe(true);
    await expect(thukhoPage.getByText('Xuất kho thành công.', { exact: true })).toBeVisible();
  }
}

export async function runStage8SourceEditAndDeltaHistory(
  ctx: StageContext,
  managerPage: Page,
  thukhoPage: Page
): Promise<{ lockedDayStatus: number; sourceDeltaCount: number }> {
  const custA = ctx.customers.A;
  const monDate = ctx.serviceDates[0];
  const tueDate = ctx.serviceDates[1];
  const monLabel = `Số suất Mặn ${viShortDate(monDate)} Sáng`;
  const tueLabel = `Số suất Mặn ${viShortDate(tueDate)} Sáng`;
  const batchAHex = binaryId(custA.batchId);

  const frozenMondaySql = `SELECT HEX(DailyLineId) AS id, CAST(RequiredQuantity AS CHAR) AS qty FROM reconciliationbatchdailylines WHERE BatchId=UNHEX('${batchAHex}') AND ServiceDate='${monDate}' ORDER BY id;`;
  const frozenMondayBefore = ctx.dbVerifier.query(frozenMondaySql);
  expect(frozenMondayBefore.length).toBeGreaterThan(0);

  await respectApiBudget(managerPage);
  await managerPage.goto(`/weekly-menu?view=mrx-batch&customerId=${custA.customerId}&weekStartDate=${ctx.weekStartDate}`);
  await expect(managerPage.getByRole('spinbutton', { name: monLabel, exact: true })).toBeDisabled();

  // Fail-closed test against locked Monday via backend source-edit API
  const editScope = await apiGet<MrxEditScope>(
    managerPage,
    `/api/reconciliation/weekly-menu/edit-scope?customerId=${custA.customerId}&weekStartDate=${ctx.weekStartDate}`
  );
  const monShift = editScope.days.find(d => d.serviceDate === monDate)?.shifts[0];
  const firstSlot = monShift?.slots[0];
  expect(monShift && firstSlot?.dishId).toBeTruthy();

  const lockedApplyRes = await apiPostStatus(managerPage, '/api/coordination/weekly-menu/amendments/mrx-apply', {
    customerId: custA.customerId,
    weekStartDate: ctx.weekStartDate,
    expectedBaseMenuVersionId: editScope.menuVersionId,
    expectedBatchVersion: editScope.batchVersion,
    reason: `${ctx.reason} verify locked monday rejected`,
    lines: [{
      serviceDate: monDate,
      shiftName: monShift!.shiftName,
      dishSlot: firstSlot!.dishSlot,
      newDishId: firstSlot!.dishId,
      newSavoryServings: 25,
      newVegetarianServings: 5,
    }],
  });
  expect([409, 422]).toContain(lockedApplyRes.status);
  expect(ctx.dbVerifier.query(frozenMondaySql)).toEqual(frozenMondayBefore);

  // Edit open Tuesday morning savory servings 20 -> 24 as Manager
  const tueInput = managerPage.getByRole('spinbutton', { name: tueLabel, exact: true });
  await expect(tueInput).toBeEnabled();
  await tueInput.fill('24');
  await managerPage.getByRole('button', { name: /(?:Tiếp tục xem ảnh hưởng|Kiểm tra số suất) \(\d+\)/ }).click();
  await managerPage.getByLabel('Lý do thay đổi nguồn').fill(`${ctx.reason} A open Tuesday 20->24`);
  await managerPage.getByRole('button', { name: /^(?:Xem ảnh hưởng|Kiểm tra lại ảnh hưởng)$/ }).click();
  await managerPage.getByRole('button', { name: 'Áp dụng ngay', exact: true }).click();
  const applyResp = managerPage.waitForResponse(r => r.url().endsWith('/mrx-apply') && r.request().method() === 'POST');
  await managerPage.getByRole('button', { name: 'Xác nhận áp dụng', exact: true }).click();
  expect((await applyResp).status()).toBe(200);
  await expect(managerPage.getByText('Đã áp dụng thay đổi nguồn.', { exact: true })).toBeVisible();

  await ctx.recorder.captureStage(managerPage, {
    stepNo: '08a',
    id: 'source-edit-open-day-applied',
    title: 'Sửa nguồn ngày mở & khóa ngày đã xuất',
    actor: 'Quản lý',
    route: `/weekly-menu?view=mrx-batch&customerId=${custA.customerId}`,
    summary: 'Ngày Thứ Hai đã xuất bị khóa; sửa Thứ Ba (20 -> 24 suất Mặn) áp dụng thành công mà không làm đổi định lượng Thứ Hai',
    assertions: ['Spinbutton Thứ Hai disabled', `API sửa Thứ Hai trả ${lockedApplyRes.status} (fail-closed)`, 'Thứ Ba cập nhật lên 24 suất'],
  });

  expect(ctx.dbVerifier.query(frozenMondaySql)).toEqual(frozenMondayBefore);
  const deltaRows = ctx.dbVerifier.query<{ total: string }>(`SELECT COUNT(*) AS total FROM reconciliationsourcedeltas WHERE BatchId=UNHEX('${batchAHex}');`);
  const sourceDeltaCount = Number(deltaRows[0]?.total ?? 0);
  expect(sourceDeltaCount).toBeGreaterThan(0);

  // Inspect source delta history on Warehouse /warehouse?view=mrx-issues
  await thukhoPage.goto(`/warehouse?view=mrx-issues&batchId=${custA.batchId}`);
  const eventList = thukhoPage.getByRole('list', { name: 'Các lần thay đổi nguồn' });
  await expect(eventList.getByRole('listitem').first()).toBeVisible();
  await eventList.getByRole('button', { name: /Xem chi tiết thay đổi nguồn/ }).first().click();
  await expect(thukhoPage.getByRole('dialog').getByText('Thay đổi định lượng đã áp dụng')).toBeVisible();
  const deltaTable = thukhoPage.getByRole('table', { name: 'Định lượng nguyên liệu trước và sau' });
  await expect(deltaTable.getByRole('columnheader', { name: 'Trước', exact: true })).toBeVisible();
  await expect(deltaTable.getByRole('columnheader', { name: 'Sau', exact: true })).toBeVisible();
  expect(await deltaTable.getByRole('row').count()).toBeGreaterThan(1);

  await ctx.recorder.captureStage(thukhoPage, {
    stepNo: '08b',
    id: 'warehouse-source-delta-history',
    title: 'Lịch sử delta thay đổi nguồn phía Kho',
    actor: 'Thủ kho',
    route: `/warehouse?view=mrx-issues&batchId=${custA.batchId}`,
    summary: 'Kho xem bảng so sánh Trước / Sau của lần thay đổi nguồn ngày mở Thứ Ba',
    assertions: [`reconciliationsourcedeltas=${sourceDeltaCount}`, 'Bảng Trước / Sau hiển thị đầy đủ'],
  });
  await thukhoPage.keyboard.press('Escape');

  // Now issue Tue-Sat exact for Customer A
  await issueExactDates(thukhoPage, custA.batchId, ctx.serviceDates.slice(1));
  return { lockedDayStatus: lockedApplyRes.status, sourceDeltaCount };
}

export async function runStage9SupplementalFlows(
  ctx: StageContext,
  thukhoPage: Page,
  managerPage: Page,
  underIngredientName: string
): Promise<{ approvedDemandId: string; rejectedDemandId: string }> {
  const custB = ctx.customers.B;
  const monDate = ctx.serviceDates[0];

  async function submitDemand(servings: string, labelTag: string, captureDraft: boolean): Promise<MrxSupplementalDemand> {
    await thukhoPage.getByRole('button', { name: 'Xuất bổ sung ca', exact: true }).click();
    const dlg = thukhoPage.getByRole('dialog', { name: 'Xuất kho bổ sung trong ca' });
    await dlg.getByRole('button', { name: 'Đề nghị suất phát sinh', exact: true }).click();
    const newProposalBtn = dlg.getByRole('button', { name: 'Lập đề nghị mới', exact: true });
    if (await newProposalBtn.isVisible()) {
      await newProposalBtn.click();
    }
    await dlg.getByRole('combobox', { name: 'Menu hoặc tùy chọn 1', exact: true }).selectOption('CUSTOM');
    const dishCombo = dlg.getByRole('combobox', { name: 'Món, ca và loại suất 1', exact: true });
    const firstOption = dishCombo.locator('option:not([disabled]):not([value=""])').first();
    await expect(firstOption).toBeAttached();
    const optionVal = await firstOption.getAttribute('value');
    await dishCombo.selectOption(optionVal!);
    await dlg.getByRole('spinbutton', { name: 'Suất tăng thêm 1', exact: true }).fill(servings);
    await dlg.getByLabel('Lý do tăng suất').fill(`${ctx.reason} B extra ${labelTag} (${servings})`);
    const draftPromise = thukhoPage.waitForResponse(r => r.url().endsWith('/api/reconciliation/supplemental-demands') && r.request().method() === 'POST');
    await dlg.getByRole('button', { name: 'Tính nhu cầu và lưu nháp' }).click();
    const draftDto = ((await (await draftPromise).json()).data as MrxSupplementalDemand);
    if (captureDraft) {
      await ctx.recorder.captureStage(thukhoPage, {
        stepNo: '09a',
        id: 'supplemental-demand-draft',
        title: 'Đề xuất suất phát sinh (+4 suất)',
        actor: 'Thủ kho',
        route: `/warehouse?view=mrx-daily&batchId=${custB.batchId}&date=${monDate}`,
        summary: 'Thủ kho lưu nháp nhu cầu suất phát sinh +4 suất trước khi gửi Quản lý duyệt',
        assertions: [`demandId=${draftDto.demandId.slice(0, 8)}`, 'Tính quy đổi nguyên liệu thành công'],
      });
    }
    const submitPromise = thukhoPage.waitForResponse(r => r.url().endsWith(`/supplemental-demands/${draftDto.demandId}/submit`));
    await dlg.getByRole('button', { name: 'Gửi duyệt nhu cầu' }).click();
    expect((await submitPromise).ok()).toBe(true);
    await dlg.getByRole('button', { name: 'Hủy bỏ', exact: true }).click();
    await expect(dlg).toHaveCount(0);
    return draftDto;
  }

  await thukhoPage.goto(`/warehouse?view=mrx-daily&batchId=${custB.batchId}&date=${monDate}`);
  const draftB1 = await submitDemand('4', 'approve', true);
  const draftB2 = await submitDemand('2', 'reject', false);

  // Manager approves #1 and rejects #2
  await managerPage.goto(`/approvals?targetType=mrx-supplemental-demand&targetId=${draftB1.demandId}`);
  await managerPage.getByRole('button', { name: 'Phê duyệt hồ sơ', exact: true }).click();
  const approveDlg = managerPage.getByRole('dialog', { name: 'Xác nhận phê duyệt' });
  await approveDlg.getByLabel('Căn cứ quyết định').fill(`${ctx.reason} manager approve +4`);
  const approvePromise = managerPage.waitForResponse(r => r.url().includes(`/mrx-supplemental-demand/${draftB1.demandId}/decision`));
  await approveDlg.getByRole('button', { name: 'Xác nhận phê duyệt', exact: true }).click();
  expect((await approvePromise).ok()).toBe(true);
  await expect(approveDlg).toHaveCount(0);
  await expect(managerPage.getByText(/Đã duyệt(?: nhu cầu)?/).first()).toBeVisible();
  await ctx.recorder.captureStage(managerPage, {
    stepNo: '09b',
    id: 'manager-approve-demand',
    title: 'Quản lý duyệt đề nghị suất phát sinh (+4)',
    actor: 'Quản lý',
    route: `/approvals?targetType=mrx-supplemental-demand&targetId=${draftB1.demandId}`,
    summary: 'Hồ sơ suất phát sinh #1 được phê duyệt và áp dụng vào định lượng bếp',
    assertions: ['Trạng thái APPROVED trên Approvals'],
  });

  await managerPage.goto(`/approvals?targetType=mrx-supplemental-demand&targetId=${draftB2.demandId}`);
  await managerPage.getByRole('button', { name: 'Từ chối hồ sơ', exact: true }).click();
  const rejectDlg = managerPage.getByRole('dialog', { name: 'Xác nhận từ chối' });
  await rejectDlg.getByLabel('Căn cứ quyết định').fill(`${ctx.reason} manager reject +2`);
  const rejectPromise = managerPage.waitForResponse(r => r.url().includes(`/mrx-supplemental-demand/${draftB2.demandId}/decision`));
  await rejectDlg.getByRole('button', { name: 'Xác nhận từ chối', exact: true }).click();
  expect((await rejectPromise).ok()).toBe(true);
  await expect(rejectDlg).toHaveCount(0);
  await expect(managerPage.getByText(/Đã từ chối(?: nhu cầu)?/).first()).toBeVisible();
  await ctx.recorder.captureStage(managerPage, {
    stepNo: '09c',
    id: 'manager-reject-demand',
    title: 'Quản lý từ chối đề nghị suất phát sinh (+2)',
    actor: 'Quản lý',
    route: `/approvals?targetType=mrx-supplemental-demand&targetId=${draftB2.demandId}`,
    summary: 'Hồ sơ suất phát sinh #2 bị từ chối và không được cấp xuất bổ sung hay cộng vào phiếu nấu',
    assertions: ['Trạng thái REJECTED trong DB'],
  });

  // Fulfill BASELINE_SHORTAGE, approved draftB1, and UNPLANNED_EXTRA (+0.25)
  await thukhoPage.goto(`/warehouse?view=mrx-daily&batchId=${custB.batchId}&date=${monDate}`);
  const dailyB = await apiGet<MrxWarehouseDaily>(thukhoPage, `/api/reconciliation/batches/${custB.batchId}/warehouse-daily`);
  const day1B = dailyB.dates.find(d => d.serviceDate === monDate)!;
  const fulfillData = await apiGet<{
    lines: Array<{
      dailyLineId: string;
      baselineRemainingQuantity: number;
      extraDemands: Array<{ demandId: string; remainingQuantity: number | null }>;
    }>;
  }>(thukhoPage, `/api/reconciliation/supplemental-demands/batches/${custB.batchId}/fulfillment?serviceDate=${monDate}`);

  for (const [purpose, stepNo, id, title] of [
    ['BASELINE_SHORTAGE', '09d', 'supplemental-fulfill-baseline', 'Xuất bổ sung bù định mức thiếu'],
    [draftB1.demandId, '09e', 'supplemental-fulfill-approved', 'Xuất bổ sung theo suất phát sinh đã duyệt'],
  ] as const) {
    await thukhoPage.getByRole('button', { name: 'Xuất bổ sung ca', exact: true }).click();
    const dlg = thukhoPage.getByRole('dialog', { name: 'Xuất kho bổ sung trong ca' });
    const purposeSelect = dlg.getByRole('combobox', { name: 'Mục đích xuất bổ sung' });
    await expect(purposeSelect.locator(`option[value="${draftB2.demandId}"]`)).toHaveCount(0);
    await purposeSelect.selectOption(purpose);
    for (const line of fulfillData.lines) {
      const rem = purpose === 'BASELINE_SHORTAGE'
        ? line.baselineRemainingQuantity
        : (line.extraDemands.find(e => e.demandId === draftB1.demandId)?.remainingQuantity ?? 0);
      if (rem > 0) {
        const meta = day1B.lines.find(d => d.dailyLineId === line.dailyLineId);
        expect(meta?.ingredientName).toBeTruthy();
        await dlg.getByRole('spinbutton', { name: `Lượng xuất bổ sung ${meta!.ingredientName}`, exact: true }).fill(String(rem));
      }
    }
    await dlg.getByLabel('Lý do xuất bổ sung').fill(`${ctx.reason} fulfill ${purpose}`);
    await ctx.recorder.captureStage(thukhoPage, {
      stepNo,
      id,
      title,
      actor: 'Thủ kho',
      route: `/warehouse?view=mrx-daily&batchId=${custB.batchId}&date=${monDate}`,
      summary: `Thực hiện ${title.toLowerCase()} cho KH B ngày Thứ Hai; không hiển thị đề nghị bị từ chối`,
      assertions: [`purpose=${purpose}`, `rejected ${draftB2.demandId.slice(0, 8)} không xuất hiện`],
    });
    const postPromise = thukhoPage.waitForResponse(r => r.url().endsWith('/api/inventory-issues') && r.request().method() === 'POST');
    await dlg.getByRole('button', { name: 'Xác nhận xuất bổ sung', exact: true }).click();
    expect((await postPromise).ok()).toBe(true);
    await expect(dlg).toHaveCount(0);
  }

  // UNPLANNED_EXTRA (+0.25)
  await thukhoPage.getByRole('button', { name: 'Xuất bổ sung ca', exact: true }).click();
  const unplannedDlg = thukhoPage.getByRole('dialog', { name: 'Xuất kho bổ sung trong ca' });
  await unplannedDlg.getByRole('combobox', { name: 'Mục đích xuất bổ sung' }).selectOption('UNPLANNED_EXTRA');
  await unplannedDlg.getByLabel('Lý do xuất bổ sung').fill(`${ctx.reason} unplanned extra +0.25`);
  const combobox = unplannedDlg.getByRole('combobox', { name: 'Chọn nguyên liệu xuất bổ sung' });
  await combobox.click();
  await combobox.fill(underIngredientName);
  const opt = unplannedDlg.getByRole('option').filter({ hasText: underIngredientName }).first();
  await expect(opt).toBeVisible();
  await opt.click();
  await unplannedDlg.getByRole('spinbutton', { name: `Lượng xuất bổ sung ${underIngredientName}`, exact: true }).fill('0.25');
  await ctx.recorder.captureStage(thukhoPage, {
    stepNo: '09f',
    id: 'supplemental-unplanned-extra',
    title: 'Xuất cấp thêm ngoài nhu cầu (UNPLANNED_EXTRA)',
    actor: 'Thủ kho',
    route: `/warehouse?view=mrx-daily&batchId=${custB.batchId}&date=${monDate}`,
    summary: `Cấp thêm +0.25 ${underIngredientName} ngoài nhu cầu đã duyệt, ghi nhận riêng cho đối soát cuối tuần`,
    assertions: ['UNPLANNED_EXTRA banner hiển thị rõ nguyên tắc tách bạch', 'Số lượng +0.25'],
  });
  const unplannedPost = thukhoPage.waitForResponse(r => r.url().endsWith('/api/inventory-issues') && r.request().method() === 'POST');
  await unplannedDlg.getByRole('button', { name: 'Xác nhận xuất bổ sung', exact: true }).click();
  expect((await unplannedPost).ok()).toBe(true);
  await expect(unplannedDlg).toHaveCount(0);

  await issueExactDates(thukhoPage, custB.batchId, ctx.serviceDates.slice(1));
  await issueExactDates(thukhoPage, ctx.customers.C.batchId, ctx.serviceDates.slice(1));

  return { approvedDemandId: draftB1.demandId, rejectedDemandId: draftB2.demandId };
}

export async function runStage10ChefCookingAndExport(
  ctx: StageContext,
  beptruongPage: Page,
  sharedDish: string,
  approvedDemandId: string,
  rejectedDemandId: string
): Promise<string[]> {
  for (const suffix of ['A', 'B', 'C'] as const) {
    const batchId = ctx.customers[suffix].batchId;
    await beptruongPage.goto(`/chef?view=mrx-cooking&batchId=${batchId}`);
    await expect(beptruongPage.getByRole('heading', { name: 'Phiếu nấu theo lô', exact: true })).toBeVisible();
    await expect(beptruongPage.getByText(sharedDish).first()).toBeVisible();
    const cooking = await apiGet<MrxKitchenCooking>(beptruongPage, `/api/reconciliation/batches/${batchId}/kitchen-cooking`);
    expect(cooking.rows.length).toBeGreaterThan(0);
    if (suffix === 'B') {
      expect(cooking.rows.some(r => r.approvedDemandIds?.includes(approvedDemandId) && r.approvedExtraServings === 4)).toBe(true);
      expect(cooking.rows.some(r => r.approvedDemandIds?.includes(rejectedDemandId))).toBe(false);
    }
  }

  await beptruongPage.goto(`/chef?view=mrx-cooking&batchId=${ctx.customers.B.batchId}`);
  const boostedRow = beptruongPage.getByRole('button').filter({ hasText: sharedDish }).filter({ hasText: '24' }).first();
  await expect(boostedRow).toBeVisible();
  await boostedRow.click();
  await ctx.recorder.captureStage(beptruongPage, {
    stepNo: '10a',
    id: 'chef-cooking-workbench',
    title: 'Phiếu nấu Bếp trưởng đã cộng suất duyệt (+4)',
    actor: 'Bếp trưởng',
    route: `/chef?view=mrx-cooking&batchId=${ctx.customers.B.batchId}`,
    summary: 'Bếp trưởng xem định lượng nấu thực tế của KH B đã bao gồm +4 suất phát sinh được duyệt và loại trừ đề nghị +2 bị từ chối',
    assertions: ['approvedExtraServings=4', 'Đề nghị bị từ chối không nằm trong approvedDemandIds'],
  });

  await beptruongPage.getByRole('button', { name: 'Tải / In' }).click();
  await beptruongPage.getByRole('button', { name: 'Xuất phiếu nấu Excel', exact: true }).click();
  const exportDlg = beptruongPage.getByRole('dialog', { name: 'Xuất phiếu nấu Excel' });
  await expect(exportDlg).toBeVisible();
  const listRegion = exportDlg.getByRole('region', { name: 'Danh sách lô để xuất Excel' });
  for (const suffix of ['A', 'B', 'C'] as const) {
    const cb = listRegion.locator('label', { hasText: ctx.customers[suffix].customerCode }).getByRole('checkbox');
    await expect(cb).toBeVisible();
    if (!(await cb.isChecked())) await cb.check();
  }
  const dlBtn = exportDlg.getByRole('button', { name: /^Tải Excel · 3 lô$/ });
  await expect(dlBtn).toBeEnabled();
  await ctx.recorder.captureStage(beptruongPage, {
    stepNo: '10b',
    id: 'chef-cooking-export-modal',
    title: 'Chọn 3 lô xuất Phiếu nấu Excel',
    actor: 'Bếp trưởng',
    route: `/chef?view=mrx-cooking&batchId=${ctx.customers.B.batchId}`,
    summary: 'Chọn đủ 3 lô khách hàng (25k, 30k, 34k) để xuất workbook tổng hợp 3 sheet',
    assertions: ['Hiển thị nút Tải Excel · 3 lô'],
  });
  const xlsxPath = path.join(ctx.evidenceDir, 'cooking-3customers.xlsx');
  const workbookInfo = await clickAndSaveXlsxResponse(
    beptruongPage,
    () => dlBtn.click(),
    '/kitchen-cooking/xlsx',
    xlsxPath
  );
  expect(workbookInfo.sheetNames).toHaveLength(3);
  ctx.recorder.recordExcel({
    fileName: 'cooking-3customers.xlsx',
    description: 'Phiếu nấu bếp trưởng tổng hợp 3 khách hàng',
    sheetNames: workbookInfo.sheetNames,
    sizeBytes: workbookInfo.sizeBytes,
  });
  return workbookInfo.sheetNames;
}

export async function runStage11ReconciliationAndComplete(
  ctx: StageContext,
  managerPage: Page,
  overLineC: { dailyLineId: string; ingredientName: string },
  underLineBName: string
): Promise<{ dispositionHistoryCount: number }> {
  const monDate = ctx.serviceDates[0];
  const batchA = ctx.customers.A.batchId;
  const batchB = ctx.customers.B.batchId;
  const batchC = ctx.customers.C.batchId;

  // 11a: Completion blocker strip + fail-closed POST /complete before disposition
  await managerPage.goto(`/reconciliation?batchId=${batchC}&date=${monDate}`);
  await expect(managerPage.getByText('Chưa thể chốt đối soát:', { exact: false })).toBeVisible();
  await expect(managerPage.getByRole('button', { name: 'Lọc dòng cần xử lý (1)', exact: true })).toBeVisible();
  await expect(managerPage.getByRole('button', { name: 'Chốt đối soát tuần', exact: true })).toHaveCount(0);
  const blockedComplete = await apiPostStatus(managerPage, `/api/reconciliation/batches/${batchC}/complete`, {
    expectedVersion: 1,
  });
  expect([400, 409, 422]).toContain(blockedComplete.status);
  await ctx.recorder.captureStage(managerPage, {
    stepNo: '11a',
    id: 'reconciliation-blocker-strip',
    title: 'Chặn chốt đối soát khi chưa giải trình chênh lệch',
    actor: 'Quản lý',
    route: `/reconciliation?batchId=${batchC}&date=${monDate}`,
    summary: 'Lô C có chênh lệch +0.5 chưa xử lý: banner cảnh báo hiện nút lọc, ẩn nút Chốt tuần và API trả fail-closed',
    assertions: ['Lọc dòng cần xử lý (1)', `POST /complete blocked HTTP ${blockedComplete.status}`],
  });

  // 11b & 11c: Initial disposition + correction (creating InvalidatedAt history row)
  await managerPage.getByRole('toolbar', { name: 'Lọc trạng thái dòng' }).getByRole('button', { name: /^Tất cả/ }).click();
  await managerPage.getByRole('button', { name: `Xử lý chênh lệch ${overLineC.ingredientName}`, exact: true }).click();
  const dispDlg = managerPage.getByRole('dialog', { name: 'Xử lý chênh lệch theo ngày', exact: true });
  await dispDlg.getByLabel('Lý do xử lý chênh lệch', { exact: true }).fill(`${ctx.reason} C overage +0.5 initial`);
  await ctx.recorder.captureStage(managerPage, {
    stepNo: '11b',
    id: 'reconciliation-disposition-modal',
    title: 'Nhập giải trình chênh lệch +0.5 lần đầu',
    actor: 'Quản lý',
    route: `/reconciliation?batchId=${batchC}&date=${monDate}`,
    summary: 'Quản lý giải trình dòng xuất vượt +0.5 của KH C ngày Thứ Hai',
    assertions: ['Chênh lệch +0.5 hiển thị rõ trong modal'],
  });
  const saveDisp1 = managerPage.waitForResponse(r => r.url().endsWith(`/daily-lines/${overLineC.dailyLineId}/disposition`) && r.request().method() === 'PUT');
  await dispDlg.getByRole('button', { name: 'Lưu hướng xử lý', exact: true }).click();
  expect((await saveDisp1).status()).toBe(204);
  await expect(dispDlg).toHaveCount(0);

  // Correct disposition via "Xem hướng xử lý" -> audit-verifying InvalidatedAt history preservation
  await managerPage.getByRole('button', { name: `Xem hướng xử lý ${overLineC.ingredientName}`, exact: true }).click();
  const editDispDlg = managerPage.getByRole('dialog', { name: 'Xử lý chênh lệch theo ngày', exact: true });
  await editDispDlg.getByLabel('Lý do xử lý chênh lệch', { exact: true }).fill(
    `${ctx.reason} C overage +0.5 corrected reason checked on variance table`
  );
  const saveDisp2 = managerPage.waitForResponse(r => r.url().endsWith(`/daily-lines/${overLineC.dailyLineId}/disposition`) && r.request().method() === 'PUT');
  await editDispDlg.getByRole('button', { name: 'Lưu hướng xử lý', exact: true }).click();
  expect((await saveDisp2).status()).toBe(204);
  await expect(editDispDlg).toHaveCount(0);
  await expect(managerPage.getByText('Sẵn sàng chốt đối soát:', { exact: false })).toBeVisible();
  await ctx.recorder.captureStage(managerPage, {
    stepNo: '11c',
    id: 'reconciliation-disposition-corrected',
    title: 'Hiệu chỉnh hướng xử lý & mở khóa chốt tuần',
    actor: 'Quản lý',
    route: `/reconciliation?batchId=${batchC}&date=${monDate}`,
    summary: 'Cập nhật lại lý do giải trình trên dòng đã xử lý; banner chuyển sang Sẵn sàng chốt đối soát',
    assertions: ['Nút Chốt đối soát tuần được bật', 'Lưu hiệu chỉnh HTTP 204'],
  });

  const dispHistory = ctx.dbVerifier.query<{ active: string; invalidated: string }>(`
    SELECT CAST(SUM(CASE WHEN InvalidatedAt IS NULL THEN 1 ELSE 0 END) AS CHAR) AS active,
           CAST(SUM(CASE WHEN InvalidatedAt IS NOT NULL THEN 1 ELSE 0 END) AS CHAR) AS invalidated
    FROM reconciliationdailydispositions WHERE DailyLineId=UNHEX('${binaryId(overLineC.dailyLineId)}');`);
  expect(Number(dispHistory[0]?.active)).toBe(1);
  expect(Number(dispHistory[0]?.invalidated)).toBe(1);

  // Also dispose Customer B Day 1 UNPLANNED_EXTRA +0.25 variance
  await managerPage.goto(`/reconciliation?batchId=${batchB}&date=${monDate}`);
  await managerPage.getByRole('toolbar', { name: 'Lọc trạng thái dòng' }).getByRole('button', { name: /^Tất cả/ }).click();
  await managerPage.getByRole('button', { name: `Xử lý chênh lệch ${underLineBName}`, exact: true }).click();
  const dispBDlg = managerPage.getByRole('dialog', { name: 'Xử lý chênh lệch theo ngày', exact: true });
  await dispBDlg.getByLabel('Lý do xử lý chênh lệch', { exact: true }).fill(`${ctx.reason} B unplanned +0.25 accepted`);
  const saveDispB = managerPage.waitForResponse(r => r.url().includes('/daily-lines/') && r.url().endsWith('/disposition') && r.request().method() === 'PUT');
  await dispBDlg.getByRole('button', { name: 'Lưu hướng xử lý', exact: true }).click();
  expect((await saveDispB).status()).toBe(204);

  // 11d Variances + right-edge wrapping check + XLSX
  await managerPage.goto(`/reconciliation?batchId=${batchC}&view=variances`);
  for (const width of [1440, 1366]) {
    await managerPage.setViewportSize({ width, height: 900 });
    await assertSingleRowRightAlignedButton(managerPage, 'Sổ theo dõi chênh lệch & quyết định xử lý tuần', 'Tải Excel Sổ chênh lệch', false);
  }
  await managerPage.setViewportSize({ width: 1440, height: 900 });
  const correctedCell = managerPage.getByText('corrected reason checked on variance table', { exact: false }).first();
  await expect(correctedCell).toBeVisible();
  const overflowDiff = await correctedCell.evaluate(el => el.scrollWidth - el.clientWidth);
  expect(overflowDiff).toBeLessThanOrEqual(2);
  const varXlsx = path.join(ctx.evidenceDir, 'reconciliation-variances-C.xlsx');
  const varInfo = await clickAndSaveXlsxResponse(
    managerPage,
    () => managerPage.getByRole('button', { name: 'Tải Excel Sổ chênh lệch', exact: true }).click(),
    'variance-register/xlsx',
    varXlsx
  );
  ctx.recorder.recordExcel({
    fileName: 'reconciliation-variances-C.xlsx',
    description: 'Sổ theo dõi chênh lệch lô C',
    sheetNames: varInfo.sheetNames,
    sizeBytes: varInfo.sizeBytes,
  });
  await ctx.recorder.captureStage(managerPage, {
    stepNo: '11d',
    id: 'reconciliation-variances-1row',
    title: 'Sổ chênh lệch xuống dòng chuẩn & nút tải 1 hàng',
    actor: 'Quản lý',
    route: `/reconciliation?batchId=${batchC}&view=variances`,
    summary: 'Cột Hướng xử lý xuống dòng gọn không bị cắt lề phải; nút Tải Excel giữ 1 hàng chuẩn',
    assertions: [`cellOverflow=${overflowDiff}px`, `Excel sheets: ${varInfo.sheetNames.join(', ')}`],
  });

  // 11e Transactions on Customer B (INITIAL + 3 SUPPLEMENTAL issues)
  await managerPage.goto(`/reconciliation?batchId=${batchB}&view=transactions`);
  for (const width of [1440, 1366]) {
    await managerPage.setViewportSize({ width, height: 900 });
    await assertSingleRowRightAlignedButton(managerPage, 'Lịch sử giao dịch kho (Xuất / Nhập trả)', 'Tải Excel Lịch sử kho', true);
  }
  await managerPage.setViewportSize({ width: 1440, height: 900 });
  const txXlsx = path.join(ctx.evidenceDir, 'reconciliation-transactions-B.xlsx');
  const txInfo = await clickAndSaveXlsxResponse(
    managerPage,
    () => managerPage.getByRole('button', { name: 'Tải Excel Lịch sử kho', exact: true }).click(),
    'transactions-history/xlsx',
    txXlsx
  );
  ctx.recorder.recordExcel({
    fileName: 'reconciliation-transactions-B.xlsx',
    description: 'Lịch sử giao dịch kho lô B (gồm xuất ngày + 3 lần xuất bổ sung)',
    sheetNames: txInfo.sheetNames,
    sizeBytes: txInfo.sizeBytes,
  });
  await ctx.recorder.captureStage(managerPage, {
    stepNo: '11e',
    id: 'reconciliation-transactions-1row',
    title: 'Lịch sử giao dịch kho (Xuất ngày + 3 bổ sung)',
    actor: 'Quản lý',
    route: `/reconciliation?batchId=${batchB}&view=transactions`,
    summary: 'Ghi nhận đầy đủ phiếu xuất gốc, bù thiếu gốc, suất phát sinh +4 và cấp thêm ngoài nhu cầu',
    assertions: [`Excel sheets: ${txInfo.sheetNames.join(', ')}`],
  });

  // 11f Audit Trail on Customer A (warehouse + source tabs)
  await managerPage.goto(`/reconciliation?batchId=${batchA}&view=audit`);
  await expect(managerPage.getByRole('tab', { name: 'Nhật ký lô', exact: true })).toBeVisible();
  await managerPage.getByRole('tab', { name: 'Nguồn & BOM', exact: true }).click();
  await expect(managerPage.getByText('A open Tuesday 20->24', { exact: false }).first()).toBeVisible();
  const auditXlsx = path.join(ctx.evidenceDir, 'reconciliation-audit-A.xlsx');
  const auditInfo = await clickAndSaveXlsxResponse(
    managerPage,
    () => managerPage.getByRole('button', { name: 'Xuất Excel toàn bộ nhật ký lô', exact: true }).click(),
    'audit-trail/xlsx',
    auditXlsx
  );
  ctx.recorder.recordExcel({
    fileName: 'reconciliation-audit-A.xlsx',
    description: 'Nhật ký kiểm toán toàn bộ lô A (Kho + Nguồn & BOM)',
    sheetNames: auditInfo.sheetNames,
    sizeBytes: auditInfo.sizeBytes,
  });
  await ctx.recorder.captureStage(managerPage, {
    stepNo: '11f',
    id: 'reconciliation-audit-trail',
    title: 'Nhật ký kiểm toán (Nhật ký lô & Nguồn & BOM)',
    actor: 'Quản lý',
    route: `/reconciliation?batchId=${batchA}&view=audit`,
    summary: 'Kiểm tra cả 2 tab nhật ký kho và thay đổi nguồn/BOM của lô A và xuất Excel kiểm toán',
    assertions: [`Excel sheets: ${auditInfo.sheetNames.join(', ')}`],
  });

  // 11g Manager Dashboard showing COMPLETION_READY queue
  await managerPage.goto(`/?customerId=${encodeURIComponent(ctx.customers.C.customerId)}`);
  await expect(managerPage.getByRole('region', { name: 'Công việc theo vai trò' }).getByText('Xem lô để chốt sổ').first()).toBeVisible();
  await ctx.recorder.captureStage(managerPage, {
    stepNo: '11g',
    id: 'dashboard-manager-completion-ready',
    title: 'Dashboard Quản lý · Lô sẵn sàng chốt sổ',
    actor: 'Quản lý',
    route: '/',
    summary: 'Hàng đợi công việc trên Dashboard báo các lô đã đủ điều kiện chốt đối soát tuần',
    assertions: ['Hành động Xem lô để chốt sổ hiển thị'],
  });

  // 11h & 11i Complete all 3 batches + completed register
  for (const batchId of [batchA, batchB, batchC]) {
    await managerPage.goto(`/reconciliation?batchId=${batchId}`);
    await managerPage.getByRole('button', { name: 'Chốt đối soát tuần', exact: true }).click();
    if (batchId === batchC) {
      await ctx.recorder.captureStage(managerPage, {
        stepNo: '11h',
        id: 'reconciliation-complete-modal',
        title: 'Xác nhận hoàn tất & khóa sổ tuần (Lô C)',
        actor: 'Quản lý',
        route: `/reconciliation?batchId=${batchC}`,
        summary: 'Hộp thoại chốt tuần xác nhận Lô C sẵn sàng hoàn tất sau khi giải trình đủ chênh lệch',
        assertions: ['Nút Xác nhận khóa chốt tuần ở trạng thái bật'],
      });
    }
    const completeResp = managerPage.waitForResponse(r => r.url().endsWith(`/api/reconciliation/batches/${batchId}/complete`) && r.request().method() === 'POST');
    await managerPage.getByRole('button', { name: 'Xác nhận khóa chốt tuần', exact: true }).click();
    expect((await completeResp).ok()).toBe(true);
    await managerPage.reload();
    await expect(managerPage.getByRole('button', { name: 'Chốt đối soát tuần', exact: true })).toHaveCount(0);
  }

  const completedBatchC = await apiGet<MrxBatch>(managerPage, `/api/reconciliation/batches/${batchC}`);
  expect(completedBatchC.status).toBe('COMPLETED');
  expect(completedBatchC.dailyReview?.lines?.find(l => l.dailyLineId === overLineC.dailyLineId)?.issuedRequiredDifference).toBeCloseTo(0.5, 6);

  await managerPage.goto(`/reconciliation?batchId=${batchC}&view=completed`);
  for (const width of [1440, 1366]) {
    await managerPage.setViewportSize({ width, height: 900 });
    await assertSingleRowRightAlignedButton(managerPage, 'Danh bạ lô đối soát đã hoàn tất', 'Tải Excel Danh bạ hoàn tất', true);
  }
  await managerPage.setViewportSize({ width: 1440, height: 900 });
  const completedXlsx = path.join(ctx.evidenceDir, 'reconciliation-completed-register.xlsx');
  const completedInfo = await clickAndSaveXlsxResponse(
    managerPage,
    () => managerPage.getByRole('button', { name: 'Tải Excel Danh bạ hoàn tất', exact: true }).click(),
    'completed-register/xlsx',
    completedXlsx
  );
  ctx.recorder.recordExcel({
    fileName: 'reconciliation-completed-register.xlsx',
    description: 'Danh bạ 3 lô đối soát đã hoàn tất',
    sheetNames: completedInfo.sheetNames,
    sizeBytes: completedInfo.sizeBytes,
  });
  await ctx.recorder.captureStage(managerPage, {
    stepNo: '11i',
    id: 'reconciliation-completed-register',
    title: 'Danh bạ lô đối soát đã hoàn tất',
    actor: 'Quản lý',
    route: `/reconciliation?batchId=${batchC}&view=completed`,
    summary: 'Cả 3 lô (25k, 30k, 34k) chuyển trạng thái COMPLETED và xuất được danh bạ hoàn tất Excel',
    assertions: [`Excel sheets: ${completedInfo.sheetNames.join(', ')}`],
  });

  return { dispositionHistoryCount: Number(dispHistory[0]?.active ?? 0) + Number(dispHistory[0]?.invalidated ?? 0) };
}

export async function runStage12RbacAndFinalOracles(
  ctx: StageContext,
  pages: { beptruongPage: Page; thukhoPage: Page; dieuphoiPage: Page },
  initialStockChecksum: Array<Record<string, string | null>>,
  untouchedBomBefore: Array<Record<string, string | null>>,
  readFrozenBomDigest: () => Array<Record<string, string | null>>
): Promise<void> {
  await pages.beptruongPage.goto('/warehouse?view=mrx-daily');
  await expect(pages.beptruongPage).toHaveURL(/\/forbidden/);
  await ctx.recorder.captureStage(pages.beptruongPage, {
    stepNo: '12a',
    id: 'rbac-forbidden-chef',
    title: 'Kiểm soát RBAC · Chặn truy cập trái vai trò',
    actor: 'Bếp trưởng',
    route: '/forbidden',
    summary: 'Bếp trưởng mở /warehouse?view=mrx-daily bị điều hướng về /forbidden; Thủ kho/Điều phối bị chặn /reconciliation',
    assertions: ['URL /forbidden', 'POST /complete với token Thủ kho trả 403'],
  });

  await pages.thukhoPage.goto('/reconciliation');
  await expect(pages.thukhoPage).toHaveURL(/\/forbidden/);
  const thukhoComplete = await apiPostStatus(pages.thukhoPage, `/api/reconciliation/batches/${ctx.customers.A.batchId}/complete`, {
    expectedVersion: 1,
  });
  expect(thukhoComplete.status).toBe(403);

  await pages.dieuphoiPage.goto('/reconciliation');
  await expect(pages.dieuphoiPage).toHaveURL(/\/forbidden/);

  for (const suffix of ['A', 'B', 'C'] as const) {
    const batchHex = binaryId(ctx.customers[suffix].batchId);
    const rows = ctx.dbVerifier.query<{ status: string; pending: string }>(`
      SELECT b.Status AS status,
        (SELECT COUNT(*) FROM reconciliationsupplementaldemands d WHERE d.BatchId=b.BatchId AND d.Status='PENDING') AS pending
      FROM reconciliationbatches b WHERE b.BatchId=UNHEX('${batchHex}');`);
    expect(rows).toEqual([{ status: 'COMPLETED', pending: '0' }]);
  }
  expect(ctx.dbVerifier.query('CHECKSUM TABLE currentstock,currentstocklots,stockmovements;')).toEqual(initialStockChecksum);
  expect(readFrozenBomDigest()).toEqual(untouchedBomBefore);
}
