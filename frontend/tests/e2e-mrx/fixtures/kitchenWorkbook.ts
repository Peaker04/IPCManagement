import { execFileSync } from 'node:child_process';
import { expect } from '@playwright/test';
import { materialQuantityMicros, type CoverageDish, type CoverageSource, type MenuCoverageManifest } from './menuCoverage';
import { parseCookingFile } from './mrxWorkflow';

type Recipe = Omit<CoverageDish, 'materials'> & {
  materials: (CoverageDish['materials'][number] & { ingredientName: string; unitName: string })[];
};

function unitLabel(name: string): string {
  return ({ kilogram: 'kg', kilograms: 'kg', gram: 'g', grams: 'g', liter: 'lít',
    litre: 'lít', liters: 'lít', litres: 'lít', milliliter: 'ml', millilitre: 'ml',
    milliliters: 'ml', millilitres: 'ml' } as Record<string, string>)[name.trim().toLowerCase()] ?? name.trim();
}

export function assertKitchenWorkbook(
  file: string,
  orders: { customer: { code: string }; manifest: MenuCoverageManifest }[],
  recipes: Recipe[],
  scope?: Pick<CoverageSource, 'date' | 'shift'>,
) {
  const literal = "'" + file.replace(/'/g, "''") + "'";
  const script = `Add-Type -AssemblyName System.IO.Compression.FileSystem;
  [Console]::OutputEncoding=[Text.UTF8Encoding]::new($false);
  $zip=[IO.Compression.ZipFile]::OpenRead(${literal});
  function Read-XmlPart($name) {
    $reader=[IO.StreamReader]::new($zip.GetEntry($name).Open())
    try{[xml]$reader.ReadToEnd()}finally{$reader.Dispose()}
  }
  try {
    $workbook=Read-XmlPart 'xl/workbook.xml';
    $sheets=@($workbook.workbook.sheets.sheet | ForEach-Object {
      $sheet=Read-XmlPart ('xl/worksheets/sheet'+$_.sheetId+'.xml');
      @{name=$_.name; merges=@($sheet.SelectNodes('//*[local-name()="mergeCell"]') | ForEach-Object {$_.GetAttribute('ref')});
        breaks=@($sheet.SelectNodes('//*[local-name()="rowBreaks"]/*[local-name()="brk"]') | ForEach-Object {[int]$_.GetAttribute('id')})}
    });
    ConvertTo-Json -Compress -Depth 4 -InputObject $sheets
  }finally{$zip.Dispose()}`;
  const layouts = JSON.parse(execFileSync('powershell.exe', ['-NoProfile', '-NonInteractive', '-EncodedCommand',
    Buffer.from(script, 'utf16le').toString('base64')], { encoding: 'utf8', windowsHide: true })) as SheetLayout[];
  const sorted = [...orders].sort((a, b) => a.customer.code === b.customer.code ? 0 : a.customer.code < b.customer.code ? -1 : 1);
  expect(layouts).toHaveLength(sorted.length);
  expect(sorted).toHaveLength(3);
  return {
    sheets: layouts.map((layout, index) => {
      const order = sorted[index];
      const worksheet = parseCookingFile(file, 'xlsx', ([1, 2, 3] as const)[index]);
      return assertCustomerSheet(worksheet, layout, order, recipes, scope);
    }),
    sourceSlots: orders.map(order => order.manifest.source.length),
    inputMerges: orders.map(order => order.manifest.merges),
  };
}

type SheetLayout = { name: string; merges: string[]; breaks: number[] };

function assertCustomerSheet(
  worksheet: string[][],
  layout: SheetLayout,
  { customer, manifest }: { customer: { code: string }; manifest: MenuCoverageManifest },
  recipes: Recipe[],
  scope?: Pick<CoverageSource, 'date' | 'shift'>,
) {
  expect(layout.name).toBe(`Phiếu nấu ${customer.code}`.slice(0, 31));
  expect(worksheet[0]).toEqual(['Món', `Số suất ${customer.code}`, 'Nguyên liệu · ĐVT', 'Định lượng / suất', 'Tổng cần', 'Ghi chú']);
  expect(worksheet[1]).toEqual(['', '', '', '', '', '']);
  const pending = new Map<string, { servings: number; recipe: Recipe }>();
  for (const { date, shift, variant, dishCode } of manifest.source) {
    if (scope && (date !== scope.date || shift !== scope.shift)) continue;
    const recipe = recipes.find(dish => dish.code === dishCode)!;
    const weekday = new Date(date).getUTCDay() + 1;
    const heading = `Thứ ${weekday} · ${date.split('-').reverse().join('/')} · ${shift === 'MORNING' ? 'Ca sáng' : 'Ca chiều'} · ${variant === 'savory' ? 'Mặn' : 'Chay'}`;
    const key = `${heading}/${recipe.name}`;
    const servings = manifest.servings.find(row => row.date === date && row.shift === shift)![variant];
    pending.set(key, { servings, recipe });
  }
  expect(worksheet.some(row => /\n(?:Công thức|Cụm) \d+/.test(row[0]))).toBe(false);
  const sections = new Set<string>();
  const days = new Set<string>();
  const expectedMerges = new Set(['A1:A2', 'B1:B2', 'C1:C2', 'D1:D2', 'E1:E2', 'F1:F2']);
  let day = '';
  let heading = '';
  let block: { name: string; ingredients: string[][]; servings: number; recipe: Recipe } | undefined;
  const verifyIngredients = () => {
    if (!block) return;
    const expected = block.recipe.materials.map(material => {
      const rate = Number(material.grossQtyPerServing) * Number(material.sourceRate) / Number(material.targetRate);
      const total = materialQuantityMicros(material.grossQtyPerServing, block!.servings,
        material.sourceRate, material.targetRate);
      return JSON.stringify([`${material.ingredientName} (${unitLabel(material.unitName)})`, rate.toPrecision(13), total.toString()]);
    }).sort();
    const actual = block.ingredients.map(([name, rate, total]) =>
      JSON.stringify([name, Number(rate).toPrecision(13), materialQuantityMicros(total, 1, '1', '1').toString()])).sort();
    expect(actual, `${heading} / ${block.name} ingredients`).toEqual(expected);
    block = undefined;
  };
  for (let index = 2; index < worksheet.length; index++) {
    const row = worksheet[index];
    const rowNumber = index + 1;
    if (row[0] && !row[1] && !row[2]) {
      verifyIngredients();
      if (row[0].startsWith('Thứ ')) {
        expect(row[0]).toMatch(/^Thứ [2-7] · \d{2}\/\d{2}\/\d{4}$/);
        expect(days.has(row[0]), 'The day banner must appear once').toBe(false);
        day = row[0];
        days.add(day);
        heading = '';
      } else {
        expect(day).not.toBe('');
        expect(row[0]).toMatch(/^Ca (sáng|chiều) · (Chay|Mặn)$/);
        heading = `${day} · ${row[0]}`;
        expect(sections.has(heading), 'The shift/variant heading must appear once per day').toBe(false);
        sections.add(heading);
      }
      expect(row.slice(1).every(value => value === '')).toBe(true);
      expectedMerges.add(`A${rowNumber}:F${rowNumber}`);
      continue;
    }
    if (row[1]) {
      verifyIngredients();
      const key = `${heading}/${row[0]}`;
      const expected = pending.get(key);
      expect(expected, `Unexpected or duplicate dish ${key}`).toBeDefined();
      const { servings, recipe } = expected!;
      expect(Number(row[1])).toBe(servings);
      expect(row[5]).toBe('–');
      pending.delete(key);
      block = { name: row[0], ingredients: [], servings, recipe };
    } else expect(row[0], 'A dish must have one uninterrupted block').toBe('');
    expect(block, `Ingredient row ${rowNumber} must belong to a dish`).toBeDefined();
    block!.ingredients.push(row.slice(2, 5));
    if (!row[0]) continue;
    let last = index;
    while (last + 1 < worksheet.length && !worksheet[last + 1][0]) last++;
    if (last > index) {
      for (const column of ['A', 'B', 'F']) expectedMerges.add(`${column}${rowNumber}:${column}${last + 1}`);
      for (const child of worksheet.slice(index + 1, last + 1)) {
        expect([child[0], child[1], ...child.slice(5)]).toEqual(['', '', '']);
        expect(child[2]).not.toBe('');
      }
    }
  }
  verifyIngredients();
  expect([...pending.keys()], 'Menu dishes missing from the download').toEqual([]);
  expect(days.size).toBe(scope ? 1 : 6);
  expect(sections.size).toBe(scope ? 2 : 24);
  if (!scope) expect([...sections]).toEqual([...days].flatMap(date =>
    ['Ca sáng · Chay', 'Ca sáng · Mặn', 'Ca chiều · Chay', 'Ca chiều · Mặn'].map(label => `${date} · ${label}`)));
  expect(layout.merges.sort()).toEqual([...expectedMerges].sort());
  for (const row of layout.breaks) expect(worksheet[row][0], 'Manual breaks must fall between dishes').not.toBe('');
  return { customerCode: customer.code, days: days.size, sections: sections.size,
    outputMerges: layout.merges.length, manualPageBreaks: layout.breaks.length };
}
