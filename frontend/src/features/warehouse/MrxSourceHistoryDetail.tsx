import { useEffect, useState } from 'react';
import { mrxApi, type MrxSourceHistoryDetail as Detail, type MrxSourceHistoryEvent } from '../../api/mrxApi';
import { ApiError } from '../../api/client';
import { Button } from '../../components/ui/button';
import { Badge } from '../../components/ui/badge';
import { IdentifierText } from '../../components/ui/identifier-text';
import { Modal } from '../../components/ui/modal';
import { Num } from '../../components/ui/num';
import { PaginationBar } from '../../components/workbench/PaginationBar';
import { toVietnameseDate } from '../../utils/dates';
import { HISTORY_APPROVAL_LABELS, HISTORY_STATUS_LABELS, historyApprovalVariant, historyStatusVariant } from './sourceHistoryLabels';

function time(value?: string | null) {
  return value ? new Intl.DateTimeFormat('vi-VN', { dateStyle: 'short', timeStyle: 'short' }).format(new Date(value)) : null;
}

export function MrxSourceHistoryDetail({ event, onClose }: { event: MrxSourceHistoryEvent | null; onClose: () => void }) {
  const [page, setPage] = useState(1);
  const [result, setResult] = useState<{ eventId: string; key: string; data: Detail | null; error: string; retryable?: boolean } | null>(null);
  const [retry, setRetry] = useState(0);
  const eventId = event?.eventId;
  const key = `${eventId ?? ''}:${page}:${retry}`;
  const current = result?.eventId === eventId ? result : null;
  const detail = current?.data;
  const error = current?.error;
  const loading = Boolean(eventId) && current?.key !== key;
  const previousPage = detail != null && detail.materials.pageNumber !== page;
  useEffect(() => {
    if (!eventId) return;
    const controller = new AbortController();
    mrxApi.getSourceHistoryDetail(eventId, page, 25, controller.signal)
      .then(data => {
        if (!controller.signal.aborted) setResult({ eventId, key, data, error: '' });
      })
      .catch((cause: unknown) => {
        if (controller.signal.aborted) return;
        const status = cause instanceof ApiError ? cause.status : undefined;
        const denied = status === 401 || status === 403;
        const notFound = status === 404;
        const retryable = !denied && !notFound;
        const error = denied ? 'Bạn không có quyền xem chi tiết thay đổi nguồn.'
          : notFound ? 'Không tìm thấy chi tiết thay đổi nguồn.'
            : 'Không tải được chi tiết thay đổi nguồn.';
        setResult(previous => ({
          eventId, key,
          data: retryable && previous?.eventId === eventId ? previous.data : null,
          error, retryable,
        }));
      });
    return () => { controller.abort(); };
  }, [eventId, page, key]);
  const close = () => { setPage(1); setResult(null); onClose(); };
  return <Modal isOpen={Boolean(event)} onClose={close} title="Chi tiết thay đổi nguồn" description="Lịch sử theo yêu cầu và lần cập nhật thực tế" maxWidth="max-w-4xl"
    className="mrx-history-detail-dialog"
    bodyClassName="mrx-history-detail-scroll"
    footer={<div className="w-full min-w-0">
      <div className="flex flex-wrap items-center justify-end gap-2">
        {loading && <span role="status" className="mr-auto text-xs">Đang tải chi tiết…</span>}
        {error && !loading && <>
          <span role="alert" className="mr-auto text-xs">{error} {previousPage && 'Đang hiển thị trang trước.'}</span>
          {current?.retryable && <Button variant="outline" size="sm" onClick={() => setRetry(value => value + 1)}>Thử lại</Button>}
        </>}
        <Button variant="outline" onClick={close}>Đóng</Button>
      </div>
      {detail && detail.materials.totalPages > 1 && (
        <PaginationBar label="Phân trang nguyên liệu thay đổi" page={page} pageSize={detail.materials.pageSize}
          totalCount={detail.materials.totalCount} totalPages={detail.materials.totalPages} hasPrev={page > 1} hasNext={page < detail.materials.totalPages}
          placement="toolbar" hideVisibleLabel retainButtonFocus pending={loading} onPageChange={setPage} />
      )}
    </div>}>
    {detail && <div className="mrx-history-detail">
      <dl className="mrx-history-meta">
        <div><dt>Khách hàng · Tuần</dt><dd>{detail.event.customerCode} · {detail.event.customerName} · {toVietnameseDate(detail.event.weekStartDate)}</dd></div>
        <div><dt>Trạng thái</dt><dd><Badge variant={historyStatusVariant(detail.event.status)} size="sm">{HISTORY_STATUS_LABELS[detail.event.status] ?? detail.event.status}</Badge></dd></div>
        <div><dt>Phê duyệt</dt><dd><Badge variant={historyApprovalVariant(detail.event.approvalStatus)} size="sm">{HISTORY_APPROVAL_LABELS[detail.event.approvalStatus] ?? detail.event.approvalStatus}</Badge></dd></div>
        {[
          { label: 'Người yêu cầu · Thời điểm', actor: detail.requesterName, occurredAt: detail.requestedAt },
          { label: 'Người duyệt · Thời điểm', actor: detail.reviewerName, occurredAt: detail.reviewedAt },
          { label: 'Người thực hiện yêu cầu · Thời điểm', actor: detail.executorName, occurredAt: detail.executedAt },
        ].filter(({ actor, occurredAt }) => actor || occurredAt).map(({ label, actor, occurredAt }) => <div key={label}>
          <dt>{label}</dt><dd>{actor}{occurredAt && <small>{time(occurredAt)}</small>}</dd>
        </div>)}
        <div className="mrx-history-meta-wide"><dt>Lý do</dt><dd>{detail.event.reason || 'Không có lý do'}</dd></div>
      </dl>
      {detail.revisions.length > 0 && <section><h3>Phiên bản nguồn</h3><div className="mrx-history-revisions">{detail.revisions.map(revision =>
        <div key={revision.revisionId}>Lần {revision.revisionNumber} · Lô <IdentifierText value={revision.batchId} displayValue={revision.batchId.slice(0, 8)} /> · Mã cập nhật <IdentifierText value={revision.revisionId} displayValue={revision.revisionId.slice(0, 8)} /></div>)}</div></section>}
      <section>{detail.materials.totalCount > 0 && <h3>{detail.revisions.length === 0 ? 'Ảnh hưởng dự kiến' : 'Thay đổi định lượng đã áp dụng'}</h3>}
        {detail.revisions.length === 0 && detail.event.status === 'EXECUTED' && <p>Chưa ghi nhận cập nhật nguồn.</p>}
        {detail.materials.totalCount === 0 ? <p>Chưa có dòng nguyên liệu định lượng trong bản ghi này.</p> :
          <table className="mrx-history-materials" aria-label="Định lượng nguyên liệu trước và sau" aria-busy={loading || undefined} inert={previousPage || undefined}>
            <thead><tr><th>Nguyên liệu · Ngày</th><th>Trước</th><th>Sau</th><th>Chênh lệch</th><th>Đơn vị</th></tr></thead>
            <tbody>{detail.materials.items.map((material, index) => <tr key={`${material.serviceDate}-${material.ingredientCode}-${index}`}>
              <th scope="row"><strong>{material.ingredientName}</strong><span>{toVietnameseDate(material.serviceDate)} · {material.ingredientCode}</span></th>
              <td data-label="Trước"><Num value={material.previousQuantity} format="plain" decimals={6} /></td>
              <td data-label="Sau"><Num value={material.newQuantity} format="plain" decimals={6} /></td>
              <td data-label="Chênh lệch"><Num value={material.deltaQuantity} format="plain" decimals={6} prefix={material.deltaQuantity > 0 ? '+' : ''} /></td>
              <td data-label="Đơn vị">{material.unitName}</td>
            </tr>)}</tbody>
          </table>}
      </section>
    </div>}
  </Modal>;
}
