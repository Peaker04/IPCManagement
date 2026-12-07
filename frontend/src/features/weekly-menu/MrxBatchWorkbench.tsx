import { useEffect, useId, useRef, useState } from 'react';
import { useNavigate, useSearchParams } from 'react-router-dom';
import { TelemetrySubbar } from '../../components/workbench/TelemetrySubbar';
import { StateBoundary } from '../../components/workbench/StateBoundary';
import { WorkspaceFrame } from '../../components/workbench/WorkspaceFrame';
import { ReconciliationLifecycleStrip } from '../../components/workbench/ReconciliationLifecycleStrip';
import { ActionGuard } from '../../components/ui/action-guard';
import { Button } from '../../components/ui/button';
import { Badge } from '../../components/ui/badge';
import { InlineBanner } from '../../components/ui/inline-banner';
import { MrxMissingBomBanner } from './MrxMissingBomBanner';
import { toVietnameseDate, weekStartFor } from '../../utils/dates';
import { WeeklyMenuImportModal } from './WeeklyMenuImportModal';
import { MrxPendingRequestsPanel } from './MrxPendingRequestsPanel';
import { MrxSourceEditGrid } from './MrxSourceEditGrid';
import { MrxSourceChangePanel } from './MrxSourceChangePanel';
import { useMrxSourceEdit } from './hooks/useMrxSourceEdit';
import { useAuth } from '../../store/useAuth';
import { MrxBatchDishesModal } from '../../components/workbench/MrxBatchDishesModal';
import { DishBomBatchImportModal } from '../../components/workbench/DishBomBatchImportModal';
import { MrxBatchHeaderBranch } from './branches/MrxBatchHeaderBranch';
import { workspaceSessionStore } from '../../store/workspaceSessionStore';
import { useMrxBatchWorkspace } from './hooks/useMrxBatchWorkspace';
import { useOptionalDirtyNavigation } from '../../components/workbench/dirty-navigation-context';
import { bomApi } from '../../api/bomApi';
import { useWorkbenchQuery } from '../../hooks/useWorkbenchQuery';

export function MrxBatchWorkbench() {
  const navigate = useNavigate();
  const [searchParams, setSearchParams] = useSearchParams();
  const [sourceMode, setSourceMode] = useState<'completion' | 'dish-edit'>('completion');
  const [openBomScope, setOpenBomScope] = useState<string | null>(null);
  const [sourceChangeReason, setSourceChangeReason] = useState('');
  const [isSourceReviewOpen, setIsSourceReviewOpen] = useState(false);
  const sourceGridRef = useRef<HTMLDivElement>(null);
  const servingErrorId = useId();
  const [showServingErrors, setShowServingErrors] = useState(false);
  const reviewTriggerRef = useRef<HTMLButtonElement>(null);
  const inboxTriggerRef = useRef<HTMLButtonElement>(null);
  const restoreReviewFocusRef = useRef(false);
  const { hasRole, canNavigate, operationalMode } = useAuth();

  const {
    canOpenWarehouse,
    canReviewSourceChanges,
    customers,
    customerId,
    setCustomerId,
    weekStartDate,
    setWeekStartDate,
    source,
    batch,
    preview,
    stateProps,
    isSubmitting,
    actionError,
    isActionConflict,
    setActionError,
    changeMessage,
    setChangeMessage,
    changeInbox,
    reviewRequest,
    setReviewRequest,
    isImportModalOpen,
    setIsImportModalOpen,
    isDishesModalOpen,
    setIsDishesModalOpen,
    isRefreshing,
    handleRefresh,
    handleImportSuccess,
    decideSourceChange,
    invalidateQuantityPreview,
    loadSource,
    primaryAction,
  } = useMrxBatchWorkspace();
  const sourceEdit = useMrxSourceEdit({
    customerId,
    weekStartDate,
    enabled: Boolean(source),
    isParentTransitioning: Boolean(stateProps.isPreviousData),
    sourceVersionKey: `${source?.menuVersionId ?? ''}:${batch?.version ?? ''}`,
  });
  const dirtyNavigation = useOptionalDirtyNavigation();
  const registerDirty = dirtyNavigation?.registerDirty;
  const sourceDirty = sourceEdit.changedLines.length > 0 || Boolean(sourceChangeReason.trim());
  const busy = isSubmitting || sourceEdit.isSubmitting || sourceEdit.reloadRequired;
  useEffect(() => {
    if (!registerDirty || (!sourceDirty && !busy)) return;
    return registerDirty(`mrx-source:${customerId}:${weekStartDate}`, { blockNavigation: busy });
  }, [registerDirty, sourceDirty, busy, customerId, weekStartDate]);
  const guardScopeChange = (action: () => void) => {
    const discardAndNavigate = () => {
      sourceEdit.reset();
      setSourceChangeReason('');
      setIsSourceReviewOpen(false);
      setSourceMode('completion');
      action();
    };
    if (dirtyNavigation) {
      if (dirtyNavigation.requestNavigation(discardAndNavigate)) discardAndNavigate();
    } else if (!sourceDirty && !busy) discardAndNavigate();
  };
  const actorRole = hasRole(['Admin', 'ADMIN']) ? 'ADMIN'
    : hasRole(['Manager', 'MANAGER', 'Quản lý']) ? 'MANAGER'
      : hasRole(['Coordinator', 'COORDINATOR', 'Điều phối']) ? 'COORDINATOR'
        : 'WAREHOUSE';
  const isCompleted = batch?.status === 'COMPLETED' || sourceEdit.editScope?.batchStatus === 'COMPLETED';
  const canImportCurrentWeek = !batch || batch.status === 'DRAFT';
  const canImportMenus = operationalMode === 'MATERIAL_RECONCILIATION'
    && actorRole !== 'WAREHOUSE' && canNavigate('/weekly-menu', '?view=mrx-batch');
  const canEditSource = canImportMenus && !isCompleted;
  const menuVersionId = source?.menuVersionId ?? '';
  const bomScopeKey = `mrx_bom_coverage:${customerId}:${weekStartDate}:${menuVersionId}`;
  const isBatchBomModalOpen = openBomScope === bomScopeKey;
  const canReadBomCoverage = operationalMode === 'MATERIAL_RECONCILIATION' && canImportCurrentWeek
    && Boolean(customerId && weekStartDate && menuVersionId) && !stateProps.isPreviousData;
  const bomCoverageQuery = useWorkbenchQuery({
    scopeKey: bomScopeKey,
    cacheKey: bomScopeKey,
    enabled: canReadBomCoverage,
    refetchOnVisibilityChange: !sourceDirty,
    queryFn: (_, signal) => bomApi.getMrxWeeklyCoverage(customerId, weekStartDate, menuVersionId, signal),
  });
  const coverage = bomCoverageQuery.data;
  const currentBomCoverage = canReadBomCoverage && !bomCoverageQuery.stateProps.error
    && !bomCoverageQuery.stateProps.isPreviousData && coverage?.customerId.toLowerCase() === customerId.toLowerCase()
    && coverage.weekStartDate === weekStartDate && coverage.menuVersionId.toLowerCase() === menuVersionId.toLowerCase()
    ? coverage : null;
  const missingBoms = currentBomCoverage?.missingDishes ?? [];
  const canWriteBom = (actorRole === 'ADMIN' || actorRole === 'MANAGER')
    && canNavigate('/admin-data', '?view=bom');
  const isNewImport = searchParams.get('action') === 'import';
  const importDisabledReason = customers.length === 0
    ? 'Cần tải được danh sách khách hàng trước khi nhập thực đơn.'
    : sourceDirty || isSourceReviewOpen
      ? 'Hãy lưu hoặc hủy thay đổi nguồn đang chỉnh sửa trước khi nhập thực đơn mới.'
      : undefined;
  const canOpenImport = canImportMenus && !busy && !importDisabledReason
    && !reviewRequest && !isDishesModalOpen && !isBatchBomModalOpen;
  const openNewImport = () => {
    if (!canOpenImport) return;
    setSearchParams((current) => {
      const next = new URLSearchParams(current);
      next.set('action', 'import');
      return next;
    }, { replace: true });
  };
  const closeImport = () => {
    setIsImportModalOpen(false);
    if (isNewImport) setSearchParams((current) => {
      const next = new URLSearchParams(current);
      next.delete('action');
      return next;
    }, { replace: true });
  };
  const missingServingsCount = sourceEdit.missingServingsCount;
  const initialEntry = Boolean(sourceEdit.editScope?.days.some(day => !day.isLocked))
    && sourceEdit.editScope!.days.filter(day => !day.isLocked).every(day => day.shifts.every(shift => shift.savoryServings == null && shift.vegetarianServings == null));
  const reviewSource = async () => {
    setShowServingErrors(true);
    const missing = sourceEdit.firstMissingServing;
    if (missing) {
      const inputs = sourceGridRef.current?.querySelectorAll<HTMLInputElement>('input[data-serving-date]');
      Array.from(inputs ?? []).find(input => input.dataset.servingDate === missing.serviceDate
        && input.dataset.servingShift === missing.shiftName && input.dataset.servingVariant === missing.variant)?.focus();
      return;
    }
    if (await sourceEdit.preview()) setIsSourceReviewOpen(true);
  };
  const hasMissingSplit = missingServingsCount > 0;
  const isSplitScopeUnavailable = Boolean(source && (sourceEdit.isLoading || sourceEdit.isTransitioningScope || !sourceEdit.editScope));
  const footerNeedsServings = primaryAction?.label === 'Kiểm tra định lượng';
  const footerPrimaryLabel = footerNeedsServings ? 'Lưu & kiểm tra định lượng' : primaryAction?.label;
  const quantityCheckStatus = !batch && preview
    ? (preview.diagnostics.length > 0 ? 'Cần xử lý lỗi định lượng' : 'Đã kiểm tra định lượng')
    : 'Nguồn tuần đã sẵn sàng kiểm tra định lượng';
  const changeServings = (date: string, shift: string, variant: 'savory' | 'vegetarian', value: number | null) => {
    if (!canEditSource) return;
    invalidateQuantityPreview();
    sourceEdit.setServings(date, shift, variant, value);
  };
  const changeDish = (date: string, shift: string, dishSlot: string, dishId: string) => {
    if (!canEditSource) return;
    invalidateQuantityPreview();
    sourceEdit.setDish(date, shift, dishSlot, dishId);
  };

  useEffect(() => {
    if (!isSourceReviewOpen && restoreReviewFocusRef.current) {
      reviewTriggerRef.current?.focus();
      restoreReviewFocusRef.current = false;
    }
  }, [isSourceReviewOpen]);

  useEffect(() => { if (!reviewRequest) inboxTriggerRef.current?.focus(); }, [reviewRequest]);

  const closeSourceReview = () => {
    restoreReviewFocusRef.current = true;
    setIsSourceReviewOpen(false);
  };

  const isScopePending = !stateProps.error && Boolean(stateProps.isPreviousData || stateProps.isLoading);

  return (
    <WorkspaceFrame.Root className="select-text">
      {!reviewRequest && <>
      <MrxBatchHeaderBranch
        isPending={isScopePending}
        customers={customers}
        customerId={customerId}
        onSelectCustomer={(nextId) => {
          if (nextId === customerId) return;
          guardScopeChange(() => {
            setActionError(null);
            const matched = customers.find((c) => c.customerId === nextId);
            setCustomerId(nextId);
            workspaceSessionStore.setScope({ customerId: nextId, customerCode: matched?.customerCode || '', customerName: matched?.customerName || '' });
            setSearchParams(curr => { const next = new URLSearchParams(curr); next.set('customerId', nextId); next.delete('batchId'); return next; }, { replace: true });
          });
        }}
        weekStartDate={weekStartDate}
        onSelectWeekStartDate={(date) => {
          const monday = weekStartFor(date);
          if (monday === weekStartDate) return;
          guardScopeChange(() => {
            setActionError(null);
            setWeekStartDate(monday);
            workspaceSessionStore.setScope({ weekStartDate: monday, serviceDate: monday });
            setSearchParams(curr => { const next = new URLSearchParams(curr); next.set('weekStartDate', monday); next.delete('batchId'); return next; }, { replace: true });
          });
        }}
        batch={batch}
        source={source}
        isSubmitting={busy || Boolean(reviewRequest)}
        isRefreshing={isRefreshing}
        onRefresh={() => {
          handleRefresh();
          if (canReadBomCoverage) void bomCoverageQuery.refetch(true);
        }}
        onOpenImport={canImportMenus && !stateProps.error ? () => {
          if (!source || !canImportCurrentWeek) openNewImport();
          else if (canOpenImport) setIsImportModalOpen(true);
        } : undefined}
        importDisabledReason={importDisabledReason}
        primaryAction={canImportMenus || source || batch || isSourceReviewOpen || sourceEdit.changedLines.length > 0 || hasMissingSplit ? null : primaryAction}
      />

      <TelemetrySubbar
        responsive
        className="mrx-tools-subbar"
        leftControls={
          <div className="flex items-center gap-3">
            <span className="text-xs font-semibold text-slate-700">Vòng đời lô:</span>
            <ReconciliationLifecycleStrip status={batch?.status} isPending={isScopePending} />
            {!batch && !isScopePending && <span className="sr-only">Chưa khởi tạo lô đối soát</span>}
          </div>
        }
        telemetryPills={<div className="mrx-metadata-slot">{isScopePending ? <span role="status" className="sr-only">Đang xác minh dữ liệu nguồn…</span> :
          <div className="flex items-center gap-2 text-xs">
            <span className="text-slate-500">Phiên bản nguồn:</span>
            <strong className="font-mono text-slate-900 min-w-[2ch] tabular-nums">{source ? `v${source.menuVersionNo ?? '—'}` : '—'}</strong>
            {source && (
              <>
                <span className="text-slate-300">·</span>
                <Badge
                  variant={
                    source.menuVersionStatus === 'PUBLISHED' || source.menuVersionStatus === 'ACTIVE'
                      ? 'success'
                      : 'warning'
                  }
                  size="sm"
                >
                  {source.menuVersionStatus === 'PUBLISHED' || source.menuVersionStatus === 'ACTIVE'
                    ? 'Đã xuất bản'
                    : 'Bản nháp'}
                </Badge>
                {missingServingsCount > 0 && (
                  <>
                    <span className="text-slate-300">·</span>
                    <Badge variant="warning" size="sm">Thiếu {missingServingsCount} ô số suất</Badge>
                  </>
                )}
                {batch?.status === 'DRAFT' && (
                  <span className="text-slate-500 hidden xl:inline">· Kiểm tra phân rã định lượng rồi bấm "Đóng băng lô"</span>
                )}
                {batch?.status === 'READY' && (
                  <span className="text-slate-500 hidden xl:inline">· Sẵn sàng chuyển sang Kho</span>
                )}
              </>
            )}
          </div>}
        </div>}
        rightActions={
          <div className="flex items-center gap-1.5" inert={isScopePending || undefined}>
            {sourceDirty && <Button variant="outline" size="xs" disabled={busy} onClick={() => guardScopeChange(() => sourceGridRef.current?.focus())}>Bỏ sửa nguồn</Button>}
            {batch && !isSourceReviewOpen && (
              <Button
                variant="outline"
                size="xs"
                disabled={isSubmitting}
                onClick={() => setIsDishesModalOpen(true)}
                aria-label="Món & BOM đã đóng băng"
                className="h-7 text-xs font-medium"
              >
                Món & BOM đã đóng băng
              </Button>
            )}
            {source && canEditSource && !isSourceReviewOpen && (
              <ActionGuard
                capabilityId="RECON.SOURCE_CHANGE.PREVIEW"
                roles={['ADMIN', 'MANAGER', 'Quản lý', 'COORDINATOR', 'Điều phối']}
                permissions="reconciliation.source.read"
                allowedModes={['MATERIAL_RECONCILIATION']}
                mode="hide"
                reason="Chỉ khả dụng cho nguồn MRX đã phát hành."
              >
                <Button
                  variant="outline"
                  size="xs"
                  disabled={isSubmitting}
                  onClick={() => setSourceMode((current) => current === 'dish-edit' ? 'completion' : 'dish-edit')}
                  aria-label={sourceMode === 'dish-edit' ? 'Xem menu đã gộp' : 'Chỉnh sửa món'}
                  className="h-7 text-xs font-medium"
                >
                  {sourceMode === 'dish-edit' ? 'Xem menu đã gộp' : 'Chỉnh sửa món'}
                </Button>
              </ActionGuard>
            )}
            {canReviewSourceChanges && changeInbox.length > 0 && !isSourceReviewOpen && (
              <Button
                ref={inboxTriggerRef}
                variant="outline"
                size="xs"
                disabled={busy || sourceDirty || Boolean(reviewRequest)}
                onClick={() => {
                  setIsSourceReviewOpen(false);
                  setActionError(null);
                  navigate("/approvals?targetType=mrx-source-change&targetId=" + encodeURIComponent(changeInbox[0].menuAmendmentId));
                }}
                className="h-7 text-xs font-medium"
              >
                Yêu cầu chờ duyệt ({changeInbox.length})
              </Button>
            )}
          </div>
        }
      />
      </>}

      {batch && !changeMessage && !canOpenWarehouse && !reviewRequest && (batch.status === 'TRANSFERRED' || batch.status === 'IN_PROGRESS') && (
        <InlineBanner variant="info" title={batch.status === 'TRANSFERRED' ? 'Đã bàn giao · Chờ Kho xuất nguyên liệu.' : 'Kho đang xử lý xuất nguyên liệu cho lô.'} />
      )}

      {actionError && !reviewRequest && (
        <InlineBanner
          variant="error"
          title="Lỗi thao tác"
          onClose={() => setActionError(null)}
          className="shrink-0 rounded-none border-x-0"
        >
          {actionError.message}
        </InlineBanner>
      )}

      <WorkspaceFrame.Body>
        {sourceEdit.reloadRequired && <InlineBanner variant="warning" title="Thay đổi đã được tiếp nhận. Tải lại nguồn trước khi thao tác tiếp; không gửi lại."
          actionLabel="Tải lại nguồn đã lưu" isActionLoading={sourceEdit.isLoading || sourceEdit.isSubmitting}
          onAction={async () => {
            if (!await sourceEdit.reload()) return;
            setSourceChangeReason(''); setIsSourceReviewOpen(false); setSourceMode('completion');
            invalidateQuantityPreview(); await loadSource(true);
            setChangeMessage('Đã tải lại nguồn sau thay đổi được tiếp nhận.');
          }} />}
        {reviewRequest ? (
          <MrxPendingRequestsPanel
            requests={changeInbox}
            initialRequest={reviewRequest}
            isSubmitting={isSubmitting}
            error={actionError}
            onRequestChange={() => setActionError(null)}
            onClose={() => setReviewRequest(null)}
            onDecide={decideSourceChange}
          />
        ) : <StateBoundary
          {...stateProps}
          isLoading={stateProps.isLoading || Boolean(source && !sourceEdit.editScope && !sourceEdit.error)}
          hasExistingData={Boolean(source && sourceEdit.editScope)}
          error={stateProps.error || (!sourceEdit.editScope ? sourceEdit.readError ?? sourceEdit.error : null)}
          isPreviousData={Boolean(stateProps.isPreviousData || sourceEdit.isTransitioningScope)}
          onRetry={() => { if (source && !sourceEdit.editScope) void sourceEdit.reload(); else void loadSource(true); }}
          loadingVariant="matrix"
          loadingGeometry={{ kind: 'matrix', columns: 8, rows: 10, columnWidths: ['160px', '14%', '14%', '14%', '14%', '14%', '14%', '14%'] }}
          isEmpty={stateProps.isEmpty || Boolean(batch && !source)}
          emptyTitle={batch && !source ? 'Không có nguồn thực đơn để hiển thị' : stateProps.emptyTitle}
          emptyDescription={batch && !source ? 'Lô đối soát vẫn được giữ nguyên. Chỉ có thể tra cứu dữ liệu đã đóng băng; không thể dựng lại nguồn từ BOM hiện tại.' : stateProps.emptyDescription}
        >
          {source && (sourceEdit.editScope ? (
            isSourceReviewOpen ? (
              <MrxSourceChangePanel
                initialEntry={initialEntry}
                previewResult={sourceEdit.previewResult}
                actorRole={actorRole}
                changedLinesCount={sourceEdit.changedLines.length}
                reason={sourceChangeReason}
                onReasonChange={setSourceChangeReason}
                onBack={closeSourceReview}
                onPreview={() => void sourceEdit.preview()}
                onApply={async () => {
                  if (!await sourceEdit.apply(sourceChangeReason)) return false;
                  invalidateQuantityPreview();
                  await loadSource(true);
                  setSourceMode('completion');
                  setIsSourceReviewOpen(false);
                  setSourceChangeReason('');
                  setChangeMessage('Đã áp dụng thay đổi nguồn.');
                  return true;
                }}
                onSubmit={async () => {
                  if (!await sourceEdit.submit(sourceChangeReason)) return;
                  invalidateQuantityPreview();
                  setSourceMode('completion');
                  setIsSourceReviewOpen(false);
                  setSourceChangeReason('');
                  setChangeMessage('Đã gửi yêu cầu thay đổi để duyệt.');
                }}
                isSubmitting={busy}
                reloadRequired={sourceEdit.reloadRequired}
                hasConflict={sourceEdit.hasConflict}
                onReload={sourceEdit.reload}
                error={sourceEdit.error}
              />
            ) : (
              <div className="flex h-full min-h-0 flex-col bg-white">
                {((preview?.diagnostics.length && sourceEdit.changedLines.length === 0) || missingBoms.length > 0) && (
                  <MrxMissingBomBanner
                    isBlockingPreview={Boolean(preview?.diagnostics.length && sourceEdit.changedLines.length === 0)}
                    missingBoms={missingBoms}
                    previewDiagnostics={sourceEdit.changedLines.length === 0 ? preview?.diagnostics : undefined}
                    previewDiagnosticGroups={sourceEdit.changedLines.length === 0 ? preview?.diagnosticGroups : undefined}
                    canWriteBom={canWriteBom}
                    canTriggerBomAction={Boolean(currentBomCoverage && canWriteBom && !busy && !bomCoverageQuery.stateProps.isFetching && missingBoms.length > 0)}
                    onOpenBomImport={() => setOpenBomScope(bomScopeKey)}
                  />
                )}

                {sourceEdit.error && <InlineBanner
                  variant={sourceEdit.hasConflict ? 'conflict' : 'error'}
                  actionLabel={sourceEdit.hasConflict ? 'Tải lại ngày khóa' : (sourceEdit.readError && !sourceDirty && !sourceEdit.reloadRequired ? 'Thử lại' : undefined)}
                  isActionLoading={sourceEdit.isLoading}
                  onAction={() => void sourceEdit.reload()}>
                  {sourceEdit.error.message}
                </InlineBanner>}
                <div ref={sourceGridRef} tabIndex={-1} className="min-h-0 flex-1">
                  <MrxSourceEditGrid disabled={busy || sourceEdit.isLoading || sourceEdit.isTransitioningScope} servingErrorId={showServingErrors && hasMissingSplit ? servingErrorId : undefined} mode={sourceMode} readOnly={!canEditSource} editScope={sourceEdit.editScope} draft={sourceEdit.draft} dishOptions={sourceEdit.dishOptions} onServingsChange={changeServings} onDishChange={changeDish} lockedHighlight={sourceEdit.lockedHighlight} />
                </div>

                {canReadBomCoverage && bomCoverageQuery.stateProps.isLoading &&
                  <p role="status" className="sr-only">Đang kiểm tra món thiếu BOM…</p>}
                {canReadBomCoverage && bomCoverageQuery.stateProps.error &&
                  <InlineBanner variant="error" title="Chưa kiểm tra được BOM"
                    actionLabel="Thử lại" onAction={() => void bomCoverageQuery.refetch(true)}>
                    {bomCoverageQuery.stateProps.error.message}
                  </InlineBanner>}

                {!isCompleted && <div className="flex shrink-0 items-center justify-between gap-3 border-t border-slate-200 bg-white px-3 py-2">
                  <span id={showServingErrors && hasMissingSplit ? servingErrorId : undefined} role={showServingErrors && hasMissingSplit ? 'alert' : 'status'} className="text-xs text-slate-600">
                    {showServingErrors && hasMissingSplit
                      ? `Cần nhập đủ suất Mặn và Chay. Còn thiếu ${missingServingsCount} ô số suất.`
                      : sourceEdit.changedLines.length > 0
                        ? `${sourceEdit.changedLines.length} thay đổi chưa xem ảnh hưởng`
                        : hasMissingSplit ? `Thiếu ${missingServingsCount} ô số suất`
                          : batch?.status === 'TRANSFERRED' || batch?.status === 'IN_PROGRESS' ? 'Đã bàn giao Kho; ngày đã xuất được khóa sửa'
                              : quantityCheckStatus}
                  </span>
                  {canEditSource && (sourceEdit.changedLines.length > 0 ? (
                    <Button ref={reviewTriggerRef} variant="default" size="sm" disabled={busy} onClick={() => void reviewSource()}>
                      {sourceEdit.isSubmitting ? 'Đang kiểm tra…' : initialEntry ? 'Kiểm tra số suất' : 'Tiếp tục xem ảnh hưởng'} ({sourceEdit.changedLines.length})
                    </Button>
                  ) : primaryAction && footerPrimaryLabel ? (
                    <ActionGuard
                      capabilityId={primaryAction.capability}
                      roles={['ADMIN', 'MANAGER', 'Quản lý', 'COORDINATOR', 'Điều phối']}
                      permissions="reconciliation.source.read"
                      allowedModes={['MATERIAL_RECONCILIATION']}
                      mode="hide"
                      reason="Chỉ Điều phối được thực hiện bước này trong chế độ MRX."
                    >
                      <Button
                        variant="default"
                        size="sm"
                        disabled={busy || (footerNeedsServings && (isSplitScopeUnavailable || hasMissingSplit))}
                        onClick={primaryAction.action}
                      >
                        {footerNeedsServings && isSplitScopeUnavailable
                          ? 'Đang kiểm tra dữ liệu…'
                          : footerNeedsServings && hasMissingSplit ? 'Cần nhập đủ suất Mặn và Chay' : footerPrimaryLabel}
                      </Button>
                    </ActionGuard>
                  ) : null)}
                </div>}
              </div>
            )
          ) : (
            <div className="flex flex-1 flex-col items-center justify-center gap-3 p-6 text-center">
              <p role={sourceEdit.error ? 'alert' : 'status'} className="text-sm text-slate-700">{sourceEdit.error?.message || 'Đang tải phạm vi nguồn tuần MRX…'}</p>
              {sourceEdit.error && <Button variant="outline" size="sm" onClick={() => void sourceEdit.reload()}>Thử lại</Button>}
            </div>
          ))}
        </StateBoundary>}
        {actionError && !reviewRequest && (
          <InlineBanner
            variant={isActionConflict ? 'conflict' : 'error'}
            title={isActionConflict ? 'Xung đột dữ liệu đồng thời' : 'Lỗi thao tác'}
            actionLabel={isActionConflict ? 'Tải lại dữ liệu mới nhất' : undefined}
            onAction={isActionConflict ? () => { setActionError(null); void handleRefresh(); } : undefined}
            onClose={() => setActionError(null)}
            className="shrink-0 rounded-none border-x-0"
          >
            {actionError.message}
          </InlineBanner>
        )}
      </WorkspaceFrame.Body>

      {changeMessage && !reviewRequest && (
        <InlineBanner
          variant="success"
          title={changeMessage}
          children={!canOpenWarehouse && batch?.status === 'TRANSFERRED' ? 'Đã bàn giao · Chờ Kho xuất nguyên liệu.' : undefined}
          actionLabel={canOpenWarehouse && batch && (batch.status === 'TRANSFERRED' || batch.status === 'IN_PROGRESS') ? 'Mở trạm Kho xuất ngày' : undefined}
          onAction={canOpenWarehouse && batch && (batch.status === 'TRANSFERRED' || batch.status === 'IN_PROGRESS')
            ? () => navigate(`/warehouse?view=mrx-daily&batchId=${batch.batchId}&date=${weekStartDate}`)
            : undefined}
          onClose={() => setChangeMessage('')}
          className="shrink-0 rounded-none border-x-0 py-1.5"
        />
      )}

      {canOpenImport && (isImportModalOpen || isNewImport) && <WeeklyMenuImportModal
        isOpen
        onClose={closeImport}
        customers={customers}
        initialCustomerId={customers.some((item) => item.customerId === customerId) ? customerId : undefined}
        initialWeekStartDate={isNewImport ? '' : weekStartDate}
        initialScopeIntent={isNewImport ? 'new-week' : 'current-week'}
        currentWeekStartDate={canImportCurrentWeek ? weekStartDate : undefined}
        blockedScope={!canImportCurrentWeek ? { customerId, weekStartDate } : undefined}
        mrxActorRole={actorRole}
        onImportSuccess={handleImportSuccess}
      />}

      <MrxBatchDishesModal
        isOpen={isDishesModalOpen}
        onClose={() => setIsDishesModalOpen(false)}
        batchId={batch?.batchId || ''}
        customerName={customers.find((c) => c.customerId === customerId)?.customerName || ''}
      />

      {currentBomCoverage && canWriteBom && <DishBomBatchImportModal
        key={bomScopeKey}
        isOpen={isBatchBomModalOpen}
        onClose={() => setOpenBomScope(null)}
        mrxShared
        initialPriceTier={currentBomCoverage.priceTierAmount}
        initialCustomerId={customerId}
        initialTemplateType="missing"
        mrxWeekStartDate={weekStartDate}
        mrxMenuVersionId={menuVersionId}
        missingDishesDiagnostics={missingBoms.map(dish =>
          `${dish.dishName} · ${dish.occurrences.map(item => toVietnameseDate(item.serviceDate)).filter((day, index, days) => days.indexOf(day) === index).join(', ')}`)}
        onImportSuccess={() => {
          setOpenBomScope(null);
          setChangeMessage('Đã lưu BOM dùng chung.');
          handleImportSuccess();
          void bomCoverageQuery.refetch(true);
        }}
      />}
    </WorkspaceFrame.Root>
  );
}
