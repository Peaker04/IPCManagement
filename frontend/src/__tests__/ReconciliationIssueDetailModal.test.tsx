import { afterEach, describe, expect, it, vi } from 'vitest';
import { act, render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { ApiError } from '../api/client';
import * as apiTransport from '../api/client';
import type { MrxInventoryIssueDetail } from '../api/mrxApi';
import { ReconciliationIssueDetailModal } from '../components/workbench/ReconciliationIssueDetailModal';
import { serverStateCache } from '../store/serverStateCache';

describe('ReconciliationIssueDetailModal', () => {
  afterEach(() => {
    vi.restoreAllMocks();
    serverStateCache.deletePrefix('mrx_issue_detail_');
  });

  it('loads each issue identity explicitly, ignores old responses and retries without losing modal close behavior', async () => {
    const issueA: MrxInventoryIssueDetail = { issueId: 'issue-a', issueCode: 'ISS-A', issueDate: '2026-10-19', createdAt: '2026-10-19T07:00:00Z', issuedBy: 'actor-1', warehouseId: 'warehouse-1', sourceFamily: 'MATERIAL_RECONCILIATION', lines: [], provisions: [] };
    const issueB: MrxInventoryIssueDetail = { ...issueA, issueId: 'issue-b', issueCode: 'ISS-B' };
    let resolveA!: (issue: MrxInventoryIssueDetail) => void;
    let resolveB!: (issue: MrxInventoryIssueDetail) => void;
    const transport = vi.spyOn(apiTransport, 'apiClient')
      .mockImplementationOnce(() => new Promise<MrxInventoryIssueDetail>((resolve) => { resolveA = resolve; }))
      .mockImplementationOnce(() => new Promise<MrxInventoryIssueDetail>((resolve) => { resolveB = resolve; }))
      .mockRejectedValueOnce(new ApiError(500, 'Không thể tải phiếu B.'))
      .mockResolvedValueOnce(issueB);
    const onClose = vi.fn();
    const view = (issueId: string, isOpen: boolean) => <><button type="button">Xem phiếu</button><ReconciliationIssueDetailModal isOpen={isOpen} issueId={issueId} onClose={onClose} /></>;
    const { rerender } = render(view('issue-a', false));
    const opener = screen.getByRole('button', { name: 'Xem phiếu' });
    await userEvent.click(opener);
    rerender(view('issue-a', true));
    expect(screen.getByRole('status', { name: 'Đang tải nội dung' })).toBeVisible();
    rerender(view('issue-b', true));
    await act(async () => resolveB(issueB));
    expect(screen.getByRole('dialog', { name: 'Chi tiết phiếu xuất kho' })).toHaveTextContent('ISS-B');
    await act(async () => resolveA(issueA));
    expect(within(screen.getByRole('dialog', { name: 'Chi tiết phiếu xuất kho' })).queryByText('ISS-A')).not.toBeInTheDocument();
    await userEvent.keyboard('{Escape}');
    expect(onClose).toHaveBeenCalledOnce();
    rerender(view('issue-b', false));
    expect(opener).toHaveFocus();
    serverStateCache.delete('mrx_issue_detail_issue-b');
    rerender(view('issue-b', true));
    expect(screen.queryByRole('table')).not.toBeInTheDocument();
    expect(await screen.findByText('Không thể tải phiếu B.')).toBeVisible();
    await userEvent.click(screen.getByRole('button', { name: 'Thử lại' }));
    expect(await within(screen.getByRole('dialog', { name: 'Chi tiết phiếu xuất kho' })).findByText('ISS-B')).toBeVisible();
    expect(screen.queryByText('Không thể tải phiếu B.')).not.toBeInTheDocument();
    expect(transport).toHaveBeenLastCalledWith('/inventory-issues/issue-b?sourceFamily=MATERIAL_RECONCILIATION', { signal: expect.any(AbortSignal) });
    await userEvent.click(screen.getByRole('button', { name: 'Đóng' }));
    expect(onClose).toHaveBeenCalledTimes(2);
    rerender(view('issue-b', false));
    expect(opener).toHaveFocus();
    expect(document.body.style.overflow).not.toBe('hidden');
  });

  it('renders actual issue shortages and excess in ReconciliationIssueDetailModal', async () => {
    vi.spyOn(apiTransport, 'apiClient').mockResolvedValue({
      issueId: 'issue-test-1',
      issueCode: 'ISS-20261019-01',
      issueDate: '2026-10-19',
      warehouseId: 'wh-1',
      warehouseName: 'Kho chính',
      issuedByName: 'Thủ kho A',
      issuedBy: 'user-1',
      createdAt: '2026-10-19T07:30:00Z',
      sourceFamily: 'MATERIAL_RECONCILIATION',
      receivedAt: '2026-10-19T08:00:00Z',
      provisions: [
        { stockMovementId: 'movement-1', ingredientId: 'ing-1', unitId: 'u-1', unitName: 'kg', provisionedQuantity: 2.5 },
        { stockMovementId: 'movement-unrelated', ingredientId: 'ing-other', unitId: 'u-1', unitName: 'kg', provisionedQuantity: 99 },
      ],
      lines: [
        {
          issueLineId: 'line-1',
          ingredientId: 'ing-1',
          ingredientName: 'Thịt đùi heo',
          currentMrxSupplierGroupLabel: 'NCC Thịt heo bò tươi',
          unitId: 'u-1',
          unitName: 'kg',
          requestedQty: 0.002586,
          issuedQty: 0.002587,
        },
        {
          issueLineId: 'line-2',
          ingredientId: 'ing-2',
          ingredientName: 'Rau cải ngọt',
          unitId: 'u-1',
          unitName: 'kg',
          requestedQty: 8.77503,
          issuedQty: 2,
        },
      ],
    });

    render(
      <ReconciliationIssueDetailModal
        isOpen={true}
        onClose={vi.fn()}
        issueId="issue-test-1"
      />
    );

    expect(await within(screen.getByRole('dialog', { name: 'Chi tiết phiếu xuất kho' })).findByText('ISS-20261019-01')).toBeVisible();
    expect(screen.getAllByRole('columnheader').map((header) => header.textContent)).toEqual(['Mã NL', 'Tên nguyên liệu', 'Nhóm NCC hiện hành', 'ĐVT', 'Nhu cầu khóa', 'Thực xuất']);
    expect(screen.getByText('Thịt đùi heo')).toBeInTheDocument();
    expect(screen.getByRole('cell', { name: 'NCC Thịt heo bò tươi' })).toBeVisible();
    expect(screen.getByText(/Xuất vượt/)).toHaveTextContent('Xuất vượt (+0,000001)');
    expect(screen.getByRole('cell', { name: '0,002586' })).toBeVisible();
    expect(screen.getByRole('cell', { name: '0,002587' })).toBeVisible();
    expect(screen.getByText('Rau cải ngọt')).toBeInTheDocument();
    expect(screen.getByText(/Xuất thiếu/)).toHaveTextContent('Xuất thiếu (6,77503)');
    expect(screen.queryByText(/Tiết kiệm/)).not.toBeInTheDocument();
    expect(screen.queryByText(/Đã tự động bù tồn kho/)).not.toBeInTheDocument();
    expect(screen.queryByLabelText(/Đã tự động bù tồn kho/)).not.toBeInTheDocument();
    expect(screen.queryByText(/\+99 kg/)).not.toBeInTheDocument();
  });
});
