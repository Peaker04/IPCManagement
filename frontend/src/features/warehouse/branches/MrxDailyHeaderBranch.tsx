import { useState, type ReactNode } from 'react';
import { WorkspaceHeader } from '../../../components/workbench/WorkspaceHeader';
import { Select } from '../../../components/ui/select';
import { VietnameseDateInput } from '../../../components/ui/vietnamese-date-input';
import { Button } from '../../../components/ui/button';
import { Badge } from '../../../components/ui/badge';
import { MRX_STATUS_LABELS } from '../../../constants/mrxConstants';
import { isServiceDate, toVietnameseDate } from '../../../utils/dates';
import { useDeferredSkeleton } from '../../../hooks/useDeferredSkeleton';
import type { MrxBatchSummary } from '../../../api/mrxApi';

export interface MrxDailyHeaderBranchProps {
  batches: MrxBatchSummary[];
  activeBatchId: string;
  activeBatchLabel?: string;
  scopeError?: boolean;
  isPending?: boolean;
  retainPreviousPresentation?: boolean;
  batchStatus?: string;
  onSelectBatch: (id: string) => void;
  activeDate: string;
  onSelectDate: (date: string) => void;
  onDateValidationChange?: (message: string | null) => void;
  availableDates?: string[];
  isWeeklyAll: boolean;
  hasInitialIssue: boolean;
  canIssueBatch: boolean;
  onOpenSupplemental: () => void;
  onFillAll: () => void;
  onSubmit: () => void | Promise<void>;
  canSubmit: boolean;
  submitBlockedReason?: string;
  saving: boolean;
  scopeLocked?: boolean;
  linesCount: number;
  catalogNavigation?: ReactNode;
}

type IssueAction = 'historical' | 'weekly' | 'empty' | 'readonly' | 'supplemental' | 'initial';

export function MrxDailyHeaderBranch({
  batches,
  activeBatchId,
  activeBatchLabel,
  scopeError = false,
  isPending = false,
  retainPreviousPresentation = true,
  batchStatus,
  onSelectBatch,
  activeDate,
  onSelectDate,
  onDateValidationChange,
  availableDates,
  isWeeklyAll,
  hasInitialIssue,
  canIssueBatch,
  onOpenSupplemental,
  onFillAll,
  onSubmit,
  canSubmit,
  submitBlockedReason,
  saving,
  scopeLocked = false,
  linesCount,
  catalogNavigation,
}: MrxDailyHeaderBranchProps) {
  const batchOptions = batches.map((b) => ({
    value: b.batchId,
    label: `${b.customerCode} - ${b.customerName} (${toVietnameseDate(b.weekStartDate)})`,
  }));

  const activeBatch = batches.find((b) => b.batchId === activeBatchId);
  const currentStatus = batchStatus ?? activeBatch?.status;
  const action: IssueAction = isWeeklyAll ? 'weekly'
    : !isServiceDate(activeDate) ? 'historical'
    : linesCount === 0 ? 'empty'
    : !canIssueBatch ? 'readonly'
    : hasInitialIssue ? 'supplemental' : 'initial';
  // This snapshot is presentation only. Pending commands stay disabled until the new scope resolves.
  const [settled, setSettled] = useState<{ action: IssueAction; status?: string } | null>(null);
  if (!isPending && !scopeError && activeBatchId && (settled?.action !== action || settled?.status !== currentStatus)) {
    setSettled({ action, status: currentStatus });
  }
  const previousPresentation = retainPreviousPresentation ? settled : null;
  const visibleAction = isPending ? previousPresentation?.action : action;
  const visibleStatus = isPending ? previousPresentation?.status : currentStatus;
  const showPendingActionBadge = useDeferredSkeleton(!scopeError && !visibleAction);
  const commandsLocked = scopeLocked || isPending;
  const submitDisabled = isPending || (!canSubmit && !saving);
  const submitReason = submitDisabled ? (isPending ? 'Đang xác minh phạm vi lô đối soát.' : submitBlockedReason) : undefined;

  return (
    <WorkspaceHeader
      responsive
      className="mrx-scope-header mrx-daily-issue-header"
      title="Xuất kho nguyên liệu theo ngày"
      breadcrumb="Đối soát MRX · Trạm Kho nguyên liệu"
      contextSelectors={
        <>
          <div className="mrx-batch-group flex flex-wrap items-center gap-2 min-w-0">
          <div className="mrx-batch-selector w-64 max-w-full">
          <Select
            aria-label="Chọn lô đối soát xuất kho"
            options={activeBatchId && !batches.some((batch) => batch.batchId === activeBatchId)
              ? [{ value: activeBatchId, label: activeBatchLabel || 'Lô đã chọn' }, ...batchOptions]
              : !activeBatchId ? [{ value: '', label: '(Chưa chọn lô đối soát)' }, ...batchOptions] : batchOptions}
            value={activeBatchId}
            disabled={scopeLocked || (batches.length === 0 && !activeBatchId)}
            onChange={(e) => onSelectBatch(e.target.value)}
            className="h-9 font-medium text-xs sm:text-sm"
          />
          </div>
          {catalogNavigation}
          </div>
          <VietnameseDateInput
            required
            isDateAllowed={(date) => !availableDates || availableDates.includes(date)}
            validationMessage="Ngày phải thuộc lô đối soát đang chọn."
            onValidationChange={onDateValidationChange}
            aria-label="Ngày xuất kho"
            value={activeDate === 'ALL' ? (activeBatch?.weekStartDate || '') : activeDate}
            disabled={scopeLocked}
            onChange={onSelectDate}
            className="h-9 w-38 sm:w-40 min-w-[155px] shrink-0 font-mono text-xs sm:text-sm tracking-tight"
          />
          <WorkspaceHeader.BadgeSlot variant="status">
            {isPending && <span role="status" className="sr-only">{previousPresentation ? 'Đang xác minh lô mới. Trạng thái và thao tác đang hiển thị thuộc lô trước.' : 'Đang tải phạm vi mới'}</span>}
            {visibleStatus && (
              <Badge
                variant={visibleStatus === 'COMPLETED' ? 'neutral' : 'info'}
                size="default"
                className="h-8 px-2.5 text-xs font-semibold flex items-center shrink-0 whitespace-nowrap"
              >
                {MRX_STATUS_LABELS[visibleStatus] ?? 'Chưa xác định'}
              </Badge>
            )}
          </WorkspaceHeader.BadgeSlot>
        </>
      }
      actions={
        <WorkspaceHeader.Actions className="mrx-command-slot">
          {scopeError ? <Badge variant="danger" size="default">Không xác minh được lô</Badge> : !visibleAction ? (showPendingActionBadge ? <Badge variant="neutral" size="default">Đang xác minh lệnh xuất kho…</Badge> : <span role="status" className="sr-only">Đang xác minh lệnh xuất kho…</span>) : visibleAction === 'historical' ? (
            <Badge variant="neutral" size="default">Ngày lịch sử · Chỉ xem</Badge>
          ) : visibleAction === 'weekly' ? (
            <Badge variant="neutral" size="default" className="h-9 px-3 text-xs flex items-center">
              Chế độ xem tổng hợp tuần (Chỉ đọc)
            </Badge>
          ) : visibleAction === 'empty' ? null : visibleAction === 'readonly' ? (
            <Badge variant="neutral" size="default">Chỉ xem</Badge>
          ) : visibleAction === 'supplemental' ? (
            <Button
              variant="default"
              size="default"
              disabled={commandsLocked}
              onClick={onOpenSupplemental}
            >
              Xuất bổ sung ca
            </Button>
          ) : (
            <>
              <Button
                variant="outline"
                size="default"
                disabled={commandsLocked}
                onClick={onFillAll}
              >
                Điền đủ toàn bộ
              </Button>
              <span
                className="inline-flex rounded focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-blue-500"
                tabIndex={submitDisabled && submitReason ? 0 : undefined}
                title={submitReason}
                aria-describedby={submitReason ? 'mrx-daily-submit-reason' : undefined}
              >
                <Button
                  variant="default"
                  size="default"
                  onClick={() => void onSubmit()}
                  disabled={submitDisabled}
                  title={submitReason}
                  aria-describedby={submitReason ? 'mrx-daily-submit-reason' : undefined}
                  loading={saving}
                  loadingText="Đang ghi…"
                >
                  Xác nhận xuất kho
                </Button>
              </span>
              {submitReason && <span id="mrx-daily-submit-reason" className="sr-only">{submitReason}</span>}
            </>
          )}
        </WorkspaceHeader.Actions>
      }
    />
  );
}
