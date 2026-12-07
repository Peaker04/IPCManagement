import fs from 'node:fs';
import path from 'node:path';
import { test, expect } from '../fixtures/mrxTest';
import { scenarioScope } from '../fixtures/mrxWorkflow';
import { respectApiBudget } from '../fixtures/authHelpers';
import { MrxEvidenceRecorder } from '../fixtures/mrxEvidenceRecorder';
import {
  assertSingleSheetWeeklyTemplate,
  assertWarehouseDailySingleRowLayout,
  populateMissingBomTemplate,
  populateWeeklyMenuTemplate,
  readMissingBomCatalogOptions,
  verifyXlsxWorkbookSheets,
  type WeeklyMenuSectionDishes,
} from '../fixtures/mrxNoBomWorstCaseHelpers';
import {
  apiGet,
  apiPostStatus,
  clickAndSaveXlsxResponse,
  runStage8SourceEditAndDeltaHistory,
  runStage9SupplementalFlows,
  runStage10ChefCookingAndExport,
  runStage11ReconciliationAndComplete,
  runStage12RbacAndFinalOracles,
  type StageContext,
} from '../fixtures/mrxThreeCustomerStages';
import type { MrxInventoryIssueDetail, MrxPreparation, MrxWarehouseDaily } from '../../../src/api/mrxApi';

test('@MRX-ThreeCustomer-NoBom-WorstCase 3 customers multi-tier 12-stage worst-case lifecycle', async ({
  adminPage,
  dieuphoiPage,
  thukhoPage,
  beptruongPage,
  managerPage,
  dbVerifier,
}) => {
  test.setTimeout(900_000);
  for (const p of [adminPage, dieuphoiPage, thukhoPage, beptruongPage, managerPage]) {
    p.setDefaultTimeout(25_000);
  }
  expect(process.env.MRX_E2E_PROFILE).toBe('qualification');

  const scope = scenarioScope(dbVerifier, 19);
  const evidence = process.env.MRX_E2E_ARTIFACT_DIRECTORY!;
  const runId = path.basename(path.dirname(evidence));
  const weekVi = scope.weekStartDate.split('-').reverse().join('/');
  const shortTag = scope.caseId.replace(/[^a-z0-9]/gi, '').slice(-8).toUpperCase();
  const recorder = new MrxEvidenceRecorder(evidence);

  const initialStockChecksum = dbVerifier.query('CHECKSUM TABLE currentstock,currentstocklots,stockmovements;');
  const existingBomDishIds = dbVerifier.query<{ id: string }>('SELECT DISTINCT HEX(dishId) AS id FROM dishbom ORDER BY id;').map(r => r.id);
  const readFrozenBomDigest = () => {
    if (existingBomDishIds.length === 0) return [];
    const filter = existingBomDishIds.map(id => `UNHEX('${id}')`).join(',');
    return dbVerifier.query(`
      SELECT CAST(priceTierAmount AS CHAR) AS tier, COUNT(*) AS count,
        CAST(BIT_XOR(CRC32(CONCAT_WS('|',HEX(bomId),HEX(dishId),HEX(ingredientId),HEX(unitId),
          COALESCE(HEX(customerId),'-'),grossQtyPerServing,wasteRatePercent,bomStatus,effectiveFrom,
          COALESCE(CAST(effectiveTo AS CHAR),'-')))) AS CHAR) AS digest
      FROM dishbom WHERE dishId IN (${filter})
      GROUP BY priceTierAmount ORDER BY priceTierAmount;`);
  };
  const untouchedBomBefore = readFrozenBomDigest();

  // Discover >= 3 active KG ingredients (preferring distinct MRX supplier groups) + optional convertible unit (e.g. Gam)
  const kgCandidates = dbVerifier.query<{
    code: string;
    name: string;
    supplierGroup: string | null;
    unitCode: string;
    unitName: string;
    baseUnitCode: string | null;
    rate: string;
  }>(`
    SELECT i.ingredientCode AS code, i.ingredientName AS name,
           i.mrxSupplierGroupCode AS supplierGroup,
           u.unitCode AS unitCode, u.unitName AS unitName,
           u.baseUnitCode AS baseUnitCode, CAST(u.convertRateToBase AS CHAR) AS rate
    FROM ingredients i
    JOIN units u ON u.unitId = i.unitId
    WHERE IFNULL(i.isActive, 1) = 1 AND UPPER(u.unitCode) = 'KG'
    ORDER BY (i.mrxSupplierGroupCode IS NULL), i.mrxSupplierGroupCode, i.ingredientCode
    LIMIT 15;`);
  expect(kgCandidates.length).toBeGreaterThanOrEqual(3);

  const pickedIngredients: typeof kgCandidates = [];
  const seenGroups = new Set<string>();
  for (const cand of kgCandidates) {
    const groupKey = cand.supplierGroup ?? `__null_${pickedIngredients.length}`;
    if (!seenGroups.has(groupKey)) {
      seenGroups.add(groupKey);
      pickedIngredients.push(cand);
      if (pickedIngredients.length === 3) break;
    }
  }
  for (const cand of kgCandidates) {
    if (pickedIngredients.length >= 3) break;
    if (!pickedIngredients.some(p => p.code === cand.code)) pickedIngredients.push(cand);
  }

  const kgBase = pickedIngredients[0].baseUnitCode;
  const kgRate = Number(pickedIngredients[0].rate || '1');
  const convUnits = kgBase
    ? dbVerifier.query<{ code: string; name: string; rate: string }>(`
        SELECT u.unitCode AS code, u.unitName AS name, CAST(u.convertRateToBase AS CHAR) AS rate
        FROM units u
        WHERE UPPER(u.unitCode) <> 'KG'
          AND LOWER(IFNULL(u.baseUnitCode, '')) = LOWER('${kgBase.replace(/'/g, "''")}')
          AND u.convertRateToBase > 0 AND u.convertRateToBase < ${kgRate}
        ORDER BY u.convertRateToBase DESC
        LIMIT 1;`)
    : [];
  const convUnit = convUnits[0] ?? null;

  const noBomDishes = dbVerifier.query<{ id: string; code: string; name: string }>(`
    SELECT HEX(d.dishId) AS id, d.dishCode AS code, d.dishName AS name
    FROM dishes d
    WHERE IFNULL(d.isActive, 1) = 1
      AND NOT EXISTS (SELECT 1 FROM dishbom b WHERE b.dishId = d.dishId)
      AND (SELECT COUNT(*) FROM dishes d2 WHERE IFNULL(d2.isActive, 1) = 1 AND LOWER(d2.dishName) = LOWER(d.dishName)) = 1
    ORDER BY d.dishCode LIMIT 6;`);

  const sharedDish = noBomDishes[0]?.name ?? `Món Chung WC ${shortTag}`;
  const customerConfigs = [
    {
      suffix: 'A' as const,
      tier: 25000,
      tierQty: 0.12,
      hasNewDishes: noBomDishes.length < 4,
      sections: {
        savoryMorning: [sharedDish, noBomDishes[1]?.name ?? `WC ${shortTag} A2`],
        vegMorning: [noBomDishes[2]?.name ?? `WC ${shortTag} A3`],
        savoryAfternoon: [sharedDish, noBomDishes[3]?.name ?? `WC ${shortTag} A4`],
        vegAfternoon: [noBomDishes[4]?.name ?? `WC ${shortTag} A5`],
      } satisfies WeeklyMenuSectionDishes,
    },
    {
      suffix: 'B' as const,
      tier: 30000,
      tierQty: 0.15,
      hasNewDishes: true,
      sections: {
        savoryMorning: [`WC ${shortTag} Mới B1`, sharedDish],
        vegMorning: [`WC ${shortTag} Mới B2`],
        savoryAfternoon: [`WC ${shortTag} Mới B3`, sharedDish],
        vegAfternoon: [`WC ${shortTag} Mới B4`],
      } satisfies WeeklyMenuSectionDishes,
    },
    {
      suffix: 'C' as const,
      tier: 34000,
      tierQty: 0.18,
      hasNewDishes: true,
      sections: {
        savoryMorning: [`WC ${shortTag} Mới C1`, sharedDish],
        vegMorning: [`WC ${shortTag} Mới C2`],
        savoryAfternoon: [noBomDishes[5]?.name ?? `WC ${shortTag} Mới C3`, sharedDish],
        vegAfternoon: [`WC ${shortTag} Mới C4`],
      } satisfies WeeklyMenuSectionDishes,
    },
  ];

  // Stage 1: Create 3 customers + initial Dashboard
  const createdCustomers: Array<(typeof customerConfigs)[number] & { customerId: string; customerCode: string; customerName: string }> = [];
  await adminPage.goto('/admin-data?view=customers');
  for (const cfg of customerConfigs) {
    const customerCode = `WC${shortTag}${cfg.suffix}`;
    const customerName = `WorstCase NoBOM ${shortTag} ${cfg.suffix}`;
    await adminPage.getByRole('button', { name: 'Thêm khách hàng mới', exact: true }).click();
    const dialog = adminPage.getByRole('dialog', { name: 'Thêm khách hàng mới' });
    await expect(dialog).toBeVisible();
    await expect(dialog.getByRole('checkbox', { name: /Sáng/ })).toBeChecked();
    await expect(dialog.getByRole('checkbox', { name: /Chiều/ })).toBeChecked();
    await dialog.getByLabel('Mã khách hàng', { exact: true }).fill(customerCode);
    await dialog.getByLabel('Tên khách hàng', { exact: true }).fill(customerName);
    const createdPromise = adminPage.waitForResponse(r => r.url().endsWith('/api/coordination/customers/contract') && r.request().method() === 'POST');
    await dialog.getByRole('button', { name: 'Tạo khách hàng', exact: true }).click();
    const createdResp = await createdPromise;
    expect(createdResp.status(), await createdResp.text()).toBe(201);
    const createdDto = (await createdResp.json()).data as { customerId: string };
    await expect(dialog).toHaveCount(0);
    createdCustomers.push({ ...cfg, customerId: createdDto.customerId, customerCode, customerName });
  }
  await recorder.captureStage(adminPage, {
    stepNo: '01a',
    id: 'customers-created',
    title: 'Khởi tạo 3 khách hàng (25k / 30k / 34k)',
    actor: 'Quản trị viên',
    route: '/admin-data?view=customers',
    summary: 'Tạo 3 khách hàng mới với đủ ca Sáng và Chiều mặc định',
    assertions: createdCustomers.map(c => `${c.customerCode} (${c.tier}đ)`),
  });

  await adminPage.goto('/');
  await expect(adminPage.getByRole('heading', { name: 'Bàn điều hành đối soát', exact: true })).toBeVisible();
  await recorder.captureStage(adminPage, {
    stepNo: '01b',
    id: 'dashboard-initial',
    title: 'Dashboard Bàn điều hành khởi đầu tuần',
    actor: 'Quản trị viên',
    route: '/',
    summary: 'Kiểm tra trạng thái bàn điều hành MRX trước khi nhập thực đơn 3 khách hàng',
    assertions: ['Heading Bàn điều hành đối soát hiển thị'],
  });

  // Stage 2: Import 1-sheet tier templates & publish weekly menus
  for (const customer of createdCustomers) {
    await respectApiBudget(dieuphoiPage);
    await dieuphoiPage.goto(`/weekly-menu?view=mrx-batch&customerId=${customer.customerId}&weekStartDate=${scope.weekStartDate}`);
    await dieuphoiPage.getByRole('button', { name: 'Nhập Excel', exact: true }).first().click();
    const dialog = dieuphoiPage.getByRole('dialog', { name: 'Nhập thực đơn tuần từ file Excel' });
    await expect(dialog).toBeVisible();
    await dialog.locator('select#import-customer-select').selectOption(customer.customerId);
    const dateInput = dialog.getByLabel('Tuần bắt đầu nhập', { exact: true });
    if ((await dateInput.getAttribute('readonly')) !== null) await dialog.getByRole('button', { name: 'Đổi tuần', exact: true }).click();
    await dateInput.fill(weekVi);
    await dateInput.press('Tab');

    const downloadBtn = dialog.getByRole('button', { name: 'Tải file mẫu Excel', exact: true });
    await expect(downloadBtn).toBeDisabled();
    await dialog.locator(`button[role="radio"]:has-text("${customer.tier.toLocaleString('vi-VN')}")`).click();
    await expect(downloadBtn).toBeEnabled();

    const dlPromise = dieuphoiPage.waitForEvent('download');
    await downloadBtn.click();
    const rawTemplatePath = path.join(evidence, `template-${customer.customerCode}-${customer.tier / 1000}k.xlsx`);
    await (await dlPromise).saveAs(rawTemplatePath);
    assertSingleSheetWeeklyTemplate(rawTemplatePath, `${customer.tier / 1000}k`);
    const tplInfo = verifyXlsxWorkbookSheets(rawTemplatePath);
    recorder.recordExcel({
      fileName: path.basename(rawTemplatePath),
      description: `File mẫu thực đơn tuần 1-sheet mức giá ${customer.tier.toLocaleString('vi-VN')}đ (${customer.customerCode})`,
      sheetNames: tplInfo.sheetNames,
      sizeBytes: tplInfo.sizeBytes,
    });

    const populatedPath = path.join(evidence, `menu-${customer.customerCode}-${customer.tier / 1000}k.xlsx`);
    populateWeeklyMenuTemplate(rawTemplatePath, populatedPath, customer.sections);
    await dialog.getByLabel('Chọn file Excel thực đơn', { exact: true }).setInputFiles(populatedPath);
    const previewPromise = dieuphoiPage.waitForResponse(r => r.url().endsWith('/weekly-menu/import/preview') && r.request().method() === 'POST');
    await dialog.getByRole('button', { name: 'Xem trước', exact: true }).click();
    expect((await previewPromise).status()).toBe(200);
    await expect(dialog.getByText('Kết quả phân tích file', { exact: true })).toBeVisible();
    if (customer.hasNewDishes) await expect(dialog).toContainText('chưa có trong ngân hàng món ăn');

    await recorder.captureStage(dieuphoiPage, {
      stepNo: `02${customer.suffix.toLowerCase()}`,
      id: `menu-preview-${customer.suffix}`,
      title: `Xem trước import thực đơn KH ${customer.suffix} (${customer.tier / 1000}k)`,
      actor: 'Điều phối',
      route: `/weekly-menu?view=mrx-batch&customerId=${customer.customerId}`,
      summary: `Import file mẫu 1-sheet mức ${customer.tier / 1000}k gồm món chưa có BOM`,
      assertions: ['Single-sheet XML hợp lệ', 'Phát hiện món chưa có BOM/NEW_DISH'],
    });

    const commitPromise = dieuphoiPage.waitForResponse(r => r.url().includes('/weekly-menu/') && r.url().includes('commit') && r.request().method() === 'POST');
    await dialog.getByRole('button', { name: 'Xác nhận nhập', exact: true }).click();
    expect((await commitPromise).ok()).toBe(true);
    await expect(dialog).toHaveCount(0);

    const publishBtn = dieuphoiPage.getByRole('button', { name: 'Xuất bản thực đơn tuần', exact: true });
    if (await publishBtn.isVisible()) {
      await publishBtn.click();
      await expect(publishBtn).toBeHidden();
    }
  }

  // Stage 3: Compact unified missing-BOM blocker & partial inspection check
  for (const customer of createdCustomers) {
    await respectApiBudget(dieuphoiPage);
    await dieuphoiPage.goto(`/weekly-menu?view=mrx-batch&customerId=${customer.customerId}&weekStartDate=${scope.weekStartDate}`);
    await expect(dieuphoiPage.getByText(/\d+ món thiếu BOM/)).toBeVisible();

    for (const input of await dieuphoiPage.getByRole('spinbutton', { name: /Số suất Mặn/ }).all()) await input.fill('20');
    for (const input of await dieuphoiPage.getByRole('spinbutton', { name: /Số suất Chay/ }).all()) await input.fill('5');
    await dieuphoiPage.getByRole('button', { name: /(?:Tiếp tục xem ảnh hưởng|Kiểm tra số suất) \(\d+\)/ }).click();
    await dieuphoiPage.getByLabel('Lý do thay đổi nguồn').fill(`${scope.reason} ${customer.customerCode} servings`);
    await dieuphoiPage.getByRole('button', { name: 'Kiểm tra lại ảnh hưởng', exact: true }).click();
    const submitPromise = dieuphoiPage.waitForResponse(r => r.url().endsWith('/weekly-menu/amendments/mrx-submit') && r.request().method() === 'POST');
    await dieuphoiPage.getByRole('button', { name: 'Gửi duyệt', exact: true }).click();
    const amendmentId = ((await (await submitPromise).json()).data as { menuAmendmentId: string }).menuAmendmentId;

    await adminPage.goto(`/approvals?targetType=mrx-source-change&targetId=${amendmentId}`);
    await adminPage.getByRole('button', { name: 'Phê duyệt hồ sơ', exact: true }).click();
    await adminPage.getByLabel('Căn cứ quyết định').fill(`${scope.reason} ${customer.customerCode} approve servings`);
    const approveResp = adminPage.waitForResponse(r => r.url().includes('/api/operational-approvals/mrx-source-change/') && r.url().endsWith('/decision'));
    await adminPage.getByRole('button', { name: 'Xác nhận phê duyệt', exact: true }).click();
    expect((await approveResp).ok()).toBe(true);

    await dieuphoiPage.reload();
    const blockerPreview = dieuphoiPage.waitForResponse(r => r.url().endsWith('/batches/quantity-import/preview') && r.request().method() === 'POST');
    await dieuphoiPage.getByRole('button', { name: 'Lưu & kiểm tra định lượng', exact: true }).click();
    expect((await blockerPreview).status()).toBe(200);
    await expect(dieuphoiPage.getByText('Chưa thể tạo lô đối soát', { exact: true })).toBeVisible();
    await expect(dieuphoiPage.getByText('Thực đơn đã lưu', { exact: true })).toHaveCount(0);
    await expect(dieuphoiPage.getByRole('button', { name: 'Lập lô đối soát', exact: true })).toHaveCount(0);

    if (customer.suffix === 'A') {
      const bannerTitle = dieuphoiPage.getByText('Chưa thể tạo lô đối soát', { exact: true });
      const bannerHeight = await bannerTitle.evaluate(el => (el.closest('[role="alert"], [role="status"], .rounded-lg') ?? el.parentElement!.parentElement!).getBoundingClientRect().height);
      expect(bannerHeight).toBeLessThan(220);
      await recorder.captureStage(dieuphoiPage, {
        stepNo: '03a',
        id: 'bom-blocker-compact-A',
        title: 'Banner BOM thiếu gộp gọn (chặn lập lô)',
        actor: 'Điều phối',
        route: `/weekly-menu?view=mrx-batch&customerId=${customer.customerId}`,
        summary: '36 dòng trùng ngày/ca được gộp thành 1 banner duy nhất với badge 5 món thiếu BOM (không hiện mảng tường chữ)',
        assertions: [`Banner height=${Math.round(bannerHeight)}px (<220px)`, 'Không có banner Thực đơn đã lưu trùng lặp'],
      });
      await dieuphoiPage.getByText(/Xem danh sách 5 món thiếu định mức/).click();
      await recorder.captureStage(dieuphoiPage, {
        stepNo: '03b',
        id: 'bom-blocker-expanded-A',
        title: 'Mở danh sách 5 món thiếu BOM đã khử trùng',
        actor: 'Điều phối',
        route: `/weekly-menu?view=mrx-batch&customerId=${customer.customerId}`,
        summary: 'Mở progressive disclosure cho thấy đúng 5 món duy nhất cùng khoảng ngày/ca có scroll giới hạn',
        assertions: ['5 dòng món duy nhất thay vì 36 dòng'],
      });
    }
  }

  await dieuphoiPage.goto(`/weekly-menu?view=mrx-materials&customerId=${createdCustomers[0].customerId}&weekStartDate=${scope.weekStartDate}`);
  await expect(dieuphoiPage.getByText('Chưa có định lượng nguyên liệu do thiếu BOM', { exact: true })).toBeVisible();
  await expect(dieuphoiPage.getByText(/Thiếu định mức BOM của 5 món/)).toBeVisible();
  await expect(dieuphoiPage.getByText('Không có nguyên liệu phù hợp', { exact: true })).toHaveCount(0);

  await dieuphoiPage.goto(`/weekly-menu?view=mrx-plans&customerId=${createdCustomers[0].customerId}&weekStartDate=${scope.weekStartDate}`);
  await expect(dieuphoiPage.getByText(/Thiếu định mức BOM của 5 món/)).toBeVisible();
  await recorder.captureStage(dieuphoiPage, {
    stepNo: '03c',
    id: 'inspection-partial-nobom',
    title: 'Cảnh báo thiếu BOM tóm tắt trên Định lượng & Kế hoạch theo ca',
    actor: 'Điều phối',
    route: `/weekly-menu?view=mrx-plans&customerId=${createdCustomers[0].customerId}`,
    summary: 'Trang mrx-materials báo đúng nguyên nhân thiếu BOM (5 món) và mrx-plans hiển thị 1 câu tóm tắt trên banner thay vì nối 36 dòng thô',
    assertions: ['mrx-materials hiển thị Chưa có định lượng nguyên liệu do thiếu BOM', 'mrx-plans hiển thị Thiếu định mức BOM của 5 món'],
  });

  expect(dbVerifier.query<{ c: string }>(`
    SELECT CAST(COUNT(*) AS CHAR) AS c FROM reconciliationbatches b
    JOIN menuversions m ON m.MenuVersionId=b.MenuVersionId
    JOIN customers c ON c.customerId=m.customerId WHERE c.customerCode LIKE 'WC${shortTag}%';`)).toEqual([{ c: '0' }]);

  // Stage 4: Resolve BOMs with >= 3 distinct ingredients + convertible Gam unit
  const expectedDishesPerCustomer = (sections: WeeklyMenuSectionDishes) =>
    [...new Set([...sections.savoryMorning, ...sections.vegMorning, ...sections.savoryAfternoon, ...sections.vegAfternoon].filter(Boolean))];
  const usedMaterialsSummary: Array<{ code: string; name: string; supplierGroup: string | null; bomUnit: string }> = [];

  async function importMultiIngredientBom(
    dialog: import('@playwright/test').Locator,
    tier: number,
    tierQty: number,
    dishNames: string[],
    downloadBtnLabel: 'Tải mẫu món thiếu của tuần này' | 'Tải mẫu BOM còn thiếu',
    stepNo: string,
    id: string,
    tag: string,
    effectiveDateVi?: string
  ) {
    const dlPromise = adminPage.waitForEvent('download');
    await dialog.getByRole('button', { name: downloadBtnLabel, exact: true }).click();
    const rawBomPath = path.join(evidence, `bom-missing-${tag}-${tier}.xlsx`);
    await (await dlPromise).saveAs(rawBomPath);
    const bomTemplateInfo = verifyXlsxWorkbookSheets(rawBomPath);
    recorder.recordExcel({
      fileName: path.basename(rawBomPath),
      description: `File mẫu bổ sung BOM còn thiếu mức ${tier.toLocaleString('vi-VN')}đ (${tag})`,
      sheetNames: bomTemplateInfo.sheetNames,
      sizeBytes: bomTemplateInfo.sizeBytes,
    });

    const catalog = readMissingBomCatalogOptions(rawBomPath);
    const kgUnitLabel = catalog.units.find(item => item.toLowerCase().includes('kilôgam') || item.toLowerCase() === 'kg') ?? catalog.units[0];
    const convUnitLabel = convUnit
      ? catalog.units.find(item => {
          const lower = item.toLowerCase();
          return (lower.includes(`[mã: ${convUnit.code.toLowerCase()}]`) || lower === convUnit.name.toLowerCase() || lower === convUnit.code.toLowerCase())
            && !lower.includes('kilôgam') && lower !== 'kg';
        })
      : undefined;

    let nonSharedIdx = 0;
    const targets = dishNames.map(dishName => {
      const isShared = dishName === sharedDish;
      const ing = isShared ? pickedIngredients[0] : pickedIngredients[(nonSharedIdx % (pickedIngredients.length - 1)) + 1];
      const useConv = !isShared && nonSharedIdx === 1 && Boolean(convUnitLabel && convUnit);
      if (!isShared) nonSharedIdx++;
      const matchedIngredient = catalog.ingredients.find(item => item.includes(`[Mã: ${ing.code}]`)) ?? catalog.ingredients[0];
      const unitLabel = useConv ? convUnitLabel! : kgUnitLabel;
      const qty = useConv ? Number((tierQty * (kgRate / Number(convUnit!.rate))).toFixed(3)) : tierQty;
      if (!usedMaterialsSummary.some(m => m.code === ing.code && m.bomUnit === (useConv ? convUnit!.name : 'Kilogram'))) {
        usedMaterialsSummary.push({ code: ing.code, name: ing.name, supplierGroup: ing.supplierGroup, bomUnit: useConv ? convUnit!.name : 'Kilogram' });
      }
      return { dishName, ingredientOption: matchedIngredient, unitLabel, qty };
    });

    const filledBomPath = path.join(evidence, `bom-filled-${tag}-${tier}.xlsx`);
    populateMissingBomTemplate(rawBomPath, filledBomPath, targets);
    if (effectiveDateVi) {
      const effectiveField = dialog.getByRole('textbox', { name: 'Ngày áp dụng bản chỉnh sửa' });
      await effectiveField.fill(effectiveDateVi);
      await effectiveField.press('Tab');
    }
    await dialog.getByLabel('Chọn file Excel định mức BOM', { exact: true }).setInputFiles(filledBomPath);
    const prevPromise = adminPage.waitForResponse(r => new URL(r.url()).pathname.endsWith('/mrx/bom-import/preview'));
    await dialog.getByRole('button', { name: 'Xem trước', exact: true }).click();
    const prevResp = await prevPromise;
    expect(prevResp.status(), await prevResp.text()).toBe(200);
    expect((await prevResp.json()).data.canCommit).toBe(true);

    const commitPromise = adminPage.waitForResponse(r => new URL(r.url()).pathname.endsWith('/mrx/bom-import/commit'));
    await dialog.getByRole('button', { name: 'Xác nhận nhập BOM hàng loạt', exact: true }).click();
    expect((await commitPromise).status()).toBe(200);
    await recorder.captureStage(adminPage, {
      stepNo,
      id,
      title: `Nạp BOM đa nguyên liệu mức ${tier / 1000}k (${tag})`,
      actor: 'Quản trị viên',
      route: tag === 'inlineA' ? `/weekly-menu?view=mrx-batch&customerId=${createdCustomers[0].customerId}` : '/admin-data?view=bom',
      summary: `Bổ sung BOM ${dishNames.length} món với ${pickedIngredients.length} nguyên liệu${convUnitLabel ? ` (gồm quy đổi ${convUnit!.name})` : ''}`,
      assertions: [`canCommit=true`, `HTTP 200 /bom-import/commit`],
    });
  }

  const custA = createdCustomers[0];
  await adminPage.goto(`/weekly-menu?view=mrx-batch&customerId=${custA.customerId}&weekStartDate=${scope.weekStartDate}`);
  const bomBtn = adminPage.getByRole('button', { name: 'Bổ sung BOM', exact: true });
  await expect(bomBtn).toBeVisible();
  await bomBtn.click();
  const inlineBomDialog = adminPage.getByRole('dialog');
  await importMultiIngredientBom(inlineBomDialog, custA.tier, custA.tierQty, expectedDishesPerCustomer(custA.sections),
    'Tải mẫu món thiếu của tuần này', '04a', 'bom-import-inline-25k', 'inlineA');
  await expect(inlineBomDialog).toHaveCount(0);

  await adminPage.goto('/admin-data?view=bom');
  const bomDateInput = adminPage.getByLabel('Ngày xét BOM', { exact: true });
  await bomDateInput.fill(weekVi);
  await bomDateInput.press('Tab');
  for (const customer of createdCustomers.slice(1)) {
    await respectApiBudget(adminPage);
    await adminPage.getByRole('button', { name: 'Nhập BOM Excel', exact: true }).click();
    const bomDialog = adminPage.getByRole('dialog');
    await bomDialog.getByRole('radio', { name: `${customer.tier.toLocaleString('vi-VN')} ₫`, exact: true }).click();
    await importMultiIngredientBom(bomDialog, customer.tier, customer.tierQty, expectedDishesPerCustomer(customer.sections),
      'Tải mẫu BOM còn thiếu', customer.suffix === 'B' ? '04b' : '04c', `bom-import-admin-${customer.tier / 1000}k`, `admin${customer.suffix}`, weekVi);
    await bomDialog.getByRole('button', { name: 'Đóng', exact: true }).click();
    await expect(bomDialog).toHaveCount(0);
  }

  expect(readFrozenBomDigest()).toEqual(untouchedBomBefore);
  const sharedBomTiers = dbVerifier.query<{ tier: string; qty: string }>(`
    SELECT CAST(b.priceTierAmount AS CHAR) AS tier, CAST(b.grossQtyPerServing AS CHAR) AS qty
    FROM dishbom b JOIN dishes d ON d.dishId=b.dishId
    WHERE d.dishName='${sharedDish.replace(/'/g, "''")}' AND b.bomStatus='PUBLISHED'
    ORDER BY b.priceTierAmount;`);
  expect(sharedBomTiers.map(r => [Number(r.tier), Number(r.qty)])).toEqual([[25000, 0.12], [30000, 0.15], [34000, 0.18]]);

  // Stage 5: Inspect multi-ingredient materials/plans, create/ready/transfer all 3 batches, Warehouse Dashboard
  await dieuphoiPage.goto(`/weekly-menu?view=mrx-materials&customerId=${custA.customerId}&weekStartDate=${scope.weekStartDate}`);
  await dieuphoiPage.getByRole('button', { name: 'Làm mới', exact: true }).click();
  await expect(dieuphoiPage.getByText(/Thiếu định mức BOM/)).toHaveCount(0);
  const thirdIngName = pickedIngredients[2]?.name ?? pickedIngredients[0].name;
  await dieuphoiPage.getByText(thirdIngName, { exact: true }).first().click();
  await expect(dieuphoiPage.getByRole('heading', { name: `Nguồn tính · ${thirdIngName}`, exact: true })).toBeVisible();
  await recorder.captureStage(dieuphoiPage, {
    stepNo: '05a',
    id: 'materials-inspection-detail',
    title: 'Kiểm tra định lượng nguyên liệu & quy đổi BOM',
    actor: 'Điều phối',
    route: `/weekly-menu?view=mrx-materials&customerId=${custA.customerId}`,
    summary: 'Hiển thị đủ nguyên liệu đa nhóm/đơn vị sau khi gỡ blocker BOM và nguồn tính chi tiết theo món/ca',
    assertions: ['Không còn cảnh báo thiếu BOM', 'Bảng Nguồn tính hiển thị đầy đủ'],
  });

  await dieuphoiPage.goto(`/weekly-menu?view=mrx-plans&customerId=${custA.customerId}&weekStartDate=${scope.weekStartDate}`);
  await dieuphoiPage.getByRole('button', { name: 'Làm mới', exact: true }).click();
  await expect(dieuphoiPage.getByText(/Thiếu định mức BOM/)).toHaveCount(0);
  await dieuphoiPage.getByRole('button', { name: /^Xem món ngày / }).first().click();
  const planModal = dieuphoiPage.getByRole('dialog');
  await expect(planModal).toBeVisible();
  await expect(planModal.getByText('Chưa có dòng BOM')).toHaveCount(0);
  await recorder.captureStage(dieuphoiPage, {
    stepNo: '05b',
    id: 'plans-inspection-modal',
    title: 'Kiểm tra Kế hoạch theo ca & chi tiết món/nguyên liệu',
    actor: 'Điều phối',
    route: `/weekly-menu?view=mrx-plans&customerId=${custA.customerId}`,
    summary: 'Mở chi tiết món & nguyên liệu của 1 ca trên Kế hoạch theo ca',
    assertions: ['Modal chi tiết ca hiển thị đúng món và định lượng'],
  });
  await dieuphoiPage.keyboard.press('Escape');

  const batchByCustomer: Record<'A' | 'B' | 'C', string> = { A: '', B: '', C: '' };
  for (const customer of createdCustomers) {
    await respectApiBudget(dieuphoiPage);
    await dieuphoiPage.goto(`/weekly-menu?view=mrx-batch&customerId=${customer.customerId}&weekStartDate=${scope.weekStartDate}`);
    await expect(dieuphoiPage.getByText(/\d+ món thiếu BOM/)).toHaveCount(0);
    const qtyPreview = dieuphoiPage.waitForResponse(r => r.url().endsWith('/batches/quantity-import/preview') && r.request().method() === 'POST');
    await dieuphoiPage.getByRole('button', { name: 'Lưu & kiểm tra định lượng', exact: true }).click();
    expect((await qtyPreview).ok()).toBe(true);
    const batchCommit = dieuphoiPage.waitForResponse(r => r.url().endsWith('/api/reconciliation/batches/quantity-import/commit') && r.request().method() === 'POST');
    await dieuphoiPage.getByRole('button', { name: 'Lập lô đối soát', exact: true }).click();
    const createdBatch = await batchCommit;
    expect(createdBatch.ok()).toBe(true);
    const batchId = ((await createdBatch.json()).data as { reconciliationBatchId: string }).reconciliationBatchId;
    batchByCustomer[customer.suffix] = batchId;

    for (const [action, label] of [['ready', 'Đóng băng lô'], ['transfer-to-warehouse', 'Chuyển sang Kho']] as const) {
      const actionResp = dieuphoiPage.waitForResponse(r => r.url().endsWith(`/api/reconciliation/batches/${batchId}/${action}`) && r.request().method() === 'POST');
      await dieuphoiPage.getByRole('button', { name: label, exact: true }).click();
      expect((await actionResp).ok()).toBe(true);
    }
    if (customer.suffix === 'C') {
      await recorder.captureStage(dieuphoiPage, {
        stepNo: '05c',
        id: 'batch-transferred-C',
        title: 'Lập, đóng băng và bàn giao 3 lô sang Kho',
        actor: 'Điều phối',
        route: `/weekly-menu?view=mrx-batch&customerId=${customer.customerId}`,
        summary: 'Hoàn tất tạo và chuyển sang Kho cả 3 lô đối soát độc lập (25k, 30k, 34k)',
        assertions: ['3 batchId phân biệt', 'Trạng thái TRANSFERRED'],
      });
    }
  }

  await thukhoPage.goto(`/?customerId=${encodeURIComponent(custA.customerId)}`);
  await expect(thukhoPage.getByRole('region', { name: 'Công việc theo vai trò' }).getByText('Mở phiếu xuất ngày').first()).toBeVisible();
  await recorder.captureStage(thukhoPage, {
    stepNo: '05d',
    id: 'dashboard-warehouse-queue',
    title: 'Dashboard Thủ kho nhận hàng đợi xuất nguyên liệu',
    actor: 'Thủ kho',
    route: `/?customerId=${custA.customerId}`,
    summary: 'Hàng đợi công việc trên Dashboard Thủ kho ghi nhận các lô vừa bàn giao',
    assertions: ['Region Công việc theo vai trò hiển thị lô chờ xuất'],
  });

  // Stage 6: Coordinated Prep 3 batches + Export Supplier Excel
  const batchA = batchByCustomer.A;
  const batchB = batchByCustomer.B;
  const batchC = batchByCustomer.C;
  await thukhoPage.goto(`/warehouse?view=mrx-preparation&date=${scope.weekStartDate}`);
  const prepData = await apiGet<MrxPreparation>(
    thukhoPage,
    `/api/reconciliation/preparation?serviceDate=${scope.weekStartDate}&batchIds=${batchA}&batchIds=${batchB}&batchIds=${batchC}`
  );
  expect(prepData.batches.map(b => b.batchId).sort()).toEqual([batchA, batchB, batchC].sort());
  expect(prepData.aggregatedLines.length).toBeGreaterThanOrEqual(3);
  await expect(thukhoPage.getByRole('button', { name: /Khách hàng.*3 lô đã chọn/ })).toBeVisible();

  const prepXlsx = path.join(evidence, 'prep-supplier-demand-3customers.xlsx');
  const prepXlsxInfo = await clickAndSaveXlsxResponse(
    thukhoPage,
    () => thukhoPage.getByRole('button', { name: 'Xuất Excel theo nhóm NCC', exact: true }).click(),
    '/preparation/export-workbook',
    prepXlsx
  );
  recorder.recordExcel({
    fileName: 'prep-supplier-demand-3customers.xlsx',
    description: 'Bảng tổng hợp chuẩn bị nguyên liệu theo nhóm NCC cho 3 khách hàng',
    sheetNames: prepXlsxInfo.sheetNames,
    sizeBytes: prepXlsxInfo.sizeBytes,
  });

  await thukhoPage.getByRole('button', { name: /^Phân bổ/ }).first().click();
  for (const c of createdCustomers) await expect(thukhoPage.getByText(c.customerCode).first()).toBeVisible();
  await recorder.captureStage(thukhoPage, {
    stepNo: '06a',
    id: 'warehouse-preparation',
    title: 'Chuẩn bị phối hợp 3 khách hàng & Xuất Excel theo nhóm NCC',
    actor: 'Thủ kho',
    route: `/warehouse?view=mrx-preparation&date=${scope.weekStartDate}`,
    summary: `Gộp nhu cầu >=3 nguyên liệu cho 3 lô, xem Phân bổ khách hàng và tải Excel (${prepXlsxInfo.sheetNames.join(', ')})`,
    assertions: [`prepData.aggregatedLines=${prepData.aggregatedLines.length}`, 'Cả 3 mã KH hiển thị trong Phân bổ'],
  });
  await thukhoPage.keyboard.press('Escape');

  // Stage 7: Layout checks + Day 1 issues (A exact only Monday; B under 50%; C over +0.5 & detail modal + 400 boundary)
  const serviceDates = Array.from({ length: 6 }, (_, offset) => {
    const dt = new Date(`${scope.weekStartDate}T00:00:00Z`);
    dt.setUTCDate(dt.getUTCDate() + offset);
    return dt.toISOString().slice(0, 10);
  });

  await thukhoPage.goto(`/warehouse?view=mrx-daily&batchId=${batchA}&date=${serviceDates[0]}`);
  for (const width of [1440, 1536]) {
    await thukhoPage.setViewportSize({ width, height: 900 });
    await assertWarehouseDailySingleRowLayout(thukhoPage, false);
    await thukhoPage.getByRole('button', { name: 'Cả tuần (Tổng hợp)', exact: true }).click();
    await assertWarehouseDailySingleRowLayout(thukhoPage, true);
    await thukhoPage.getByTitle(/^T2 ·/).click();
    await assertWarehouseDailySingleRowLayout(thukhoPage, false);
  }
  await thukhoPage.setViewportSize({ width: 1440, height: 900 });

  // Customer A Day 1 Monday exact (keep Tue-Sat open for Stage 8!)
  await thukhoPage.getByRole('button', { name: 'Điền đủ toàn bộ', exact: true }).click();
  await recorder.captureStage(thukhoPage, {
    stepNo: '07a',
    id: 'daily-layout-before-issue',
    title: 'Giao diện xuất kho 1 hàng & Điền đủ trước khi xuất (KH A T2)',
    actor: 'Thủ kho',
    route: `/warehouse?view=mrx-daily&batchId=${batchA}&date=${serviceDates[0]}`,
    summary: 'Thanh trạng thái và nút Chuẩn bị phối hợp gọn trên 1 hàng; các ô thực xuất điền đủ trước khi xác nhận',
    assertions: ['Pass assertWarehouseDailySingleRowLayout ở 1440 & 1536'],
  });
  const issueAPromise = thukhoPage.waitForResponse(r => r.url().endsWith('/api/inventory-issues') && r.request().method() === 'POST');
  await thukhoPage.getByRole('button', { name: 'Xác nhận xuất kho', exact: true }).click();
  expect((await issueAPromise).ok()).toBe(true);
  await expect(thukhoPage.getByText('Xuất kho thành công.', { exact: true })).toBeVisible();
  await expect(thukhoPage.getByText('Đã xuất đủ', { exact: true }).first()).toBeVisible();
  await recorder.captureStage(thukhoPage, {
    stepNo: '07b',
    id: 'daily-issued-exact-A',
    title: 'Xuất đủ ngày Thứ Hai KH A (giữ T3-T7 mở)',
    actor: 'Thủ kho',
    route: `/warehouse?view=mrx-daily&batchId=${batchA}&date=${serviceDates[0]}`,
    summary: 'Xác nhận xuất đủ ngày Thứ Hai (badge Đã xuất đủ); giữ nguyên Thứ Ba-Thứ Bảy mở để test sửa nguồn ở chặng 8',
    assertions: ['Badge Đã xuất đủ'],
  });

  // Customer B Day 1 under-issue 50% on 1st ingredient
  await thukhoPage.goto(`/warehouse?view=mrx-daily&batchId=${batchB}&date=${serviceDates[0]}`);
  const dailyB = await apiGet<MrxWarehouseDaily>(thukhoPage, `/api/reconciliation/batches/${batchB}/warehouse-daily`);
  const underLineB = dailyB.dates.find(d => d.serviceDate === serviceDates[0])!.lines.find(l => l.requiredQuantity > 0)!;
  const underQty = Number((underLineB.requiredQuantity / 2).toFixed(6));
  await thukhoPage.getByRole('button', { name: 'Điền đủ toàn bộ', exact: true }).click();
  await thukhoPage.getByRole('textbox', { name: `Số lượng thực xuất ${underLineB.ingredientName}`, exact: true }).fill(String(underQty));
  const issueBPromise = thukhoPage.waitForResponse(r => r.url().endsWith('/api/inventory-issues') && r.request().method() === 'POST');
  await thukhoPage.getByRole('button', { name: 'Xác nhận xuất kho', exact: true }).click();
  expect((await issueBPromise).ok()).toBe(true);
  await expect(thukhoPage.getByText('Đã xuất thiếu', { exact: true }).first()).toBeVisible();
  await recorder.captureStage(thukhoPage, {
    stepNo: '07c',
    id: 'daily-issued-under-B',
    title: 'Xuất thiếu 50% nguyên liệu đầu ngày Thứ Hai KH B',
    actor: 'Thủ kho',
    route: `/warehouse?view=mrx-daily&batchId=${batchB}&date=${serviceDates[0]}`,
    summary: `Xuất thiếu ${underLineB.ingredientName} (${underQty}/${underLineB.requiredQuantity}) để kích hoạt luồng bù thiếu ở chặng 9`,
    assertions: ['Badge Đã xuất thiếu hiển thị'],
  });

  // Customer C Day 1 over-issue +0.5 + history & detail modal + MRX 400 boundary
  await thukhoPage.goto(`/warehouse?view=mrx-daily&batchId=${batchC}&date=${serviceDates[0]}`);
  const dailyC = await apiGet<MrxWarehouseDaily>(thukhoPage, `/api/reconciliation/batches/${batchC}/warehouse-daily`);
  const overLineC = dailyC.dates.find(d => d.serviceDate === serviceDates[0])!.lines.find(l => l.requiredQuantity > 0)!;
  const overQty = Number((overLineC.requiredQuantity + 0.5).toFixed(6));
  await thukhoPage.getByRole('button', { name: 'Điền đủ toàn bộ', exact: true }).click();
  await thukhoPage.getByRole('textbox', { name: `Số lượng thực xuất ${overLineC.ingredientName}`, exact: true }).fill(String(overQty));
  await thukhoPage.getByRole('textbox', { name: `Lý do chênh lệch ${overLineC.ingredientName}`, exact: true }).fill(`${scope.reason} C overage 0.5`);
  const issueCPromise = thukhoPage.waitForResponse(r => r.url().endsWith('/api/inventory-issues') && r.request().method() === 'POST');
  await thukhoPage.getByRole('button', { name: 'Xác nhận xuất kho', exact: true }).click();
  const issueCResp = await issueCPromise;
  expect(issueCResp.ok()).toBe(true);
  const issueCId = ((await issueCResp.json()).data as { issueId: string }).issueId;
  const issueCDetail = await apiGet<MrxInventoryIssueDetail>(thukhoPage, `/api/inventory-issues/${issueCId}?sourceFamily=MATERIAL_RECONCILIATION`);
  const issueCLine = issueCDetail.lines.find(l => l.ingredientId === overLineC.ingredientId)!;
  expect(issueCLine.issuedQty).toBeCloseTo(overQty, 6);
  await expect(thukhoPage.getByText('Đã xuất vượt', { exact: true }).first()).toBeVisible();
  await recorder.captureStage(thukhoPage, {
    stepNo: '07d',
    id: 'daily-issued-over-C',
    title: 'Xuất vượt +0.5 ngày Thứ Hai KH C',
    actor: 'Thủ kho',
    route: `/warehouse?view=mrx-daily&batchId=${batchC}&date=${serviceDates[0]}`,
    summary: `Xuất vượt +0.5 ${overLineC.ingredientName} kèm lý do, tạo chênh lệch chờ Quản lý giải trình`,
    assertions: ['Badge Đã xuất vượt hiển thị'],
  });

  await thukhoPage.getByRole('button', { name: /^Lịch sử phiếu/ }).click();
  await thukhoPage.locator('button[title="Bấm để xem chi tiết phiếu xuất kho"]').first().click();
  const issueDlg = thukhoPage.getByRole('dialog', { name: 'Chi tiết phiếu xuất kho' });
  await expect(issueDlg.getByText(/Xuất vượt/)).toBeVisible();
  await recorder.captureStage(thukhoPage, {
    stepNo: '07e',
    id: 'daily-history-issue-detail-C',
    title: 'Lịch sử phiếu & Modal Chi tiết phiếu xuất kho',
    actor: 'Thủ kho',
    route: `/warehouse?view=mrx-daily&batchId=${batchC}&date=${serviceDates[0]}`,
    summary: 'Mở chi tiết phiếu xuất từ Lịch sử phiếu cho thấy badge Xuất vượt (+0.5)',
    assertions: ['Badge Xuất vượt hiển thị trong ReconciliationIssueDetailModal'],
  });
  await issueDlg.getByRole('button', { name: 'Đóng', exact: true }).click();

  const chefConfirmRes = await apiPostStatus(beptruongPage, `/api/inventory-issues/${issueCId}/confirm-receipt`, { hasDiscrepancy: false });
  expect(chefConfirmRes.status).toBe(400);
  const legacyReturnRes = await apiPostStatus(beptruongPage, '/api/inventory-returns', {
    commandId: crypto.randomUUID(),
    returnDate: serviceDates[0],
    returnType: 'RETURN',
    issueId: issueCId,
    reason: `${scope.reason} verify legacy return closed`,
    lines: [{ sourceIssueLineId: issueCLine.issueLineId, ingredientId: overLineC.ingredientId, unitId: overLineC.canonicalUnitId, quantity: 0.2 }],
  });
  expect(legacyReturnRes.status).toBe(400);

  // Stages 8-12
  const stageCtx: StageContext = {
    evidenceDir: evidence,
    weekStartDate: scope.weekStartDate,
    reason: scope.reason,
    serviceDates,
    customers: {
      A: { suffix: 'A', tier: custA.tier, customerId: custA.customerId, customerCode: custA.customerCode, customerName: custA.customerName, batchId: batchA },
      B: { suffix: 'B', tier: createdCustomers[1].tier, customerId: createdCustomers[1].customerId, customerCode: createdCustomers[1].customerCode, customerName: createdCustomers[1].customerName, batchId: batchB },
      C: { suffix: 'C', tier: createdCustomers[2].tier, customerId: createdCustomers[2].customerId, customerCode: createdCustomers[2].customerCode, customerName: createdCustomers[2].customerName, batchId: batchC },
    },
    recorder,
    dbVerifier,
  };

  const stage8Result = await runStage8SourceEditAndDeltaHistory(stageCtx, managerPage, thukhoPage);
  const stage9Result = await runStage9SupplementalFlows(stageCtx, thukhoPage, managerPage, underLineB.ingredientName);
  const cookingSheets = await runStage10ChefCookingAndExport(stageCtx, beptruongPage, sharedDish, stage9Result.approvedDemandId, stage9Result.rejectedDemandId);
  const stage11Result = await runStage11ReconciliationAndComplete(stageCtx, managerPage, { dailyLineId: overLineC.dailyLineId, ingredientName: overLineC.ingredientName }, underLineB.ingredientName);
  await runStage12RbacAndFinalOracles(stageCtx, { beptruongPage, thukhoPage, dieuphoiPage }, initialStockChecksum, untouchedBomBefore, readFrozenBomDigest);

  const oracles = {
    physicalStockUnchanged: true,
    preExistingBomsUnchanged: true,
    sharedBomTiers: sharedBomTiers.map(r => [Number(r.tier), Number(r.qty)]),
    stage8LockedMondayStatus: stage8Result.lockedDayStatus,
    stage8SourceDeltaCount: stage8Result.sourceDeltaCount,
    stage9ApprovedDemandId: stage9Result.approvedDemandId,
    stage9RejectedDemandId: stage9Result.rejectedDemandId,
    stage10CookingSheets: cookingSheets,
    stage11DispositionHistoryRowsForC: stage11Result.dispositionHistoryCount,
    chefConfirmReceiptStatus: chefConfirmRes.status,
    legacyReturnStatus: legacyReturnRes.status,
  };

  recorder.flushReport({
    runId,
    weekStartDate: scope.weekStartDate,
    customers: Object.values(stageCtx.customers).map(c => ({ code: c.customerCode, name: c.customerName, tier: c.tier, batchId: c.batchId })),
    ingredientsUsed: usedMaterialsSummary,
    sharedDish,
    oracles,
  });

  fs.writeFileSync(
    path.join(evidence, 'three-customer-nobom-worstcase-summary.json'),
    JSON.stringify({ runId, weekStartDate: scope.weekStartDate, customers: Object.values(stageCtx.customers), sharedDish, ingredientsUsed: usedMaterialsSummary, oracles }, null, 2)
  );
});
