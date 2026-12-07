import type { MrxQuantityDiagnosticGroup } from '../api/mrxApi';
import type { MrxWeeklyBomCoverage } from '../api/bomApi';
import { getMrxShiftLabel } from '../constants/mrxConstants';
import { toVietnameseDate } from './dates';

export type MrxMissingBomDishCoverage = MrxWeeklyBomCoverage['missingDishes'][number];

export interface GroupedDiagnosticOccurrence {
  serviceDate: string;
  shift: string;
}

export interface GroupedMissingBomDish {
  key: string;
  dishId?: string;
  dishCode?: string;
  dishName: string;
  occurrences: GroupedDiagnosticOccurrence[];
}

export interface NormalizedMrxDiagnostics {
  dishGroups: GroupedMissingBomDish[];
  totalOccurrences: number;
  otherIssues: string[];
}

const CANONICAL_MISSING_BOM_RE =
  /^(\d{2}\/\d{2}\/\d{4})\s*·\s*(Ca sáng|Ca chiều|\S+)\s*·\s*món\s+'(.+?)'\s+chưa có định mức nguyên liệu phù hợp\.?$/i;

function viDateToIso(viDate: string): string {
  const parts = viDate.split('/');
  if (parts.length !== 3) return viDate;
  return `${parts[2]}-${parts[1]}-${parts[0]}`;
}

function normalizeShiftCode(raw: string): string {
  const upper = raw.trim().toUpperCase();
  if (upper === 'MORNING' || upper === 'CA SÁNG' || upper === 'SÁNG') return 'MORNING';
  if (upper === 'AFTERNOON' || upper === 'CA CHIỀU' || upper === 'CHIỀU') return 'AFTERNOON';
  return upper;
}

function sortOccurrences(list: Iterable<GroupedDiagnosticOccurrence>): GroupedDiagnosticOccurrence[] {
  const deduped = new Map<string, GroupedDiagnosticOccurrence>();
  for (const item of list) {
    const shift = normalizeShiftCode(item.shift);
    deduped.set(`${item.serviceDate}:${shift}`, { serviceDate: item.serviceDate, shift });
  }
  return Array.from(deduped.values()).sort((a, b) => {
    const byDate = a.serviceDate.localeCompare(b.serviceDate);
    if (byDate !== 0) return byDate;
    const rank = (shift: string) => (shift === 'MORNING' ? 0 : shift === 'AFTERNOON' ? 1 : 2);
    return rank(a.shift) - rank(b.shift) || a.shift.localeCompare(b.shift);
  });
}

export function normalizeMrxDiagnostics({
  missingBoms = [],
  diagnosticGroups,
  diagnostics = [],
}: {
  missingBoms?: readonly MrxMissingBomDishCoverage[];
  diagnosticGroups?: readonly MrxQuantityDiagnosticGroup[] | null;
  diagnostics?: readonly string[];
}): NormalizedMrxDiagnostics {
  const groupsMap = new Map<string, {
    dishId?: string;
    dishCode?: string;
    dishName: string;
    occurrences: GroupedDiagnosticOccurrence[];
  }>();
  const keyByName = new Map<string, string>();
  const otherIssues: string[] = [];

  const upsertDish = (entry: {
    dishId?: string | null;
    dishCode?: string | null;
    dishName: string;
    occurrences: readonly GroupedDiagnosticOccurrence[];
  }) => {
    const normalizedName = entry.dishName.trim().toLowerCase();
    const idKey = entry.dishId?.trim().toLowerCase();
    const existingKey = (idKey && groupsMap.has(`id:${idKey}`) ? `id:${idKey}` : undefined) ?? keyByName.get(normalizedName);
    const key = existingKey ?? (idKey ? `id:${idKey}` : `name:${normalizedName}`);

    const current = groupsMap.get(key) ?? {
      dishId: entry.dishId ?? undefined,
      dishCode: entry.dishCode ?? undefined,
      dishName: entry.dishName.trim(),
      occurrences: [],
    };
    if (!current.dishId && entry.dishId) current.dishId = entry.dishId;
    if (!current.dishCode && entry.dishCode) current.dishCode = entry.dishCode;
    current.occurrences = sortOccurrences([...current.occurrences, ...entry.occurrences]);
    groupsMap.set(key, current);
    keyByName.set(normalizedName, key);
  };

  for (const dish of missingBoms) {
    upsertDish({
      dishId: dish.dishId,
      dishCode: dish.dishCode,
      dishName: dish.dishName,
      occurrences: dish.occurrences.map((item) => ({
        serviceDate: item.serviceDate,
        shift: item.shiftName,
      })),
    });
  }

  let hasStructuredMissingBom = false;
  for (const group of diagnosticGroups ?? []) {
    if (group.code === 'MISSING_BOM') {
      hasStructuredMissingBom = true;
      upsertDish({
        dishId: group.dishId,
        dishCode: group.dishCode,
        dishName: group.dishName,
        occurrences: group.occurrences,
      });
    } else if (group.summary) {
      otherIssues.push(group.summary);
    }
  }

  for (const item of diagnostics) {
    const match = CANONICAL_MISSING_BOM_RE.exec(item.trim());
    if (match) {
      if (!hasStructuredMissingBom) {
        upsertDish({
          dishName: match[3],
          occurrences: [{ serviceDate: viDateToIso(match[1]), shift: match[2] }],
        });
      }
      continue;
    }
    if (!hasStructuredMissingBom || !item.includes('quá nhỏ để ghi nhận')) {
      if (!otherIssues.includes(item)) otherIssues.push(item);
    }
  }

  const dishGroups: GroupedMissingBomDish[] = Array.from(groupsMap.entries()).map(([key, value]) => ({
    key,
    dishId: value.dishId,
    dishCode: value.dishCode,
    dishName: value.dishName,
    occurrences: value.occurrences,
  }));
  const totalOccurrences = dishGroups.reduce((sum, item) => sum + item.occurrences.length, 0);

  return { dishGroups, totalOccurrences, otherIssues };
}

export function formatDishOccurrenceWindow(occurrences: readonly GroupedDiagnosticOccurrence[]): string {
  const ordered = sortOccurrences(occurrences);
  if (ordered.length === 0) return 'Chưa có lịch cụ thể';
  const distinctDates = Array.from(new Set(ordered.map((item) => item.serviceDate)));
  const shiftLabels = Array.from(new Set(ordered.map((item) => getMrxShiftLabel(item.shift).replace(/^Ca\s+/i, ''))));
  if (distinctDates.length >= 3) {
    return `${toVietnameseDate(distinctDates[0])} – ${toVietnameseDate(distinctDates[distinctDates.length - 1])} (${shiftLabels.join(', ')} · ${ordered.length} ca)`;
  }
  return ordered
    .map((item) => `${toVietnameseDate(item.serviceDate)} ${getMrxShiftLabel(item.shift)}`)
    .join(', ');
}

export function summarizeMrxDiagnosticsText(
  diagnosticGroups: readonly MrxQuantityDiagnosticGroup[] | null | undefined,
  diagnostics: readonly string[] | undefined
): string {
  const normalized = normalizeMrxDiagnostics({ diagnosticGroups, diagnostics });
  const parts: string[] = [];
  if (normalized.dishGroups.length > 0) {
    const previewNames = normalized.dishGroups.slice(0, 3).map((d) => d.dishName).join(', ');
    const extraCount = normalized.dishGroups.length - 3;
    const suffix = extraCount > 0 ? ` và ${extraCount} món khác` : '';
    parts.push(
      `Thiếu định mức BOM của ${normalized.dishGroups.length} món (${previewNames}${suffix} · ${normalized.totalOccurrences} ca). Số liệu hiển thị chưa bao gồm các món này.`
    );
  }
  if (normalized.otherIssues.length > 0) {
    parts.push(...normalized.otherIssues);
  }
  return parts.join(' ');
}
