import { useMemo, useState } from 'react';
import { Badge } from '../../../components/ui/badge';
import { PaginationBar } from '../../../components/workbench/PaginationBar';
import { Num } from '../../../components/ui/num';
import { DataGrid, type ColumnDef } from '../../../components/workbench/DataGrid';
import { toVietnameseDate } from '../../../utils/dates';
import { formatTransactionType, formatUnitName, formatMaterialName } from '../../../utils/formatters';
import { ReconciliationIssueDetailModal } from '../../../components/workbench/ReconciliationIssueDetailModal';
import { DocumentCodeCell } from '../../../components/workbench/DocumentCodeCell';
import type { MrxTransactionHistoryReport } from '../../../api/mrxApi';

export interface ReconciliationTransactionsBranchProps {
  batchId: string;
  report: MrxTransactionHistoryReport | null;
  page: number;
  onPageChange: (page: number) => void;
  pending?: boolean;
}

export function ReconciliationTransactionsBranch({ report, page, onPageChange, pending }: ReconciliationTransactionsBranchProps) {
  const [inspectedIssueId, setInspectedIssueId] = useState<string | null>(null);

  const transactionColumns = useMemo<ColumnDef<MrxTransactionHistoryReport['items'][number]>[]>(() => [
    {
      id: 'type',
      header: 'Loại giao dịch',
      width: '11%',
      minWidth: '110px',
      cell: (row) => (
        <Badge
          variant={row.transactionType === 'INITIAL_ISSUE' ? 'neutral' : row.transactionType === 'SUPPLEMENTAL_ISSUE' ? 'warning' : 'info'}
          size="sm"
        >
          {formatTransactionType(row.transactionType)}
        </Badge>
      ),
    },
    {
      id: 'doc',
      header: 'Mã chứng từ',
      width: '16%',
      minWidth: '155px',
      cell: (row) => {
        const isReturn = row.transactionType === 'PHYSICAL_RETURN';
        const issueCode = isReturn ? row.sourceIssueCode : row.documentCode;
        return <DocumentCodeCell code={row.documentCode}
          onOpenDetail={issueCode ? () => setInspectedIssueId(issueCode) : undefined}
          title={isReturn ? 'Xem phiếu xuất gốc' : undefined} />;
      },
    },
    {
      id: 'date',
      header: 'Ngày',
      width: '9%',
      minWidth: '84px',
      cell: (row) => <span className="font-mono text-xs">{toVietnameseDate(row.date)}</span>,
    },
    {
      id: 'ingredient',
      header: 'Nguyên liệu',
      width: '14%',
      minWidth: '130px',
      cell: (row) => <span className="text-sm font-medium text-slate-900 truncate block">{formatMaterialName(row.ingredientName)}</span>,
    },
    {
      id: 'supplierGroup',
      header: 'Nhóm NCC hiện hành',
      width: '14%',
      minWidth: '130px',
      cell: (row) => <span className="text-xs text-slate-700">{row.currentMrxSupplierGroupLabel ?? '—'}</span>,
    },
    {
      id: 'quantity',
      header: 'Số lượng',
      width: '11%',
      minWidth: '100px',
      align: 'right',
      cell: (row) => <Num value={row.quantity} format="plain" decimals={6} suffix={` ${formatUnitName(row.unitName)}`} className="font-semibold" />,
    },
    {
      id: 'reason',
      header: 'Lý do',
      width: '12%',
      minWidth: '100px',
      cell: (row) => <span className="text-xs text-slate-600 truncate block" title={row.reason ?? ''}>{row.reason || '—'}</span>,
    },
    {
      id: 'actor',
      header: 'Người thực hiện',
      width: '13%',
      minWidth: '125px',
      cell: (row) => <span className="text-xs text-slate-700">{row.actorName?.trim() || 'Chưa rõ'}</span>,
    },
  ], []);

  return (
    <div className="flex-1 min-h-0 flex flex-col h-full bg-white">
      <DataGrid
        data={report?.items ?? []}
        pending={pending}
        hideHeaderWhenEmpty
        minWidth="min-w-[920px]"
        scrollLabel="Bảng lịch sử giao dịch kho"
        columns={transactionColumns}
        keyExtractor={(row, idx) => `${row.documentCode}-${row.ingredientCode || idx}`}
        emptyMessage="Chưa có giao dịch kho nào cho lô này."
      />
      <PaginationBar label="Phân trang giao dịch kho" hideVisibleLabel page={report?.pageNumber ?? page} pageSize={25}
        totalCount={report?.totalCount} totalPages={report?.totalPages}
        hasPrev={report?.hasPrev ?? false} hasNext={report?.hasNext ?? false}
        pending={pending} retainButtonFocus onPageChange={onPageChange} />
      <ReconciliationIssueDetailModal
        isOpen={Boolean(inspectedIssueId)}
        onClose={() => setInspectedIssueId(null)}
        issueId={inspectedIssueId}
      />
    </div>
  );
}
