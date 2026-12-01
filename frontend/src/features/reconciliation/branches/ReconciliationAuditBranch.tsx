import { useMemo, useState } from 'react';
import { Button } from '../../../components/ui/button';
import { IdentifierText } from '../../../components/ui/identifier-text';
import { Modal } from '../../../components/ui/modal';
import { WorkbenchSkeleton } from '../../../components/workbench/WorkbenchSkeleton';
import { DataGrid, type ColumnDef } from '../../../components/workbench/DataGrid';
import { PaginationBar } from '../../../components/workbench/PaginationBar';
import { formatVietnameseDateTime, toVietnameseDate } from '../../../utils/dates';
import { formatAuditArea, formatAuditEntity, formatAuditField, formatAuditValue, formatUnitName } from '../../../utils/formatters';
import type { MrxAuditTrailReport, MrxSourceChangeItem } from '../../../api/mrxApi';
import { AUDIT_PAGE_SIZE } from '../reconciliationReportScope';

export interface ReconciliationAuditBranchProps {
  batchId?: string;
  auditReport: MrxAuditTrailReport | null;
  sourceChanges: MrxSourceChangeItem[] | null;
  auditSubTab?: 'warehouse' | 'source';
  page?: number;
  pending?: boolean;
  onPageChange?: (page: number) => void;
  searchTerm?: string;
  sourceTotalCount?: number;
}

type AuditEntry = MrxAuditTrailReport['rows'][number] | MrxSourceChangeItem;
const INVALIDATION_REASON_LABELS: Record<string, string> = {
  'Supplemental inventory issue changed the linked issued quantity.': 'Xuất bổ sung làm thay đổi lượng thực xuất đã đối chiếu của tuần.',
  'Supplemental inventory issue changed the daily linked issued quantity.': 'Xuất bổ sung làm thay đổi lượng thực xuất đã đối chiếu của ngày.',
};

function presentAuditEntry(entry: AuditEntry) {
  const source = 'changeId' in entry;
  const actor = source ? entry.actor : entry.changedBy;
  const issueQuantity = entry.entityName === 'InventoryIssueLine' && entry.fieldName === 'IssuedQty';
  const issueCreated = entry.entityName === 'InventoryIssue' && entry.fieldName === 'Transition'
    && (entry.newValue === 'ISSUED' || entry.newValue === 'SUPPLEMENTAL_ISSUED');
  const unitName = !source && entry.unitName ? formatUnitName(entry.unitName) : null;
  const ingredient = !source && entry.ingredientName ? entry.ingredientName : null;
  const showValue = (value?: string | null) => {
    if (!value) return 'Chưa ghi nhận';
    const display = formatAuditValue(entry.fieldName, value);
    return issueQuantity && unitName ? `${display} ${unitName}` : display;
  };
  return {
    id: source ? entry.changeId : entry.auditId,
    changedAt: entry.changedAt,
    date: formatVietnameseDateTime(entry.changedAt),
    actor: actor?.trim() || 'Hệ thống',
    area: formatAuditArea(entry.businessArea),
    entity: formatAuditEntity(entry.entityName),
    field: formatAuditField(entry.fieldName),
    rawField: entry.fieldName,
    entityId: entry.entityId,
    ingredient,
    ingredientCode: source ? null : entry.ingredientCode,
    unitName,
    issueQuantity,
    issueCreated,
    beforeLabel: issueQuantity ? 'Định lượng theo nguồn' : issueCreated ? 'Trạng thái lô trước khi xuất' : 'Trước',
    afterLabel: issueQuantity ? 'Thực xuất lần này' : issueCreated ? 'Sự kiện' : 'Sau',
    before: showValue((source && entry.oldDisplayValue) || entry.oldValue),
    after: showValue((source && entry.newDisplayValue) || entry.newValue),
    rawBefore: entry.oldValue,
    rawAfter: entry.newValue,
    rawReason: entry.reason,
    reason: (entry.fieldName === 'Validity' && entry.reason && INVALIDATION_REASON_LABELS[entry.reason]) || entry.reason || null,
  };
}

type AuditEvent = ReturnType<typeof presentAuditEntry>;
type AuditIssue = NonNullable<MrxAuditTrailReport['issueGroups']>[number];
type AuditRow = AuditEvent & { issue?: AuditIssue; summaryReason: string | null };

function issueReason(issue: AuditIssue) {
  const reasons = new Set(issue.events.filter(event => event.entityName === 'InventoryIssueLine')
    .map(event => event.reason).filter(Boolean));
  return reasons.size > 1 ? 'Xem lý do theo dòng' : [...reasons][0] ?? null;
}

function AuditValues({ event }: { event: AuditEvent }) {
  return <div className="whitespace-normal wrap-anywhere text-xs leading-4 tabular-nums"><dl className="space-y-0.5">
    <div><dt className="inline text-slate-600">{event.beforeLabel}</dt>{' '}<dd className="inline">{event.before}</dd></div>
    <div><dt className="inline text-slate-600">{event.afterLabel}</dt>{' '}<dd className="inline font-semibold text-slate-900">{event.after}</dd></div>
  </dl>{event.issueQuantity && !event.unitName && <p className="text-slate-600">Chưa xác định đơn vị</p>}</div>;
}

function AuditRawData({ event }: { event: AuditEvent }) {
  return <details className="mt-3 border-t border-slate-200 pt-2">
    <summary className="cursor-pointer font-medium text-slate-700">Dữ liệu gốc</summary>
    <dl className="mt-2 space-y-2 wrap-anywhere">
      <div><dt className="text-slate-600">Phân hệ</dt><dd>{event.area}</dd></div>
      <div><dt className="text-slate-600">Mã sự kiện</dt><dd><IdentifierText className="max-w-full break-all" value={event.id} /></dd></div>
      {event.rawField && <div><dt className="text-slate-600">Trường đã ghi</dt><dd>{event.rawField}</dd></div>}
      {event.entityId && <div><dt className="text-slate-600">Mã đối tượng</dt><dd><IdentifierText className="max-w-full break-all" value={event.entityId} /></dd></div>}
      <div><dt className="text-slate-600">Giá trị lưu trong trường cũ</dt><dd className="whitespace-pre-wrap">{event.rawBefore ?? '—'}</dd></div>
      <div><dt className="text-slate-600">Giá trị lưu trong trường mới</dt><dd className="whitespace-pre-wrap">{event.rawAfter ?? '—'}</dd></div>
      {event.rawReason && event.rawReason !== event.reason && <div><dt className="text-slate-600">Lý do đã lưu</dt><dd>{event.rawReason}</dd></div>}
    </dl>
  </details>;
}

export function ReconciliationAuditBranch({
  batchId,
  auditReport,
  sourceChanges,
  auditSubTab = 'warehouse',
  page = 1,
  pending = false,
  onPageChange,
  searchTerm = '',
  sourceTotalCount,
}: ReconciliationAuditBranchProps) {
  const selectedReport = auditSubTab === 'source' ? sourceChanges : auditReport;
  const rows = useMemo<AuditRow[]>(() => {
    const entries = auditSubTab === 'source' ? sourceChanges : auditReport?.rows;
    const groups = new Map(auditReport?.issueGroups?.map(issue => [issue.summaryAuditId, issue]));
    return entries?.map(entry => {
      const event = presentAuditEntry(entry);
      const issue = auditSubTab === 'warehouse' ? groups.get(event.id) : undefined;
      return { ...event, issue, summaryReason: issue ? issueReason(issue) ?? (event.issueCreated ? null : event.reason) : event.reason };
    }) ?? [];
  }, [auditReport, auditSubTab, sourceChanges]);
  const totalCount = auditSubTab === 'source' ? sourceTotalCount : auditReport?.totalCount;
  const totalPages = totalCount === undefined ? undefined : Math.ceil(totalCount / AUDIT_PAGE_SIZE);
  const scope = JSON.stringify([batchId, auditSubTab, page, searchTerm]);
  const [selected, setSelected] = useState<{ scope: string; id: string } | null>(null);
  if (selected && selected.scope !== scope) setSelected(null);
  const detail = selected?.scope === scope ? rows.find(row => row.id === selected.id) : undefined;

  const columns = useMemo<ColumnDef<AuditRow>[]>(() => [
    {
      id: 'event', header: 'Phiếu / Sự kiện', width: '22%',
      cell: row => <div className="whitespace-normal wrap-anywhere text-xs leading-4" id={`audit-event-${encodeURIComponent(row.id)}`}>
        <div className="font-semibold text-slate-900">{row.issue?.issueCode ?? row.ingredient ?? row.entity}</div>
        <div className="text-slate-600">{row.issue ? (row.issueCreated ? row.after : 'Phiếu xuất kho') : row.issueQuantity ? 'Chưa xác định phiếu' : row.field}</div>
      </div>,
    },
    {
      id: 'values', header: 'Nội dung ghi nhận', width: '29%',
      cell: row => row.issue ? <div className="whitespace-normal text-xs leading-4">
        <div className="font-medium text-slate-900">{row.issue.lineCount} dòng nguyên liệu</div>
        <div className="text-slate-600">Ngày xuất {toVietnameseDate(row.issue.issueDate)}</div>
      </div> : <AuditValues event={row} />,
    },
    {
      id: 'time', header: 'Thời điểm', width: '19%',
      cell: row => <div className="whitespace-normal text-xs leading-4"><time dateTime={row.changedAt} className="block text-slate-700 tabular-nums">{row.date}</time><div className="wrap-anywhere text-slate-600">{row.actor}</div></div>,
    },
    {
      id: 'reason', header: 'Lý do', width: '15%',
      cell: row => <span className="line-clamp-2 whitespace-normal wrap-anywhere text-xs leading-4 text-slate-700">{row.summaryReason || '—'}</span>,
    },
    {
      id: 'action', header: 'Thao tác', width: '15%', align: 'right', stickyEnd: true,
      cell: row => <Button className="mrx-audit-action" variant="outline" size="xs" aria-describedby={`audit-event-${encodeURIComponent(row.id)}`}
        onClick={() => setSelected({ scope, id: row.id })}>Chi tiết</Button>,
    },
  ], [scope]);

  const closeDetail = () => setSelected(null);
  const emptyMessage = auditSubTab === 'source'
    ? searchTerm.trim() ? 'Không có thay đổi nguồn khớp tìm kiếm.' : 'Lô đối soát chưa có ghi nhận thay đổi nguồn hay điều chỉnh BOM nào.'
    : searchTerm.trim() ? 'Không có bản ghi kiểm toán khớp tìm kiếm.' : 'Chưa có nhật ký kiểm toán nào cho phạm vi này.';
  return (
    <div className="flex-1 min-h-0 flex flex-col h-full bg-white">
      {pending && !selectedReport ? <WorkbenchSkeleton geometry={{ kind: 'table', columns: columns.length, columnWidths: columns.map(column => column.width!), rows: 10 }} /> : (
        <DataGrid
          data={rows}
          pending={pending}
          hideHeaderWhenEmpty
          columns={columns}
          minWidth="min-w-[36rem]"
          scrollLabel="Bảng nhật ký kiểm toán"
          keyExtractor={row => row.id}
          emptyMessage={emptyMessage}
        />
      )}
      {onPageChange && (
        <PaginationBar
          label="Phân trang nhật ký kiểm toán"
          hideVisibleLabel
          countLabel={auditReport?.issueGroups ? 'mục nhật ký' : 'kết quả'}
          page={page}
          pageSize={AUDIT_PAGE_SIZE}
          totalCount={totalCount}
          totalPages={totalPages}
          hasPrev={page > 1}
          hasNext={Boolean(totalPages && page < totalPages)}
          pending={pending}
          retainButtonFocus
          onPageChange={onPageChange}
        />
      )}
      <Modal isOpen={Boolean(detail)} onClose={closeDetail}
        title={detail?.issue ? `Phiếu xuất kho ${detail.issue.issueCode}` : 'Chi tiết sự kiện kiểm toán'}
        description={detail?.issue ? `Ngày xuất ${toVietnameseDate(detail.issue.issueDate)} · ${detail.issue.lineCount} dòng nguyên liệu`
          : detail ? `${detail.ingredient ?? detail.entity} · ${detail.field}` : undefined}
        maxWidth={detail?.issue ? 'max-w-2xl' : undefined}
        footer={<Button variant="outline" onClick={closeDetail}>Đóng</Button>}>
        {detail && <>
          <dl className="grid grid-cols-1 gap-3 sm:grid-cols-2">
            <div><dt className="text-slate-600">Thời điểm ghi nhật ký</dt><dd className="mt-1 tabular-nums">{detail.date}</dd></div>
            <div><dt className="text-slate-600">Người thực hiện</dt><dd className="mt-1 wrap-anywhere">{detail.actor}</dd></div>
          </dl>
          {detail.issue ? <ul className="mt-4 divide-y divide-slate-200 border-t border-slate-200">
            {detail.issue.events.map(presentAuditEntry).map(event => <li key={event.id} className="space-y-1 py-3">
              <div className="font-semibold wrap-anywhere">{event.ingredient ?? (event.issueCreated ? event.after : `${event.entity} · ${event.field}`)}</div>
              {event.ingredientCode && <div className="text-xs text-slate-600 wrap-anywhere">{event.ingredientCode}</div>}
              {(event.date !== detail.date || event.actor !== detail.actor) && <div className="text-xs text-slate-600">{event.date} · {event.actor}</div>}
              <AuditValues event={event} />
              {event.reason && <p className="text-xs wrap-anywhere">{event.reason}</p>}
              <AuditRawData event={event} />
            </li>)}
          </ul> : <div className="mt-4 space-y-2">
            <AuditValues event={detail} />
            {detail.reason && <p className="whitespace-pre-wrap wrap-anywhere">{detail.reason}</p>}
            <AuditRawData event={detail} />
          </div>}
        </>}
      </Modal>
    </div>
  );
}
