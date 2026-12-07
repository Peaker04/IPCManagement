import { useMemo, useState } from 'react';
import { LocalFindBar } from '../../../components/workbench/LocalFindBar';
import { normalizeSearchText } from '../../../utils/search';
import { IdentifierText } from '../../../components/ui/identifier-text';
import { Num } from '../../../components/ui/num';
import { DataGrid, type ColumnDef } from '../../../components/workbench/DataGrid';
import { toVietnameseDate } from '../../../utils/dates';
import { formatUnitName } from '../../../utils/formatters';
import { MRX_DISPOSITION_CATEGORY_LABELS, getMrxShiftLabel } from '../../../constants/mrxConstants';
import type { MrxVarianceRegisterReport } from '../../../api/mrxApi';

export interface ReconciliationVariancesBranchProps {
  batchId: string;
  report: MrxVarianceRegisterReport | null;
  pending?: boolean;
}

function dispositionText(row: MrxVarianceRegisterReport['rows'][number]) {
  if (row.varianceType === 'PURPOSE_SHORTAGE') return 'Còn thiếu theo nhu cầu';
  if (row.varianceType === 'ALLOCATION_REQUIRES_REVIEW') return 'Cần đối chiếu phân bổ';
  if (!row.dispositionCategory) return 'Chưa xử lý';
  const category = MRX_DISPOSITION_CATEGORY_LABELS[row.dispositionCategory] ?? 'Danh mục chưa xác định';
  return `${category}: ${row.dispositionReason || '—'}`;
}

export function ReconciliationVariancesBranch({ report, pending }: ReconciliationVariancesBranchProps) {
  const [searchTerm, setSearchTerm] = useState('');
  const query = normalizeSearchText(searchTerm);
  const visibleRows = useMemo(() => report?.rows.filter(row =>
    [row.ingredientName, row.ingredientCode, row.shiftName, getMrxShiftLabel(row.shiftName), dispositionText(row), row.dispositionReason].some(value => normalizeSearchText(value).includes(query))
  ) ?? [], [report, query]);
  const varianceColumns = useMemo<ColumnDef<MrxVarianceRegisterReport['rows'][number]>[]>(() => [
    {
      id: 'date',
      header: 'Ngày',
      width: '12%',
      cell: (row) => <span className="font-mono text-xs">{toVietnameseDate(row.serviceDate)}</span>,
    },
    {
      id: 'shift',
      header: 'Ca',
      width: '10%',
      cell: (row) => <span className="text-xs font-medium">{row.shiftName === 'Cả ngày' ? row.shiftName : getMrxShiftLabel(row.shiftName)}</span>,
    },
    {
      id: 'ingredient',
      header: 'Nguyên liệu',
      width: '24%',
      cell: (row) => (
        <div className="flex items-center gap-1.5 truncate">
          <span className="font-semibold text-slate-900 text-sm truncate">{row.ingredientName}</span>
          {row.ingredientCode && <IdentifierText value={row.ingredientCode} />}
        </div>
      ),
    },
    {
      id: 'unit',
      header: 'ĐVT',
      width: '8%',
      align: 'center',
      cell: (row) => <span className="font-mono text-xs text-slate-600">{row.canonicalUnitName ? formatUnitName(row.canonicalUnitName) : ''}</span>,
    },
    {
      id: 'required',
      header: 'Định mức',
      width: '10%',
      align: 'right',
      cell: (row) => <Num value={row.requiredQuantity} format="plain" decimals={6} className="font-mono text-xs" />,
    },
    {
      id: 'issued',
      header: 'Đã xuất',
      width: '10%',
      align: 'right',
      cell: (row) => <Num value={row.issuedQuantity} format="plain" decimals={6} className="font-mono text-xs" />,
    },
    {
      id: 'diff',
      header: 'Lệch',
      width: '10%',
      align: 'right',
      cell: (row) => (
        <Num
          value={row.difference}
          format="plain"
          decimals={6}
          prefix={row.difference > 0 ? '+' : ''}
          className={row.difference !== 0 ? 'text-amber-700 font-bold font-mono' : 'text-slate-600 font-mono'}
        />
      ),
    },
    {
      id: 'disposition',
      header: 'Hướng xử lý',
      width: '18%',
      minWidth: '220px',
      cell: (row) => {
        const text = dispositionText(row);
        return <div className="text-xs whitespace-normal break-words leading-snug py-0.5">
          <span className="block">{text}</span>
          {row.remainingByPurpose != null && row.remainingByPurpose > 0 && <span className="block">Còn thiếu: <Num value={row.remainingByPurpose} format="plain" decimals={6} /></span>}
          {(row.unplannedIssuedQuantity ?? 0) > 0 && <span className="block">Cấp ngoài: <Num value={row.unplannedIssuedQuantity} format="plain" decimals={6} /></span>}
        </div>;
      },
    },
  ], []);

  return (
    <div className="flex-1 min-h-0 flex flex-col h-full bg-white">
      <LocalFindBar label="Tìm trong sổ chênh lệch" value={searchTerm} onChange={setSearchTerm}
        matched={report ? visibleRows.length : undefined} total={report?.rows.length}
        disabled={!report || (report.rows.length === 0 && !query)}
        scope="Trong sổ tuần đã tải; tệp xuất vẫn cả lô." />
      <DataGrid
        data={visibleRows}
        pending={pending}
        hideHeaderWhenEmpty
        minWidth="min-w-[1100px]"
        columns={varianceColumns}
        keyExtractor={row => JSON.stringify([row.batchId, row.serviceDate, row.ingredientCode, row.canonicalUnitName])}
        emptyState={
          <div className="text-center space-y-1">
            <h3 className="text-sm font-semibold text-slate-900">
              {query ? 'Không có dòng chênh lệch khớp tìm kiếm.' : 'Chưa ghi nhận chênh lệch xuất kho'}
            </h3>
            {!query && (
              <p className="text-xs text-slate-500 max-w-sm leading-relaxed">
                Xem tiến độ xuất kho tại Rà soát dòng ngày.
              </p>
            )}
          </div>
        }
      />
    </div>
  );
}
