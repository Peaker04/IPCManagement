import { describe, it, expect, vi } from 'vitest';
import { render, screen } from '@testing-library/react';
import { ReconciliationHeaderBranch } from '../features/reconciliation/branches/ReconciliationHeaderBranch';
import { MrxBatchHeaderBranch } from '../features/weekly-menu/branches/MrxBatchHeaderBranch';
import { MrxDailyHeaderBranch } from '../features/warehouse/branches/MrxDailyHeaderBranch';
import { TelemetrySubbar } from '../components/workbench/TelemetrySubbar';
import type { MrxBatch, MrxBatchSummary } from '../api/mrxApi';

describe('Zero-Jitter Header Geometry & Reserved Badge Anchors', () => {
  it('keeps pending warehouse and source headers from presenting old-scope actions and statuses', () => {
    const dailyProps = { batches: [], activeBatchId: 'b', batchStatus: 'COMPLETED',
      onSelectBatch: vi.fn(), activeDate: '2026-09-21', onSelectDate: vi.fn(), isWeeklyAll: false,
      hasInitialIssue: true, canIssueBatch: false, onOpenSupplemental: vi.fn(), onFillAll: vi.fn(), onSubmit: vi.fn(),
      canSubmit: false, saving: false, linesCount: 3 };
    const { rerender } = render(<>
      <MrxDailyHeaderBranch {...dailyProps} isPending />
      <MrxBatchHeaderBranch customers={[]} customerId="c" weekStartDate="2026-09-21" isPending
        onSelectCustomer={vi.fn()} onSelectWeekStartDate={vi.fn()}
        batch={{ batchId: 'a', status: 'READY', version: 1, createdAt: '2026-09-21', menuVersionId: 'm', quantityImportBatchId: 'i', lines: [] }}
        isSubmitting={false} isRefreshing={false} onRefresh={vi.fn()} primaryAction={null} />
    </>);
    expect(screen.getAllByText('Đang tải phạm vi mới')).toHaveLength(2);
    for (const status of screen.getAllByText('Đang tải phạm vi mới')) expect(status).toHaveClass('sr-only');
    expect(screen.queryByRole('button', { name: 'Xuất bổ sung ca' })).not.toBeInTheDocument();
    expect(screen.queryByText('Sẵn sàng chuyển kho')).not.toBeInTheDocument();
    rerender(<MrxDailyHeaderBranch {...dailyProps} scopeError />);
    expect(screen.getByText('Không xác minh được lô')).toBeInTheDocument();
    expect(screen.queryByText('Đang tải phạm vi mới')).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Xuất bổ sung ca' })).not.toBeInTheDocument();
    rerender(<MrxDailyHeaderBranch {...dailyProps} batchStatus="IN_PROGRESS" canIssueBatch />);
    const action = screen.getByRole('button', { name: 'Xuất bổ sung ca' });
    expect(action).toBeEnabled();
    rerender(<MrxDailyHeaderBranch {...dailyProps} activeBatchId="next" isPending />);
    expect(screen.getByRole('button', { name: 'Xuất bổ sung ca' })).toBe(action);
    expect(action).toBeDisabled();
    expect(screen.getByText(/thao tác đang hiển thị thuộc lô trước/)).toHaveClass('sr-only');
    rerender(<MrxDailyHeaderBranch {...dailyProps} activeBatchId="next" batchStatus="COMPLETED" />);
    expect(action).not.toBeInTheDocument();
    expect(screen.getByText('Chỉ xem')).toBeVisible();
  });
  it('reserves fixed badge anchor slot when batchStatus is null, maintaining layout geometry', () => {
    const { container: emptyContainer } = render(
      <ReconciliationHeaderBranch
        activeReportTab="lines"
        customerCode="ANV"
        customers={[{ customerId: 'c1', customerCode: 'ANV', customerName: 'Amann' }]}
        onSelectCustomer={vi.fn()}
        batchId="b1"
        batchCount={1}
        batches={[]}
        selectedMonth="2026-09"
        onSelectMonth={vi.fn()}
        onSelectBatch={vi.fn()}
        onOpenBatchPicker={vi.fn()}
        batchStatus={undefined}
        statusLabels={{ IN_PROGRESS: 'Đang đối chiếu' }}
        isRefreshing={false}
        onRefresh={vi.fn()}
        canComplete={false}
        onOpenComplete={vi.fn()}
      />
    );

    // Reserved anchor slot exists with min-w-[110px]
    const slot = emptyContainer.querySelector('.min-w-\\[110px\\]');
    expect(slot).toBeInTheDocument();
    // Badge inside is not rendered yet
    expect(slot?.children.length).toBe(0);
  });

  it('leaves the lifecycle status and its space to the workbench strip', () => {
    const { container: populatedContainer } = render(
      <MrxBatchHeaderBranch
        customers={[{ customerId: 'c1', customerCode: 'ANV', customerName: 'Amann' }]}
        customerId="c1"
        onSelectCustomer={vi.fn()}
        weekStartDate="2026-09-14"
        onSelectWeekStartDate={vi.fn()}
        batch={{
          batchId: 'b1', status: 'IN_PROGRESS', version: 1, createdAt: '2026-09-14T00:00:00Z',
          menuVersionId: 'menu-v1', quantityImportBatchId: 'import-1', lines: [],
        } satisfies MrxBatch}
        source={null}
        isSubmitting={false}
        isRefreshing={false}
        onRefresh={vi.fn()}
        onOpenImport={vi.fn()}
        primaryAction={null}
      />
    );

    expect(populatedContainer.querySelector('[data-slot="header-badge-anchor"]')).not.toBeInTheDocument();
    expect(screen.queryByText('Đang xuất ca')).not.toBeInTheDocument();
  });

  it('MrxDailyHeaderBranch: reserves badge anchor slot preserving header layout', () => {
    const { container } = render(
      <MrxDailyHeaderBranch
        batches={[{
          batchId: 'b1', status: 'IN_PROGRESS', version: 1, createdAt: '2026-09-21T00:00:00Z',
          customerId: 'c1', customerCode: 'DAV', customerName: 'Draxlmaier', weekStartDate: '2026-09-21', weekEndDate: '2026-09-26',
        } satisfies MrxBatchSummary]}
        activeBatchId="b1"
        onSelectBatch={vi.fn()}
        activeDate="2026-09-21"
        onSelectDate={vi.fn()}
        isWeeklyAll={false}
        hasInitialIssue={false}
        canIssueBatch
        onOpenSupplemental={vi.fn()}
        onFillAll={vi.fn()}
        onSubmit={vi.fn()}
        canSubmit={false}
        saving={false}
        linesCount={5}
      />
    );

    const slot = container.querySelector('.min-w-\\[110px\\]');
    expect(slot).toBeInTheDocument();
    expect(slot).toHaveTextContent('Đang đối chiếu');
    expect(screen.queryByText('IN_PROGRESS')).not.toBeInTheDocument();
  });

  it('C6 & C8: ReconciliationHeaderBranch reserves min-h-9 on completed tab and omits animate-in on status badge', () => {
    const { container, rerender } = render(
      <ReconciliationHeaderBranch
        activeReportTab="completed"
        customerCode="ANV"
        customers={[{ customerId: 'c1', customerCode: 'ANV', customerName: 'Amann' }]}
        onSelectCustomer={vi.fn()}
        batchId="b1"
        batchCount={0}
        batches={[]}
        selectedMonth="2026-09"
        onSelectMonth={vi.fn()}
        onSelectBatch={vi.fn()}
        onOpenBatchPicker={vi.fn()}
        batchStatus="IN_PROGRESS"
        statusLabels={{ IN_PROGRESS: 'Đang đối chiếu' }}
        isRefreshing={false}
        onRefresh={vi.fn()}
        canComplete={false}
        onOpenComplete={vi.fn()}
      />
    );

    const completedBanner = screen.getByText('Lô đối soát đã hoàn tất');
    expect(completedBanner.parentElement).toHaveClass('min-h-9');

    rerender(
      <ReconciliationHeaderBranch
        activeReportTab="lines"
        customerCode="ANV"
        customers={[{ customerId: 'c1', customerCode: 'ANV', customerName: 'Amann' }]}
        onSelectCustomer={vi.fn()}
        batchId="b1"
        batchCount={0}
        batches={[]}
        selectedMonth="2026-09"
        onSelectMonth={vi.fn()}
        onSelectBatch={vi.fn()}
        onOpenBatchPicker={vi.fn()}
        batchStatus="IN_PROGRESS"
        statusLabels={{ IN_PROGRESS: 'Đang đối chiếu' }}
        isRefreshing={false}
        onRefresh={vi.fn()}
        canComplete={false}
        onOpenComplete={vi.fn()}
      />
    );

    const slot = container.querySelector('.min-w-\\[110px\\]');
    expect(slot?.querySelector('.animate-in')).toBeNull();
    expect(screen.queryByText('Chờ hoàn tất xuất kho các ngày')).not.toBeInTheDocument();
  });

  it('TelemetrySubbar omits border-l when telemetryPills is absent and preserves divider when present', () => {
    const { container, rerender } = render(
      <TelemetrySubbar
        responsive
        leftControls={<span>Tiêu đề</span>}
        telemetryPills={null}
        rightActions={<button type="button">Tải Excel</button>}
      />
    );

    const actionWrapNoPills = screen.getByRole('button', { name: 'Tải Excel' }).parentElement!;
    expect(actionWrapNoPills).not.toHaveClass('border-l');
    expect(actionWrapNoPills.parentElement).toHaveClass('ml-auto');
    expect(container.firstElementChild).not.toHaveClass('mrx-tools-subbar');

    rerender(
      <TelemetrySubbar
        responsive
        leftControls={<span>Tiêu đề</span>}
        telemetryPills={<span>Tổng: 3</span>}
        rightActions={<button type="button">Tải Excel</button>}
      />
    );

    const actionWrapWithPills = screen.getByRole('button', { name: 'Tải Excel' }).parentElement!;
    expect(actionWrapWithPills).toHaveClass('border-l');
  });
});
