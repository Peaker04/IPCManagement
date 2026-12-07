import fs from 'node:fs';
import path from 'node:path';
import type { Page } from '@playwright/test';

export interface StageEvidenceEntry {
  stepNo: string;
  id: string;
  title: string;
  actor: string;
  route: string;
  fileName: string;
  sizeBytes: number;
  summary: string;
  assertions: string[];
  apiProofs?: string[];
}

export interface ExcelArtifactEntry {
  fileName: string;
  description: string;
  sheetNames: string[];
  sizeBytes: number;
}

export class MrxEvidenceRecorder {
  private readonly stages: StageEvidenceEntry[] = [];
  private readonly excels: ExcelArtifactEntry[] = [];

  constructor(private readonly evidenceDir: string) {}

  async captureStage(
    page: Page,
    input: Omit<StageEvidenceEntry, 'fileName' | 'sizeBytes'>
  ): Promise<StageEvidenceEntry> {
    await page.evaluate(
      () => new Promise<void>((resolve) => requestAnimationFrame(() => requestAnimationFrame(() => resolve())))
    );
    const fileName = `${input.stepNo}-${input.id}.png`;
    const targetPath = path.join(this.evidenceDir, fileName);
    await page.screenshot({ path: targetPath });
    const stats = fs.statSync(targetPath);
    if (stats.size <= 0) {
      throw new Error(`Captured screenshot is empty: ${targetPath}`);
    }
    const recorded: StageEvidenceEntry = {
      ...input,
      fileName,
      sizeBytes: stats.size,
    };
    this.stages.push(recorded);
    return recorded;
  }

  recordExcel(entry: ExcelArtifactEntry): void {
    this.excels.push(entry);
  }

  flushReport(meta: {
    runId: string;
    weekStartDate: string;
    customers: Array<{ code: string; name: string; tier: number; batchId: string }>;
    ingredientsUsed: Array<{ code: string; name: string; supplierGroup: string | null; bomUnit: string }>;
    sharedDish: string;
    oracles: Record<string, unknown>;
  }): void {
    const manifest = {
      runId: meta.runId,
      generatedAtUtc: new Date().toISOString(),
      weekStartDate: meta.weekStartDate,
      customers: meta.customers,
      ingredientsUsed: meta.ingredientsUsed,
      sharedDish: meta.sharedDish,
      stages: this.stages,
      excels: this.excels,
      oracles: meta.oracles,
    };
    fs.writeFileSync(
      path.join(this.evidenceDir, 'evidence-manifest.json'),
      JSON.stringify(manifest, null, 2)
    );

    const buildMarkdown = (assetPrefix: string) => {
      const lines: string[] = [
        `# Báo cáo Bằng chứng Kiểm thử Vòng đời MRX 3 Khách hàng (Run: \`${meta.runId}\`)`,
        '',
        `- **Thời điểm tạo (UTC)**: ${manifest.generatedAtUtc}`,
        `- **Tuần vận hành**: \`${meta.weekStartDate}\``,
        `- **Món dùng chung 3 mức giá**: \`${meta.sharedDish}\``,
        '',
        '## 1. Phạm vi 3 khách hàng & nguyên liệu đa dạng',
        '',
        '| Khách hàng | Mức giá | Mã lô đối soát |',
        '|---|---|---|',
        ...meta.customers.map(
          (c) => `| \`${c.code}\` (${c.name}) | ${c.tier.toLocaleString('vi-VN')} ₫ | \`${c.batchId}\` |`
        ),
        '',
        '| Nguyên liệu sử dụng | Nhóm NCC MRX | Đơn vị nhập BOM |',
        '|---|---|---|',
        ...meta.ingredientsUsed.map(
          (ing) => `| \`${ing.code}\` — ${ing.name} | ${ing.supplierGroup ?? 'Chưa phân nhóm'} | ${ing.bomUnit} |`
        ),
        '',
        `## 2. Nhật ký bằng chứng ${this.stages.length} chặng UI/API liên hoàn`,
        '',
        '| Chặng | Vai trò | Route | Kết quả & Khẳng định kiểm chứng | Ảnh bằng chứng |',
        '|---|---|---|---|---|',
        ...this.stages.map((s) => {
          const proofText = [...s.assertions, ...(s.apiProofs ?? [])].join('; ');
          return `| **${s.stepNo} — ${s.title}** | ${s.actor} | \`${s.route}\` | ${s.summary}. (${proofText}) | [${s.fileName}](${assetPrefix}${s.fileName}) |`;
        }),
        '',
        '## 3. Tệp Excel đã sinh và kiểm tra cấu trúc XML',
        '',
        '| Tệp Excel | Mô tả | Sheets xác minh | Dung lượng |',
        '|---|---|---|---|',
        ...this.excels.map(
          (x) => `| [${x.fileName}](${assetPrefix}${x.fileName}) | ${x.description} | ${x.sheetNames.join(', ')} | ${x.sizeBytes} bytes |`
        ),
        '',
        '## 4. Kiểm chứng Oracle Cơ sở dữ liệu & Ranh giới Mode',
        '',
        '```json',
        JSON.stringify(meta.oracles, null, 2),
        '```',
        '',
      ];
      return lines.join('\n');
    };

    fs.writeFileSync(path.join(this.evidenceDir, 'EVIDENCE_REPORT.md'), buildMarkdown('./'));
    fs.writeFileSync(
      path.join(path.dirname(this.evidenceDir), 'EVIDENCE_REPORT.md'),
      buildMarkdown('./runtime/')
    );
  }
}
