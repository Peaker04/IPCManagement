import { describe, it, expect, beforeEach, vi } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { AuthProvider } from '../store/authContext';
import { useAuth } from '../store/useAuth';
import { serverStateCache } from '../store/serverStateCache';
import { workspaceSessionStore } from '../store/workspaceSessionStore';
import { systemApi } from '../api/systemApi';
import { mapBatchDtoToSummary, type MrxBatch } from '../api/mrxApi';
import { ApiError } from '../api/client';
import { CANONICAL_ROUTES } from '../routes/routeRegistry';
import { isRouteEligible } from '../routes/navigationEligibility';
import { classifyReconciliationScopeError } from '../features/reconciliation/hooks/reconciliationScopeActions';
import { ReconciliationHeaderBranch } from '../features/reconciliation/branches/ReconciliationHeaderBranch';
import { MOCK_RECONCILIATION_BATCH_DTO } from '../test/fixtures';

function AuthModeProbe() {
  const { operationalMode, setOperationalMode } = useAuth();
  return (
    <div>
      <span data-testid="mode-value">{operationalMode}</span>
      <button type="button" onClick={() => void setOperationalMode('MATERIAL_RECONCILIATION', 'Switch mode')}>
        Bật MRX
      </button>
    </div>
  );
}

describe('MRX Phase 2B Contracts', () => {
  beforeEach(() => {
    vi.restoreAllMocks();
    localStorage.clear();
    serverStateCache.clearAll();
    workspaceSessionStore.clearScope();
  });

  it('P0-1: preserves uncached initial mode bootstrap scope and clears stale caches on actual mode transition', async () => {
    localStorage.setItem('ipc_v3_token', 'tok-p01');
    localStorage.setItem('ipc_v3_user', JSON.stringify({
      userId: 'u-admin',
      username: 'admin',
      fullName: 'Quản trị',
      roleCode: 'ADMIN',
      roleName: 'Admin',
      isActive: true,
      isAdminFullAccess: true,
      permissions: ['*'],
    }));

    vi.spyOn(systemApi, 'getOperationalMode').mockResolvedValueOnce({
      mode: 'MATERIAL_RECONCILIATION',
      label: 'Đối soát nguyên liệu',
      version: 2,
      updatedAt: '2026-10-19T00:00:00Z',
      reasonRequired: true,
      capabilities: { navigation: [], pageTabs: {} },
    });

    serverStateCache.set('mrx_recon_warm', { batchId: 'b-initial' });
    workspaceSessionStore.setScope({ batchId: 'b-initial', serviceDate: '2026-10-19', weekStartDate: '2026-10-19' });

    const firstRender = render(
      <AuthProvider>
        <AuthModeProbe />
      </AuthProvider>
    );

    await waitFor(() => expect(screen.getByTestId('mode-value')).toHaveTextContent('MATERIAL_RECONCILIATION'));
    expect(serverStateCache.get('mrx_recon_warm')?.data).toEqual({ batchId: 'b-initial' });
    expect(workspaceSessionStore.getScope().batchId).toBe('b-initial');
    firstRender.unmount();

    localStorage.setItem('ipc_v3_mode', 'DEFAULT');
    vi.spyOn(systemApi, 'getOperationalMode').mockResolvedValueOnce({
      mode: 'DEFAULT',
      label: 'Mặc định',
      version: 2,
      updatedAt: '2026-10-19T00:00:00Z',
      reasonRequired: true,
      capabilities: { navigation: [], pageTabs: {} },
    });
    vi.spyOn(systemApi, 'setOperationalMode').mockResolvedValueOnce({
      mode: 'MATERIAL_RECONCILIATION',
      label: 'Đối soát nguyên liệu',
      version: 3,
      updatedAt: '2026-10-19T00:05:00Z',
      reasonRequired: true,
      capabilities: { navigation: [], pageTabs: {} },
    });

    render(
      <AuthProvider>
        <AuthModeProbe />
      </AuthProvider>
    );

    await waitFor(() => expect(screen.getByTestId('mode-value')).toHaveTextContent('DEFAULT'));
    serverStateCache.set('mrx_recon_stale', { batchId: 'b-old' });
    workspaceSessionStore.setScope({ batchId: 'b-old', serviceDate: '2026-10-19', weekStartDate: '2026-10-19' });

    await userEvent.click(screen.getByRole('button', { name: 'Bật MRX' }));
    await waitFor(() => expect(screen.getByTestId('mode-value')).toHaveTextContent('MATERIAL_RECONCILIATION'));
    expect(serverStateCache.get('mrx_recon_stale')).toBeNull();
    expect(workspaceSessionStore.getScope().batchId).toBe('');
  });

  it('P0-2: hides completion without reconciliation.complete permission and disables it outside MRX when permitted', async () => {
    localStorage.setItem('ipc_v3_mode', 'MATERIAL_RECONCILIATION');
    localStorage.setItem('ipc_v3_token', 'tok-p02');
    localStorage.setItem('ipc_v3_user', JSON.stringify({
      userId: 'u-mgr-no-complete',
      username: 'mgr-view',
      fullName: 'Quản lý xem',
      roleCode: 'MANAGER',
      roleName: 'Quản lý',
      isActive: true,
      isAdminFullAccess: false,
      permissions: ['reconciliation.read'],
    }));
    vi.spyOn(systemApi, 'getOperationalMode').mockResolvedValue({
      mode: 'MATERIAL_RECONCILIATION',
      label: 'Đối soát',
      version: 1,
      updatedAt: '2026-10-19T00:00:00Z',
      reasonRequired: false,
      capabilities: { navigation: [], pageTabs: {} },
    });

    const commonProps = {
      activeReportTab: 'lines' as const,
      customerCode: 'DAV',
      customers: [{ customerId: 'customer-1', customerCode: 'DAV', customerName: 'Draxlmaier' }],
      onSelectCustomer: vi.fn(),
      batchId: 'batch-1',
      batches: [],
      batchCount: 1,
      selectedMonth: '2026-10',
      onSelectMonth: vi.fn(),
      onSelectBatch: vi.fn(),
      onOpenBatchPicker: vi.fn(),
      statusLabels: { IN_PROGRESS: 'Đang đối soát' },
      isRefreshing: false,
      onRefresh: vi.fn(),
      canComplete: true,
      onOpenComplete: vi.fn(),
    };

    const view = render(
      <AuthProvider>
        <MemoryRouter>
          <ReconciliationHeaderBranch {...commonProps} />
        </MemoryRouter>
      </AuthProvider>
    );

    expect(screen.queryByRole('button', { name: 'Chốt đối soát tuần' })).not.toBeInTheDocument();
    view.unmount();

    localStorage.setItem('ipc_v3_mode', 'DEFAULT');
    localStorage.setItem('ipc_v3_user', JSON.stringify({
      userId: 'u-mgr-complete',
      username: 'mgr-complete',
      fullName: 'Quản lý chốt',
      roleCode: 'MANAGER',
      roleName: 'Quản lý',
      isActive: true,
      isAdminFullAccess: false,
      permissions: ['reconciliation.read', 'reconciliation.complete'],
    }));
    vi.spyOn(systemApi, 'getOperationalMode').mockResolvedValue({
      mode: 'DEFAULT',
      label: 'Mặc định',
      version: 1,
      updatedAt: '2026-10-19T00:00:00Z',
      reasonRequired: false,
      capabilities: { navigation: [], pageTabs: {} },
    });

    render(
      <AuthProvider>
        <MemoryRouter>
          <ReconciliationHeaderBranch {...commonProps} />
        </MemoryRouter>
      </AuthProvider>
    );

    const completeBtn = await screen.findByRole('button', { name: 'Chốt đối soát tuần' });
    expect(completeBtn).toBeDisabled();
    expect(screen.getByRole('group', { name: 'Chỉ khả dụng trong chế độ đối soát nguyên liệu.' })).toBeInTheDocument();
  });

  it('P0-3: computes otherDaysNeedsReviewCount for unresolved over-issued daily lines outside active day', () => {
    const baseLine = MOCK_RECONCILIATION_BATCH_DTO.dailyReview!.lines[0];
    const dto: MrxBatch = {
      ...MOCK_RECONCILIATION_BATCH_DTO,
      dailyReview: {
        ...MOCK_RECONCILIATION_BATCH_DTO.dailyReview!,
        lines: [
          { ...baseLine, dailyLineId: 'd-mon', serviceDate: '2026-10-19', issuedRequiredDifference: -2, disposition: undefined },
          { ...baseLine, dailyLineId: 'd-tue', serviceDate: '2026-10-20', issuedRequiredDifference: 1.5, disposition: undefined },
          { ...baseLine, dailyLineId: 'd-wed', serviceDate: '2026-10-21', issuedRequiredDifference: -3, disposition: undefined },
        ],
      },
    };

    const mondaySummary = mapBatchDtoToSummary(dto, '2026-10-19');
    expect(mondaySummary.otherDaysNeedsReviewCount).toBe(1);

    const tuesdaySummary = mapBatchDtoToSummary(dto, '2026-10-20');
    expect(tuesdaySummary.otherDaysNeedsReviewCount).toBe(0);
  });

  it('P0-4 & P1-7: blocks MRX deep-links in DEFAULT mode and enforces strict leaf view matching', () => {
    const adminActor = { roleCode: 'ADMIN', isAdminFullAccess: true, permissions: [] };

    expect(isRouteEligible(CANONICAL_ROUTES, '/warehouse', '?view=mrx-daily', adminActor, 'DEFAULT')).toBe(false);
    expect(isRouteEligible(CANONICAL_ROUTES, '/chef', '?view=mrx-cooking', adminActor, 'DEFAULT')).toBe(false);
    expect(isRouteEligible(CANONICAL_ROUTES, '/weekly-menu', '?view=mrx-batch', adminActor, 'DEFAULT')).toBe(false);

    expect(isRouteEligible(CANONICAL_ROUTES, '/warehouse', '?view=mrx-daily', adminActor, 'MATERIAL_RECONCILIATION')).toBe(true);
    expect(isRouteEligible(CANONICAL_ROUTES, '/warehouse', '?view=mrx-unknown', adminActor, 'MATERIAL_RECONCILIATION')).toBe(false);
    expect(isRouteEligible(CANONICAL_ROUTES, '/warehouse', '?view=stock', adminActor, 'MATERIAL_RECONCILIATION')).toBe(false);
  });

  it('P2-8: classifies HTTP 409 MODE_UNAVAILABLE distinctly from version conflict', () => {
    const modeErr = new ApiError(409, 'Chế độ chưa kích hoạt', undefined, 'MODE_UNAVAILABLE');
    const versionErr = new ApiError(409, 'Phiên bản lô đã thay đổi');

    expect(classifyReconciliationScopeError(modeErr)).toEqual({
      isForbidden: false,
      isModeConflict: true,
      isConflict: false,
      displayedError: null,
    });
    expect(classifyReconciliationScopeError(versionErr)).toEqual({
      isForbidden: false,
      isModeConflict: false,
      isConflict: true,
      displayedError: null,
    });
  });
});
