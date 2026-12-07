import { execFileSync } from 'node:child_process';
import fs from 'node:fs';
import { expect, type Page } from '@playwright/test';

export interface WeeklyMenuSectionDishes {
  savoryMorning: string[];
  vegMorning: string[];
  savoryAfternoon: string[];
  vegAfternoon: string[];
}

export interface MissingBomFillTarget {
  dishName: string;
  dishCode?: string;
  ingredientOption: string;
  unitLabel: string;
  qty: number;
}

function runPowerShellJson<T>(scriptBody: string, payload: unknown): T {
  const input = Buffer.from(JSON.stringify(payload), 'utf8').toString('base64');
  const script = `
    $ErrorActionPreference = 'Stop'
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $p = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('${input}')) | ConvertFrom-Json
    $__out = (& {
      ${scriptBody}
    }) -join ''
    [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($__out))
  `;
  const raw = execFileSync(
    'powershell.exe',
    ['-NoProfile', '-NonInteractive', '-EncodedCommand', Buffer.from(script, 'utf16le').toString('base64')],
    { windowsHide: true, timeout: 30_000, encoding: 'utf8' }
  );
  const json = Buffer.from(raw.trim(), 'base64').toString('utf8');
  return JSON.parse(json) as T;
}

export function assertSingleSheetWeeklyTemplate(xlsxPath: string, expectedTierTag: string): void {
  const result = runPowerShellJson<{ entries: string[]; sheetNames: string[] }>(`
    $zip = [IO.Compression.ZipFile]::OpenRead($p.xlsxPath)
    try {
      $entries = @($zip.Entries | ForEach-Object { $_.FullName })
      $wbEntry = $zip.GetEntry('xl/workbook.xml')
      if ($null -eq $wbEntry) { throw 'xl/workbook.xml missing' }
      $reader = [IO.StreamReader]::new($wbEntry.Open())
      try { [xml]$wb = $reader.ReadToEnd() } finally { $reader.Dispose() }
      $ns = [Xml.XmlNamespaceManager]::new($wb.NameTable)
      $ns.AddNamespace('s', 'http://schemas.openxmlformats.org/spreadsheetml/2006/main')
      $sheets = @($wb.SelectNodes('//s:sheets/s:sheet', $ns) | ForEach-Object { $_.GetAttribute('name') })
      @{ entries = $entries; sheetNames = $sheets } | ConvertTo-Json -Compress
    } finally { $zip.Dispose() }
  `, { xlsxPath });

  expect(result.entries).toContain('xl/worksheets/sheet1.xml');
  expect(result.entries).not.toContain('xl/worksheets/sheet2.xml');
  expect(result.sheetNames).toHaveLength(1);
  expect(result.sheetNames[0].toLowerCase()).toContain(expectedTierTag.toLowerCase());
}

export function verifyXlsxWorkbookSheets(xlsxPath: string): {
  sheetNames: string[];
  entryNames: string[];
  sizeBytes: number;
} {
  const stats = fs.statSync(xlsxPath);
  expect(stats.size, `Excel artifact ${xlsxPath} must be non-empty`).toBeGreaterThan(0);
  const result = runPowerShellJson<{ entries: string[]; sheetNames: string[] }>(`
    $zip = [IO.Compression.ZipFile]::OpenRead($p.xlsxPath)
    try {
      $entries = @($zip.Entries | ForEach-Object { $_.FullName })
      $wbEntry = $zip.GetEntry('xl/workbook.xml')
      if ($null -eq $wbEntry) { throw 'xl/workbook.xml missing' }
      $reader = [IO.StreamReader]::new($wbEntry.Open())
      try { [xml]$wb = $reader.ReadToEnd() } finally { $reader.Dispose() }
      $ns = [Xml.XmlNamespaceManager]::new($wb.NameTable)
      $ns.AddNamespace('s', 'http://schemas.openxmlformats.org/spreadsheetml/2006/main')
      $sheets = @($wb.SelectNodes('//s:sheets/s:sheet', $ns) | ForEach-Object { $_.GetAttribute('name') })
      @{ entries = $entries; sheetNames = $sheets } | ConvertTo-Json -Compress
    } finally { $zip.Dispose() }
  `, { xlsxPath });
  expect(result.sheetNames.length).toBeGreaterThan(0);
  return {
    sheetNames: result.sheetNames,
    entryNames: result.entries,
    sizeBytes: stats.size,
  };
}

export function populateWeeklyMenuTemplate(
  sourceXlsx: string,
  destXlsx: string,
  sections: WeeklyMenuSectionDishes
): void {
  fs.copyFileSync(sourceXlsx, destXlsx);
  const rowAssignments: Array<{ rowNumber: number; merged: boolean; dishName: string }> = [];
  const registerSection = (startRow: number, dishes: string[]) => {
    for (let slot = 0; slot < Math.min(5, dishes.length); slot++) {
      const dishName = dishes[slot]?.trim();
      if (!dishName) continue;
      rowAssignments.push({
        rowNumber: startRow + slot,
        merged: slot === 4,
        dishName,
      });
    }
  };
  registerSection(9, sections.savoryMorning);
  registerSection(15, sections.vegMorning);
  registerSection(22, sections.savoryAfternoon);
  registerSection(28, sections.vegAfternoon);

  runPowerShellJson<{ updatedRows: number }>(`
    $zip = [IO.Compression.ZipFile]::Open($p.destXlsx, 'Update')
    try {
      $entry = $zip.GetEntry('xl/worksheets/sheet1.xml')
      if ($null -eq $entry) { throw 'xl/worksheets/sheet1.xml missing' }
      $reader = [IO.StreamReader]::new($entry.Open())
      try { [xml]$sheet = $reader.ReadToEnd() } finally { $reader.Dispose() }
      $nsUri = $sheet.worksheet.NamespaceURI
      $sheetData = $sheet.worksheet.sheetData
      $updated = 0
      foreach ($spec in $p.rowAssignments) {
        $rowNode = @($sheetData.row | Where-Object { [int]$_.r -eq [int]$spec.rowNumber })
        if ($rowNode.Count -ne 1) { throw "Template row missing: $($spec.rowNumber)" }
        $cols = if ($spec.merged) { @('D') } else { @('D','E','F','G','H','I') }
        foreach ($col in $cols) {
          $ref = "$col$($spec.rowNumber)"
          $cell = @($rowNode[0].c | Where-Object { $_.r -eq $ref })
          if ($cell.Count -ne 1) { throw "Template cell missing: $ref" }
          $targetCell = $cell[0]
          while ($targetCell.HasChildNodes) { [void]$targetCell.RemoveChild($targetCell.FirstChild) }
          $targetCell.SetAttribute('t', 'inlineStr')
          $inline = $sheet.CreateElement('is', $nsUri)
          $text = $sheet.CreateElement('t', $nsUri)
          $text.InnerText = [string]$spec.dishName
          [void]$inline.AppendChild($text)
          [void]$targetCell.AppendChild($inline)
        }
        $updated++
      }
      $entry.Delete()
      $writer = [IO.StreamWriter]::new($zip.CreateEntry('xl/worksheets/sheet1.xml').Open(), [Text.UTF8Encoding]::new($false))
      try { $sheet.Save($writer) } finally { $writer.Dispose() }
      @{ updatedRows = $updated } | ConvertTo-Json -Compress
    } finally { $zip.Dispose() }
  `, { destXlsx, rowAssignments });
}

export function readMissingBomCatalogOptions(bomXlsxPath: string): {
  ingredients: string[];
  units: string[];
  missingDishes: Array<{ rowNumber: number; dishName: string; dishCode: string }>;
} {
  return runPowerShellJson(`
    $zip = [IO.Compression.ZipFile]::OpenRead($p.bomXlsxPath)
    try {
      function Read-CellText($cell, $shared) {
        if ($null -eq $cell) { return '' }
        $type = $cell.GetAttribute('t')
        if ($type -eq 'inlineStr') {
          if ($cell.is) { return [string]$cell.is.InnerText }
          return ''
        }
        if ($type -eq 's' -and $null -ne $cell.v) {
          return [string]$shared[[int]$cell.v]
        }
        if ($cell.v) { return [string]$cell.v }
        return ''
      }
      $shared = @()
      $ssEntry = $zip.GetEntry('xl/sharedStrings.xml')
      if ($null -ne $ssEntry) {
        $sr = [IO.StreamReader]::new($ssEntry.Open())
        try { [xml]$ssXml = $sr.ReadToEnd() } finally { $sr.Dispose() }
        $shared = @($ssXml.sst.si | ForEach-Object { $_.InnerText })
      }
      $s3Entry = $zip.GetEntry('xl/worksheets/sheet3.xml')
      $ingredients = @()
      $units = @()
      if ($null -ne $s3Entry) {
        $r3 = [IO.StreamReader]::new($s3Entry.Open())
        try { [xml]$s3 = $r3.ReadToEnd() } finally { $r3.Dispose() }
        foreach ($row in $s3.worksheet.sheetData.row) {
          if ([int]$row.r -lt 2) { continue }
          $a = Read-CellText (@($row.c | Where-Object { $_.r -eq "A$($row.r)" })[0]) $shared
          $b = Read-CellText (@($row.c | Where-Object { $_.r -eq "B$($row.r)" })[0]) $shared
          if (-not [string]::IsNullOrWhiteSpace($a)) { $ingredients += $a }
          if (-not [string]::IsNullOrWhiteSpace($b)) { $units += $b }
        }
      }
      $s1Entry = $zip.GetEntry('xl/worksheets/sheet1.xml')
      $r1 = [IO.StreamReader]::new($s1Entry.Open())
      try { [xml]$s1 = $r1.ReadToEnd() } finally { $r1.Dispose() }
      $missingDishes = @()
      foreach ($row in $s1.worksheet.sheetData.row) {
        $rn = [int]$row.r
        if ($rn -lt 5) { continue }
        $name = Read-CellText (@($row.c | Where-Object { $_.r -eq "A$rn" })[0]) $shared
        $code = Read-CellText (@($row.c | Where-Object { $_.r -eq "G$rn" })[0]) $shared
        $missingDishes += @{ rowNumber = $rn; dishName = $name; dishCode = $code }
      }
      @{ ingredients = $ingredients; units = $units; missingDishes = $missingDishes } | ConvertTo-Json -Compress -Depth 4
    } finally { $zip.Dispose() }
  `, { bomXlsxPath });
}

export function populateMissingBomTemplate(
  sourceXlsx: string,
  destXlsx: string,
  targets: MissingBomFillTarget[]
): Array<{ rowNumber: number; dishName: string; dishCode: string }> {
  const catalog = readMissingBomCatalogOptions(sourceXlsx);
  const chosenRows: Array<{
    rowNumber: number;
    dishName: string;
    dishCode: string;
    ingredientOption: string;
    unitLabel: string;
    qty: number;
  }> = [];
  const usedRows = new Set<number>();

  for (const target of targets) {
    const match = catalog.missingDishes.find(row => {
      if (usedRows.has(row.rowNumber)) return false;
      if (target.dishCode && row.dishCode.trim().toLowerCase() === target.dishCode.trim().toLowerCase()) return true;
      return row.dishName.trim().toLowerCase() === target.dishName.trim().toLowerCase();
    });
    expect(match, `Missing BOM dish "${target.dishName}" (${target.dishCode ?? '-'}) must appear in missing template`).toBeDefined();
    usedRows.add(match!.rowNumber);
    chosenRows.push({
      rowNumber: match!.rowNumber,
      dishName: match!.dishName,
      dishCode: match!.dishCode,
      ingredientOption: target.ingredientOption,
      unitLabel: target.unitLabel,
      qty: target.qty,
    });
  }

  fs.copyFileSync(sourceXlsx, destXlsx);
  runPowerShellJson<{ keptRows: number }>(`
    $zip = [IO.Compression.ZipFile]::Open($p.destXlsx, 'Update')
    try {
      $entry = $zip.GetEntry('xl/worksheets/sheet1.xml')
      $reader = [IO.StreamReader]::new($entry.Open())
      try { [xml]$sheet = $reader.ReadToEnd() } finally { $reader.Dispose() }
      $nsUri = $sheet.worksheet.NamespaceURI
      $sheetData = $sheet.worksheet.sheetData
      $keepNumbers = @($p.chosenRows | ForEach-Object { [int]$_.rowNumber })
      foreach ($row in @($sheetData.row)) {
        $rn = [int]$row.r
        if ($rn -ge 5 -and ($keepNumbers -notcontains $rn)) {
          [void]$sheetData.RemoveChild($row)
        }
      }
      foreach ($spec in $p.chosenRows) {
        $rowNode = @($sheetData.row | Where-Object { [int]$_.r -eq [int]$spec.rowNumber })[0]
        $values = @{
          B = [string]$spec.ingredientOption
          C = [string]$spec.unitLabel
          D = ([double]$spec.qty).ToString([Globalization.CultureInfo]::InvariantCulture)
        }
        foreach ($col in 'B','C','D') {
          $ref = "$col$($spec.rowNumber)"
          $cell = @($rowNode.c | Where-Object { $_.r -eq $ref })[0]
          while ($cell.HasChildNodes) { [void]$cell.RemoveChild($cell.FirstChild) }
          $cell.SetAttribute('t', 'inlineStr')
          $inline = $sheet.CreateElement('is', $nsUri)
          $text = $sheet.CreateElement('t', $nsUri)
          $text.InnerText = $values[$col]
          [void]$inline.AppendChild($text)
          [void]$cell.AppendChild($inline)
        }
      }
      $entry.Delete()
      $writer = [IO.StreamWriter]::new($zip.CreateEntry('xl/worksheets/sheet1.xml').Open(), [Text.UTF8Encoding]::new($false))
      try { $sheet.Save($writer) } finally { $writer.Dispose() }
      @{ keptRows = $keepNumbers.Count } | ConvertTo-Json -Compress
    } finally { $zip.Dispose() }
  `, { destXlsx, chosenRows });

  return chosenRows.map(({ rowNumber, dishName, dishCode }) => ({ rowNumber, dishName, dishCode }));
}

export async function assertSingleRowRightAlignedButton(
  page: Page,
  headingText: string,
  buttonName: string,
  expectNoBorderLeft: boolean
): Promise<void> {
  const heading = page.getByText(headingText, { exact: true });
  const button = page.getByRole('button', { name: buttonName, exact: true });
  await expect(heading).toBeVisible();
  await expect(button).toBeVisible();

  const metrics = await button.evaluate((btn, expectedHeading) => {
    const subbar = btn.closest('.border-b.bg-slate-50') as HTMLElement | null;
    if (!subbar) throw new Error('Subbar container not found');
    const headingEl = Array.from(subbar.querySelectorAll('span, h2, h3')).find(
      el => el.textContent?.trim() === expectedHeading
    );
    if (!headingEl) throw new Error(`Heading "${expectedHeading}" not found inside subbar`);
    const subRect = subbar.getBoundingClientRect();
    const hRect = headingEl.getBoundingClientRect();
    const bRect = btn.getBoundingClientRect();
    const actionWrap = btn.parentElement!;
    return {
      hasToolsSubbar: subbar.classList.contains('mrx-tools-subbar'),
      headingY: hRect.y,
      buttonY: bRect.y,
      buttonX: bRect.x,
      headingRight: hRect.right,
      buttonRight: bRect.right,
      subbarRight: subRect.right,
      hasBorderLeft: actionWrap.classList.contains('border-l'),
      overflow: document.documentElement.scrollWidth - document.documentElement.clientWidth,
    };
  }, headingText);

  expect(metrics.hasToolsSubbar).toBe(false);
  expect(Math.abs(metrics.headingY - metrics.buttonY)).toBeLessThan(18);
  expect(metrics.buttonX).toBeGreaterThan(metrics.headingRight);
  expect(metrics.subbarRight - metrics.buttonRight).toBeLessThanOrEqual(40);
  if (expectNoBorderLeft) expect(metrics.hasBorderLeft).toBe(false);
  expect(metrics.overflow).toBeLessThanOrEqual(1);
}

export async function assertWarehouseDailySingleRowLayout(page: Page, weeklyMode = false): Promise<void> {
  const prepBtn = page.getByRole('button', { name: 'Chuẩn bị phối hợp', exact: true });
  const demandTab = page.getByRole('button', { name: 'Định lượng xuất ca', exact: true });
  const findBox = page.getByRole('searchbox', { name: 'Tìm kiếm nguyên liệu xuất kho', exact: true });
  await expect(prepBtn).toBeVisible();
  await expect(demandTab).toBeVisible();
  await expect(findBox).toBeVisible();

  const metrics = await prepBtn.evaluate((btn, isWeekly) => {
    const subbar = btn.closest('.border-b.bg-slate-50') as HTMLElement | null;
    if (!subbar) throw new Error('Warehouse subbar not found');
    const tabBtn = Array.from(subbar.querySelectorAll('button')).find(
      el => el.textContent?.trim() === 'Định lượng xuất ca'
    )!;
    const searchInput = document.querySelector('input[type="search"]')!;
    const findBar = searchInput.closest('.border-b.bg-slate-50') as HTMLElement | null;
    if (!findBar) throw new Error('LocalFindBar not found');
    const subRect = subbar.getBoundingClientRect();
    const tabRect = tabBtn.getBoundingClientRect();
    const btnRect = btn.getBoundingClientRect();
    return {
      hasToolsSubbar: subbar.classList.contains('mrx-tools-subbar'),
      subbarHeight: subRect.height,
      tabY: tabRect.y,
      btnY: btnRect.y,
      subbarRight: subRect.right,
      btnRight: btnRect.right,
      hasBorderLeft: btn.parentElement!.classList.contains('border-l'),
      findBarText: findBar.textContent ?? '',
      expectsWeekly: isWeekly,
      overflow: document.documentElement.scrollWidth - document.documentElement.clientWidth,
    };
  }, weeklyMode);

  expect(metrics.hasToolsSubbar).toBe(false);
  expect(Math.abs(metrics.tabY - metrics.btnY)).toBeLessThan(18);
  expect(metrics.subbarHeight).toBeLessThanOrEqual(60);
  expect(metrics.subbarRight - metrics.btnRight).toBeLessThanOrEqual(40);
  expect(metrics.hasBorderLeft).toBe(false);
  if (weeklyMode) {
    expect(metrics.findBarText).toMatch(/Mã lô:/);
    expect(metrics.findBarText).toMatch(/Tổng nguyên liệu:/);
  } else {
    expect(metrics.findBarText).toMatch(/Phiên bản:/);
    expect(metrics.findBarText).toMatch(/Mặt hàng ca:/);
  }
  expect(metrics.overflow).toBeLessThanOrEqual(1);
}
