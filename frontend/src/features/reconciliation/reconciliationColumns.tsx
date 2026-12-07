import { useMemo } from 'react';
import type { ColumnDef } from '../../components/workbench/DataGrid';
import { IdentifierText } from '../../components/ui/identifier-text';
import { Num } from '../../components/ui/num';
import { Badge } from '../../components/ui/badge';
import { Button } from '../../components/ui/button';
import { ActionGuard } from '../../components/ui/action-guard';
import { formatMaterialName, formatUnitName } from '../../utils/formatters';
import type { ReconciliationLineItem } from '../../api/reconciliationApi';

export function useReconciliationColumns({
  statusLabels,
  isCompleted,
  onSelectDispositionLine,
  onSelectDetailLine,
}: {
  statusLabels: Record<string, string>;
  isCompleted: boolean;
  onSelectDispositionLine: (row: ReconciliationLineItem) => void;
  onSelectDetailLine?: (row: ReconciliationLineItem) => void;
}): ColumnDef<ReconciliationLineItem>[] {
  return useMemo<ColumnDef<ReconciliationLineItem>[]>(() => [
    {
      id: 'ingredient',
      header: 'Nguyên liệu thực phẩm',
      width: '26%',
      minWidth: '185px',
      cell: (row) => (
        <div className="flex min-w-0 flex-col items-start">
          <button
            type="button"
            onClick={() => onSelectDetailLine?.(row)}
            className="font-semibold text-slate-900 text-sm truncate hover:text-blue-600 hover:underline cursor-pointer text-left block w-full"
            title="Bấm để xem chi tiết đối soát của nguyên liệu này"
          >
            {formatMaterialName(row.materialName)}
          </button>
          {row.materialCode && <IdentifierText value={row.materialCode} className="py-0 leading-4" />}
        </div>
      ),
    },
    {
      id: 'unit',
      header: 'ĐVT',
      width: '7%',
      minWidth: '60px',
      align: 'center',
      cell: (row) => <span className="font-mono text-xs text-slate-600">{formatUnitName(row.unit)}</span>,
    },
    {
      id: 'required',
      header: 'Nhu cầu đã khóa',
      width: '12%',
      minWidth: '115px',
      align: 'right',
      cell: (row) => <Num value={row.requiredQuantity} format="plain" decimals={6} />,
    },
    {
      id: 'issued',
      header: 'Đã xuất theo sổ',
      width: '12%',
      minWidth: '115px',
      align: 'right',
      cell: (row) => row.issuedQuantity == null ? <span className="text-slate-500 font-mono text-xs">Chưa xuất</span> : <Num value={row.issuedQuantity} format="plain" decimals={6} />,
    },
    {
      id: 'difference',
      header: 'Chênh lệch xuất',
      width: '12%',
      minWidth: '115px',
      align: 'right',
      cell: (row) => row.issuedRequiredDifference == null ? <span className="text-slate-500 font-mono text-xs">—</span> : (
        <Num
          value={row.issuedRequiredDifference}
          format="plain"
          decimals={6}
          prefix={row.issuedRequiredDifference > 0 ? '+' : ''}
          className={row.issuedRequiredDifference === 0 ? 'text-slate-600' : 'text-amber-700 font-semibold'}
        />
      ),
    },
    {
      id: 'status',
      header: 'Trạng thái dòng',
      width: '16%',
      minWidth: '140px',
      align: 'center',
      cell: (row) => {
        const isShortage = row.issuedQuantity != null && ((row.issuedRequiredDifference ?? 0) < 0 || row.status === 'INCOMPLETE' || row.status === 'UNDER_ISSUED');
        return (
          <Badge variant={row.disposition ? 'success' : (row.triggers?.length ?? 0) > 0 || isShortage ? 'warning' : 'neutral'} size="sm">
            {row.issuedQuantity == null ? 'Chưa có phiếu xuất' : row.disposition ? 'Đã giải trình' : (statusLabels[row.status] || row.status)}
          </Badge>
        );
      },
    },
    {
      id: 'action',
      header: 'Thao tác',
      width: '15%',
      minWidth: '145px',
      align: 'right',
      cell: (row) => {
        if (row.disposition) {
          return (
            <Button
              variant="outline"
              size="xs"
              onClick={() => onSelectDispositionLine(row)}
              aria-label={`Xem hướng xử lý ${row.materialName}`}
            >
              Xem hướng xử lý
            </Button>
          );
        }
        if (row.dailyLineId && row.issuedRequiredDifference != null && row.issuedRequiredDifference < 0) {
          return <span>Chờ Kho xuất bổ sung</span>;
        }
        if (row.issuedRequiredDifference != null && (row.dailyLineId ? row.issuedRequiredDifference > 0 : row.issuedRequiredDifference !== 0)) {
          return (
            <ActionGuard
              capabilityId="RECON.DAILY_LINES.DISPOSITION"
              roles={['Admin', 'Manager', 'Quản lý']}
              permissions="reconciliation.disposition"
              allowedModes={['MATERIAL_RECONCILIATION']}
              mode="hide"
            >
              <Button
                variant="outline"
                size="xs"
                onClick={() => onSelectDispositionLine(row)}
                aria-label={`Xử lý chênh lệch ${row.materialName}`}
                disabled={isCompleted}
                className="border-amber-300 text-amber-800 hover:bg-amber-50 font-semibold"
              >
                Xử lý chênh lệch
              </Button>
            </ActionGuard>
          );
        }
        return (
          <Button
            variant="ghost"
            size="xs"
            onClick={() => onSelectDetailLine?.(row)}
            aria-label={`Xem chi tiết ${row.materialName}`}
            className="text-xs text-slate-500 hover:text-slate-800"
          >
            Chi tiết
          </Button>
        );
      },
    },
  ], [statusLabels, isCompleted, onSelectDispositionLine, onSelectDetailLine]);
}
