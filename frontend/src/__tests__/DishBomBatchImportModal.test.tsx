import { describe, it, expect, vi, beforeEach } from 'vitest';
import { act, render, screen, fireEvent, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { DishBomBatchImportModal } from '../components/workbench/DishBomBatchImportModal';
import { type BomImportCommitResult, type BomImportPreviewResult } from '../api/bomApi';
import * as transport from '../api/client';

let previewResponder: (endpoint: string) => BomImportPreviewResult | Promise<BomImportPreviewResult>;
let commitResponder: () => BomImportCommitResult | Promise<BomImportCommitResult>;
let failTiersOnce = false;
let failCustomersOnce = false;

describe('DishBomBatchImportModal Component Tests (Rule TA-2 & TA-4)', () => {
  beforeEach(() => {
    vi.restoreAllMocks();
    failTiersOnce = false;
    failCustomersOnce = false;
    previewResponder = () => { throw new Error('Unexpected previewBomImport call'); };
    commitResponder = () => { throw new Error('Unexpected commitBomImport call'); };

    vi.spyOn(transport, 'apiClient').mockImplementation(async (endpoint, options) => {
      if (endpoint === '/Dishes/bom-price-tiers') {
        if (failTiersOnce) { failTiersOnce = false; throw new Error('Không thể tải mốc giá'); }
        return [25000, 30000, 34000];
      }
      if (endpoint === '/coordination/customers') {
        if (failCustomersOnce) { failCustomersOnce = false; throw new Error('Không thể tải khách hàng'); }
        return [{ customerId: 'c-1', customerCode: 'ANV', customerName: 'AMANN' }];
      }
      if (['/Dishes/bom-import/preview', '/Dishes/mrx/bom-import/preview'].includes(endpoint) && options?.method === 'POST') {
        return previewResponder(endpoint);
      }
      if (['/Dishes/bom-import/commit', '/Dishes/mrx/bom-import/commit'].includes(endpoint) && options?.method === 'POST') {
        return commitResponder();
      }
      throw new Error(`Unexpected BOM request ${options?.method ?? 'GET'} ${endpoint}`);
    });
  });

  it('blocks BOM import when supported price tiers cannot be loaded, and retries the metadata request', async () => {
    failTiersOnce = true;
    render(<DishBomBatchImportModal isOpen onClose={vi.fn()} />);
    fireEvent.change(screen.getByLabelText('Chọn file Excel định mức BOM'), { target: { files: [new File(['bom'], 'bom.xlsx')] } });

    expect(await screen.findByText('Không thể tải mốc giá')).toBeVisible();
    expect(screen.queryByRole('radio', { name: /25.000 ₫/ })).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Xem trước' })).toBeDisabled();
    expect(vi.mocked(transport.apiClient).mock.calls.some(([ep]) => ep.includes('/preview'))).toBe(false);
    await userEvent.click(screen.getByRole('button', { name: 'Tải lại mốc giá' }));
    await userEvent.click(await screen.findByRole('radio', { name: /30.000 ₫/ }));
    expect(screen.getByRole('button', { name: 'Xem trước' })).toBeEnabled();
  });

  it('renders 3 canonical price tiers radio buttons and template download button', async () => {
    render(
      <DishBomBatchImportModal
        isOpen={true}
        onClose={vi.fn()}
      />
    );

    expect(screen.getByText('Nhập định mức BOM hàng loạt từ file Excel')).toBeInTheDocument();
    expect(await screen.findByRole('radio', { name: /25.000 ₫/ })).toBeInTheDocument();
    expect(screen.getByRole('radio', { name: /30.000 ₫/ })).toBeInTheDocument();
    expect(screen.getByRole('radio', { name: /34.000 ₫/ })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Tải Excel món thiếu theo phạm vi' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Tải file toàn danh mục theo phạm vi' })).toBeInTheDocument();
  });

  it('explains that a customer recipe replaces the full shared recipe', async () => {
    render(<DishBomBatchImportModal isOpen onClose={vi.fn()} initialCustomerId="c-1" initialPriceTier={25000} />);

    expect(await screen.findByRole('option', { name: /AMANN/ })).toBeInTheDocument();
    expect(screen.getByText('BOM riêng của khách hàng')).toBeVisible();
    expect(screen.getByText(/toàn bộ công thức của khách hàng thay cho công thức dùng chung/)).toBeVisible();
  });

  it('toggles price tiers and previews excel import file', async () => {
    const mockPreview: BomImportPreviewResult = {
      generatedAt: '2026-10-28T12:00:00Z',
      priceTier: 30000,
      bomScope: 'global',
      canCommit: true,
      totalRows: 15,
      validRows: 15,
      errorRows: 0,
      warningRows: 0,
      rows: [
        {
          rowNumber: 2,
          dishCode: 'MON-01',
          dishName: 'Thịt kho tàu',
          ingredientCode: 'NL-THIT',
          ingredientName: 'Thịt heo ba chỉ',
          unitCode: 'KG',
          grossQtyPerServing: 0.000123,
          wasteRatePercent: 5,
          effectiveFrom: '2026-01-01',
          status: 'valid', action: 'create', errors: [], warnings: [],
        },
      ],
      warnings: [],
    };

    let usedDelayedPreview = false;
    let finishPreview!: (value: BomImportPreviewResult) => void;
    previewResponder = () => usedDelayedPreview
      ? new Promise((resolve) => { finishPreview = resolve; })
      : mockPreview;

    render(
      <DishBomBatchImportModal
        isOpen={true}
        onClose={vi.fn()}
      />
    );

    const tier30kBtn = await screen.findByRole('radio', { name: /30.000 ₫/ });
    fireEvent.click(tier30kBtn);
    expect(tier30kBtn).toHaveAttribute('aria-checked', 'true');

    const file = new File(['dummy xlsx content'], 'bom-template.xlsx', {
      type: 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet',
    });
    const fileInput = screen.getByLabelText('Chọn file Excel định mức BOM');
    fireEvent.change(fileInput, { target: { files: [file] } });

    const previewBtn = screen.getByRole('button', { name: 'Xem trước' });
    await waitFor(() => expect(previewBtn).toBeEnabled());
    fireEvent.click(previewBtn);

    await waitFor(() => {
      expect(screen.getByText('Thịt kho tàu')).toBeInTheDocument();
      expect(screen.getByText('Thịt heo ba chỉ')).toBeInTheDocument();
      expect(screen.getByText('0,000123')).toBeInTheDocument();
      expect(screen.getByText('Hợp lệ để nhập')).toBeInTheDocument();
    });

    // A scope change during a read must not promote its delayed result to a new scope.
    fireEvent.click(screen.getByRole('radio', { name: /25.000 ₫/ }));
    usedDelayedPreview = true;
    await userEvent.click(screen.getByRole('button', { name: 'Xem trước' }));
    fireEvent.click(tier30kBtn);
    await act(async () => { finishPreview({ ...mockPreview, priceTier: 25000 }); });
    expect(screen.queryByRole('button', { name: 'Xác nhận nhập BOM hàng loạt' })).not.toBeInTheDocument();
    expect(screen.queryByText('Thịt kho tàu')).not.toBeInTheDocument();
  });

  it('shows customer-load failure and retries without treating it as a successful global catalog', async () => {
    failCustomersOnce = true;
    render(<DishBomBatchImportModal isOpen onClose={vi.fn()} />);
    expect(await screen.findByRole('alert')).toHaveTextContent('Không thể tải khách hàng');
    expect(screen.getByRole('combobox', { name: 'Phạm vi áp dụng BOM' })).toBeDisabled();
    await userEvent.click(screen.getByRole('button', { name: 'Tải lại khách hàng' }));
    expect(await screen.findByRole('option', { name: /AMANN/ })).toBeInTheDocument();
    expect(screen.getByRole('combobox', { name: 'Phạm vi áp dụng BOM' })).toBeEnabled();
  });

  it('counts created and updated BOM rows without counting archives as imports', async () => {
    const mockPreview: BomImportPreviewResult = {
      generatedAt: '2026-10-28T12:00:00Z',
      priceTier: 25000,
      bomScope: 'global',
      canCommit: true,
      totalRows: 3,
      validRows: 3,
      errorRows: 0,
      warningRows: 0,
      rows: [],
      warnings: [],
    };

    const mockCommit: BomImportCommitResult = {
      ...mockPreview,
      createdRows: 2,
      updatedRows: 1,
      archivedRows: 2,
      auditBatchCode: 'BOM-20261029-001',
    };

    previewResponder = () => mockPreview;
    let finishCommit!: (value: BomImportCommitResult) => void;
    commitResponder = () => new Promise((resolve) => { finishCommit = resolve; });

    const onImportSuccess = vi.fn();
    const user = userEvent.setup();

    render(
      <DishBomBatchImportModal
        isOpen={true}
        onClose={vi.fn()}
        onImportSuccess={onImportSuccess}
      />
    );

    const file = new File(['dummy xlsx content'], 'bom-template.xlsx', {
      type: 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet',
    });
    const fileInput = screen.getByLabelText('Chọn file Excel định mức BOM');
    fireEvent.change(fileInput, { target: { files: [file] } });

    const previewBtn = screen.getByRole('button', { name: 'Xem trước' });
    await user.click(previewBtn);

    const commitBtn = await screen.findByRole('button', { name: 'Xác nhận nhập BOM hàng loạt' });
    await user.click(commitBtn);
    expect(screen.getByRole('radio', { name: /30.000 ₫/ })).toBeDisabled();
    expect(screen.getByRole('combobox', { name: 'Phạm vi áp dụng BOM' })).toBeDisabled();
    expect(fileInput).toBeDisabled();
    await user.keyboard('{Escape}');
    expect(screen.getByRole('dialog')).toBeInTheDocument();
    await act(async () => { finishCommit(mockCommit); });

    await waitFor(() => {
      expect(vi.mocked(transport.apiClient).mock.calls.some(([ep]) => ep.includes('/commit'))).toBe(true);
      expect(onImportSuccess).toHaveBeenCalled();
      expect(screen.getByText('Đã nhập thành công 3 dòng BOM (2 tạo mới, 1 cập nhật) cho catalog.')).toBeVisible();
    });
  });

  it('offers Tải mẫu BOM trắng in MRX catalog scope, downloads TemplateType=blank, and previews/commits dish-only rows', async () => {
    const fetcher = vi.fn().mockResolvedValue({
      ok: true,
      blob: async () => new Blob(['xlsx']),
      headers: new Headers(),
      status: 200,
    });
    vi.stubGlobal('fetch', fetcher);
    vi.stubGlobal('URL', Object.assign(class extends URL {}, {
      createObjectURL: () => 'blob:blank-bom',
      revokeObjectURL: () => undefined,
    }));

    const dishOnlyPreview: BomImportPreviewResult = {
      previewFingerprint: 'fp-blank-dishes',
      generatedAt: '2026-12-08T12:00:00Z',
      priceTier: 25000,
      bomScope: 'global',
      canCommit: true,
      totalRows: 1,
      validRows: 1,
      errorRows: 0,
      warningRows: 1,
      rows: [
        {
          rowNumber: 5,
          dishCode: 'DISH-1122334455',
          dishName: 'Dưa cải muối',
          dishType: 'Dưa món',
          ingredientCode: '',
          ingredientName: '',
          unitCode: '',
          grossQtyPerServing: 0,
          wasteRatePercent: 0,
          effectiveFrom: '2026-12-08',
          status: 'warning',
          action: 'create_dish',
          errors: [],
          warnings: ['Món ăn mới sẽ được tạo chưa có BOM (hiển thị tại Món thiếu BOM): DISH-1122334455.'],
        },
      ],
      warnings: [],
    };
    previewResponder = () => dishOnlyPreview;
    commitResponder = () => ({
      ...dishOnlyPreview,
      createdDishes: 1,
      createdRows: 0,
      updatedRows: 0,
      archivedRows: 0,
      auditBatchCode: 'BOM-25000-BLANK',
    });

    try {
      const user = userEvent.setup();
      render(
        <DishBomBatchImportModal
          isOpen={true}
          mrxShared={true}
          initialPriceTier={25000}
          catalogInspectionDate="2026-12-08"
          onClose={vi.fn()}
          onImportSuccess={vi.fn()}
        />
      );

      const blankBtn = await screen.findByRole('button', { name: 'Tải mẫu BOM trắng' });
      await user.click(blankBtn);
      await waitFor(() => expect(fetcher).toHaveBeenCalled());
      const downloadUrl = new URL(String(fetcher.mock.calls[0][0]), 'http://localhost');
      expect(downloadUrl.pathname).toBe('/api/Dishes/mrx/bom-template');
      expect(downloadUrl.searchParams.get('TemplateType')).toBe('blank');

      const file = new File(['blank xlsx'], 'IPC_MauDinhLuong_Chung_25000_Trong.xlsx', {
        type: 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet',
      });
      fireEvent.change(screen.getByLabelText('Chọn file Excel định mức BOM'), { target: { files: [file] } });
      await user.click(screen.getByRole('button', { name: 'Xem trước' }));

      expect(await screen.findByText('Dưa cải muối')).toBeVisible();
      expect(screen.getByText('Chưa khai báo BOM')).toBeVisible();
      expect(screen.getByText('DISH-1122334455 · Dưa món')).toBeVisible();

      await user.click(screen.getByRole('button', { name: 'Xác nhận nhập BOM hàng loạt' }));
      expect(await screen.findByText('Đã tạo thành công 1 món ăn mới (chưa có BOM) vào danh mục.')).toBeVisible();
    } finally {
      vi.unstubAllGlobals();
    }
  });
});
