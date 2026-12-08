import { StrictMode } from 'react';
import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { beforeEach, describe, it, expect, vi } from 'vitest';
import { render, screen, act, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, Route, Routes, useLocation } from 'react-router-dom';
import { LoginPage } from '../features/auth/LoginPage';
import { ForbiddenPage } from '../features/auth/ForbiddenPage';
import { AuthProvider } from '../store/authContext';
import { authApi } from '../api/authApi';
import { systemApi } from '../api/systemApi';
import { weeklyMenuApi } from '../api/weeklyMenuApi';
import { clearAllServerCache } from '../store/serverStateCache';
import { CANONICAL_ROUTES } from '../routes/routeRegistry';
import { isRouteEligible, resolveLandingPath } from '../routes/navigationEligibility';
import { ProtectedRoute } from '../routes/ProtectedRoute';
import { BootstrapLoadingView } from '../components/workbench/BootstrapLoadingView';
import {
  BOOTSTRAP_COMPLETE_DURATION_MS,
  BOOTSTRAP_SHOW_DELAY_MS,
  BOOTSTRAP_SLOW_HINT_DELAY_MS,
} from '../components/workbench/bootstrapTiming';
import { useAuth } from '../store/useAuth';
import { apiClient } from '../api/client';

function ProtectedModeContent() {
  const { operationalMode, token, user, idleWarning } = useAuth();
  return <>{idleWarning && <span role="status">Sắp hết phiên do không hoạt động</span>}<output aria-label="Chế độ đang hiển thị">{operationalMode}</output>
    <output aria-label="Token của phiên">{token}</output><output aria-label="Người dùng của phiên">{user?.fullName}</output>
    <input aria-label="Công việc đang nhập" /></>;
}

function renderProtectedMode(onIdleExpired?: () => void) {
  return render(<AuthProvider onIdleExpired={onIdleExpired}><MemoryRouter><Routes>
    <Route element={<ProtectedRoute />}><Route path="/" element={<ProtectedModeContent />} /></Route>
    <Route path="/login" element={<LoginPage />} />
  </Routes></MemoryRouter></AuthProvider>);
}

function renderWithProviders(ui: React.ReactElement, initialEntry = '/login') {
  return render(
    <StrictMode><AuthProvider resolveLanding={(user, mode) => resolveLandingPath(CANONICAL_ROUTES, user, mode)}>
      <MemoryRouter initialEntries={[initialEntry]}>
        <Routes>
          <Route path="/login" element={ui} />
          <Route path="/forbidden" element={<ForbiddenPage />} />
          <Route path="/" element={<div data-testid="dashboard-target">Bàn điều hành</div>} />
          <Route path="/reconciliation" element={<div data-testid="reconciliation-target">Đối soát nguyên liệu</div>} />
          <Route path="/weekly-menu" element={<div data-testid="mrx-batch-target">Chuẩn bị lô đối soát</div>} />
        </Routes>
      </MemoryRouter>
    </AuthProvider></StrictMode>
  );
}

describe('Auth Feature (FR-AUTH)', () => {
  beforeEach(() => {
    vi.spyOn(systemApi, 'getOperationalMode').mockResolvedValue({
      mode: 'DEFAULT',
      label: 'Mặc định',
      version: 1,
      updatedAt: '2026-10-17T00:00:00Z',
      reasonRequired: false,
      capabilities: { navigation: ['dashboard'], pageTabs: {} },
    });
  });

  it.each([
    ['MRX admin', 'MATERIAL_RECONCILIATION', true, '/warehouse?view=mrx-daily&batchId=lot&date=2026-11-23#issue', '/warehouse?view=mrx-daily&batchId=lot&date=2026-11-23#issue'],
    ['MRX chef', 'MATERIAL_RECONCILIATION', false, '/warehouse?view=mrx-daily&batchId=lot', '/chef?view=mrx-cooking'],
    ['MRX admin with a DEFAULT view', 'MATERIAL_RECONCILIATION', true, '/warehouse?view=issues', '/'],
    ['DEFAULT admin', 'DEFAULT', true, '/warehouse?view=issues', '/'],
  ] as const)('restores only an eligible MRX destination after login (%s)', async (_label, mode, admin, requested, expected) => {
    const fixtureUser = JSON.parse(localStorage.getItem('ipc_v3_user')!);
    localStorage.removeItem('ipc_v3_token');
    localStorage.removeItem('ipc_v3_user');
    vi.mocked(systemApi.getOperationalMode).mockResolvedValue({
      mode, label: 'Chế độ kiểm thử', version: 1, updatedAt: '2026-11-25T00:00:00Z',
      reasonRequired: false, capabilities: { navigation: [], pageTabs: {} },
    });
    vi.spyOn(authApi, 'login').mockResolvedValue({
      accessToken: 'fixture-token', tokenType: 'Bearer', expiresIn: 1800,
      user: { ...fixtureUser, roleCode: admin ? 'ADMIN' : 'CHEF', roleName: admin ? 'Admin' : 'Chef',
        isAdminFullAccess: admin, permissions: admin ? ['*'] : ['reconciliation.kitchen.read'] },
    });
    function Destination() {
      const { pathname, search, hash } = useLocation();
      return <output aria-label="Đích sau đăng nhập">{pathname}{search}{hash}</output>;
    }
    render(<AuthProvider resolveLanding={(user, currentMode) => resolveLandingPath(CANONICAL_ROUTES, user, currentMode)}>
      <MemoryRouter initialEntries={[requested]}><Routes>
        <Route path="/login" element={<LoginPage isReturnDestinationEligible={(user, currentMode, pathname, search) =>
          isRouteEligible(CANONICAL_ROUTES, pathname, search, user, currentMode)} />} />
        <Route element={<ProtectedRoute />}>
          <Route path="/" element={<Destination />} />
          <Route path="/warehouse" element={<Destination />} />
          <Route path="/chef" element={<Destination />} />
        </Route>
      </Routes></MemoryRouter>
    </AuthProvider>);
    await userEvent.type(screen.getByLabelText('Tên đăng nhập'), 'fixture');
    await userEvent.type(screen.getByLabelText('Mật khẩu', { exact: true }), 'fixture');
    await userEvent.click(screen.getByRole('button', { name: 'Đăng nhập vào hệ thống' }));
    expect((await screen.findByLabelText('Đích sau đăng nhập')).textContent).toBe(expected);
  });

  it('refreshes the provider session without unmounting protected work or losing entered values', async () => {
    const user = JSON.parse(localStorage.getItem('ipc_v3_user')!);
    localStorage.setItem('ipc_v3_token', 'provider-old');
    vi.spyOn(systemApi, 'getOperationalMode').mockResolvedValue({ mode: 'DEFAULT', label: 'Mặc định', version: 1, updatedAt: '2026-10-17T00:00:00Z', reasonRequired: false, capabilities: { navigation: ['dashboard'], pageTabs: {} } });
    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = new URL(String(input)).pathname;
      if (path === '/api/auth/refresh') return new Response(JSON.stringify({ success: true, data: {
        accessToken: 'provider-new', tokenType: 'Bearer', expiresIn: 1800, user: { ...user, fullName: 'Tên đã cập nhật' },
      } }), { status: 200, headers: { 'Content-Type': 'application/json' } });
      if (path === '/api/session-check') return new Headers(init?.headers).get('Authorization') === 'Bearer provider-new'
        ? new Response(JSON.stringify({ success: true, data: {} }), { status: 200 }) : new Response('', { status: 401 });
      throw new Error(`Unexpected session request ${path}`);
    });
    renderProtectedMode();
    await screen.findByLabelText('Chế độ đang hiển thị');
    const draft = screen.getByRole('textbox', { name: 'Công việc đang nhập' });
    await userEvent.type(draft, 'Nội dung chưa lưu');
    await act(async () => { await apiClient('/session-check'); });
    expect(screen.getByLabelText('Token của phiên')).toHaveTextContent('provider-new');
    expect(screen.getByLabelText('Người dùng của phiên')).toHaveTextContent('Tên đã cập nhật');
    expect(screen.getByRole('textbox', { name: 'Công việc đang nhập' })).toBe(draft);
    expect(draft).toHaveValue('Nội dung chưa lưu');
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  });

  it('opens SessionExpiredModal in-place when both request and refresh fail with 401 without unmounting protected work', async () => {
    const restoredUser = { ...JSON.parse(localStorage.getItem('ipc_v3_user')!), fullName: 'Tên mới sau xác thực' };
    vi.spyOn(authApi, 'login').mockResolvedValue({ accessToken: 'restored-token', tokenType: 'Bearer', expiresIn: 1800, user: restoredUser });
    localStorage.setItem('ipc_v3_token', 'expired-provider-token');
    vi.spyOn(systemApi, 'getOperationalMode').mockResolvedValue({ mode: 'DEFAULT', label: 'Mặc định', version: 1, updatedAt: '2026-10-17T00:00:00Z', reasonRequired: false, capabilities: { navigation: ['dashboard'], pageTabs: {} } });
    vi.spyOn(globalThis, 'fetch').mockImplementation(async () => new Response('', { status: 401 }));

    const view = renderProtectedMode();
    await screen.findByLabelText('Chế độ đang hiển thị');
    const draft = screen.getByRole('textbox', { name: 'Công việc đang nhập' });
    await userEvent.type(draft, 'Dữ liệu biểu mẫu dở dang');

    await act(async () => {
      await apiClient('/session-check').catch(() => undefined);
    });

    expect(localStorage.getItem('ipc_v3_token')).toBeNull();
    expect(screen.getByRole('dialog', { name: /Phiên làm việc ca đã hết hạn/i })).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: 'Công việc đang nhập' })).toBe(draft);
    expect(draft).toHaveValue('Dữ liệu biểu mẫu dở dang');
    await userEvent.type(screen.getByPlaceholderText('Nhập mật khẩu...'), 'test-password');
    await userEvent.click(screen.getByRole('button', { name: 'Tiếp tục phiên làm việc' }));
    expect(await screen.findByLabelText('Người dùng của phiên')).toHaveTextContent(restoredUser.fullName);
    expect(JSON.parse(localStorage.getItem('ipc_v3_user')!)).toEqual(restoredUser);
    expect(localStorage.getItem('ipc_v3_token')).toBe('restored-token');
    expect(screen.getByRole('textbox', { name: 'Công việc đang nhập' })).toBe(draft);
    view.unmount();
    renderProtectedMode();
    expect(await screen.findByLabelText('Token của phiên')).toHaveTextContent('restored-token');
    expect(screen.getByLabelText('Người dùng của phiên')).toHaveTextContent(restoredUser.fullName);
  });

  it.each(['timer', 'sleep'])('warns at 58 minutes, resets on activity, and expires locally without waiting for revoke (%s)', async wake => {
    vi.useFakeTimers();
    const revoke = vi.spyOn(authApi, 'logout').mockImplementation(() => new Promise(() => {}));
    const redirect = vi.fn(() => { expect(localStorage.getItem('ipc_v3_token')).toBeNull(); });
    if (wake === 'sleep') {
      vi.stubEnv('VITE_IDLE_TIMEOUT_MINUTES', '0');
      vi.stubEnv('VITE_IDLE_WARNING_MINUTES', 'invalid');
    }
    vi.spyOn(globalThis, 'fetch').mockImplementation(async () => new Response(JSON.stringify({ success: true, data: {} })));
    try {
      renderProtectedMode(redirect);
      await act(async () => {});
      await act(async () => { vi.advanceTimersByTime(57 * 60_000); await apiClient('/background-poll'); });
      await act(async () => { vi.advanceTimersByTime(60_000); });
      expect(screen.getByText('Sắp hết phiên do không hoạt động')).toBeVisible();
      act(() => window.dispatchEvent(new Event('pointerdown')));
      expect(screen.queryByText('Sắp hết phiên do không hoạt động')).not.toBeInTheDocument();
      await act(async () => { vi.advanceTimersByTime(58 * 60_000); });
      expect(screen.getByText('Sắp hết phiên do không hoạt động')).toBeVisible();
      await act(async () => {
        if (wake === 'timer') vi.advanceTimersByTime(2 * 60_000);
        else { vi.setSystemTime(Date.now() + 3 * 60_000); window.dispatchEvent(new Event('pointerdown')); }
      });
      expect(localStorage.getItem('ipc_v3_token')).toBeNull();
      expect(localStorage.getItem('ipc_v3_user')).toBeNull();
      expect(screen.getByRole('heading', { name: 'IPC MANAGEMENT' })).toBeVisible();
      expect(screen.getByText('Phiên đã kết thúc do không hoạt động. Vui lòng đăng nhập lại.')).toBeVisible();
      expect(revoke).toHaveBeenCalledOnce();
      expect(redirect).toHaveBeenCalledOnce();
    } finally { vi.useRealTimers(); vi.unstubAllEnvs(); }
  });

  it('blocks a stored DEFAULT route until the authoritative MRX mode arrives', async () => {
    let resolveMode!: (mode: Awaited<ReturnType<typeof systemApi.getOperationalMode>>) => void;
    vi.spyOn(systemApi, 'getOperationalMode').mockImplementation(() => new Promise(resolve => { resolveMode = resolve; }));
    renderProtectedMode();
    expect(screen.queryByLabelText('Chế độ đang hiển thị')).not.toBeInTheDocument();
    expect(screen.getByRole('status')).toHaveTextContent('Đang tải không gian làm việc');
    await act(async () => resolveMode({ mode: 'MATERIAL_RECONCILIATION', label: 'Đối soát MRX', version: 9, updatedAt: '2026-10-20T00:00:00Z', reasonRequired: false, capabilities: { navigation: [], pageTabs: {} } }));
    expect(await screen.findByLabelText('Chế độ đang hiển thị')).toHaveTextContent('MATERIAL_RECONCILIATION');
  });

  it('keeps failed mode bootstrap closed and recovers only after explicit retry', async () => {
    const mode = vi.spyOn(systemApi, 'getOperationalMode')
      .mockRejectedValueOnce(new Error('Không thể xác định chế độ vận hành.'))
      .mockResolvedValueOnce({ mode: 'MATERIAL_RECONCILIATION', label: 'Đối soát MRX', version: 9, updatedAt: '2026-10-20T00:00:00Z', reasonRequired: false, capabilities: { navigation: [], pageTabs: {} } });
    renderProtectedMode();
    expect(await screen.findByRole('alert')).toHaveTextContent('Không thể xác định chế độ vận hành.');
    expect(screen.queryByLabelText('Chế độ đang hiển thị')).not.toBeInTheDocument();
    expect(mode).toHaveBeenCalledTimes(1);
    await userEvent.click(screen.getByRole('button', { name: 'Thử lại' }));
    expect(await screen.findByLabelText('Chế độ đang hiển thị')).toHaveTextContent('MATERIAL_RECONCILIATION');
    expect(mode).toHaveBeenCalledTimes(2);
  });

  it('renders a bounded centered recovery card and localizes raw gateway or fetch errors', async () => {
    vi.spyOn(systemApi, 'getOperationalMode')
      .mockRejectedValueOnce(new Error('Bad Gateway'))
      .mockRejectedValueOnce(new TypeError('Failed to fetch'));
    renderProtectedMode();

    const alert = await screen.findByRole('alert');
    expect(alert.tagName).toBe('SECTION');
    expect(alert).toHaveClass('max-w-md', 'rounded-xl', 'border', 'bg-white');
    expect(screen.getByRole('heading', { name: 'Không thể tải không gian làm việc' })).toBeVisible();
    expect(alert).toHaveTextContent('HTTP 502');
    expect(alert).not.toHaveTextContent(/Bad Gateway/i);

    await userEvent.click(screen.getByRole('button', { name: 'Thử lại' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('Không thể kết nối đến máy chủ');
    expect(screen.getByRole('alert')).not.toHaveTextContent(/Failed to fetch/i);
  });

  it('keeps the bootstrap recovery card mounted during retry and exits cleanly on Đăng xuất', async () => {
    let rejectRetry!: (cause: Error) => void;
    vi.spyOn(systemApi, 'getOperationalMode')
      .mockRejectedValueOnce(new Error('Bad Gateway'))
      .mockImplementationOnce(() => new Promise((_, reject) => { rejectRetry = reject; }));
    vi.spyOn(authApi, 'logout').mockRejectedValueOnce(new Error('502'));

    renderProtectedMode();
    await screen.findByRole('alert');

    await userEvent.click(screen.getByRole('button', { name: 'Thử lại' }));
    expect(screen.getByRole('alert')).toBeVisible();
    expect(screen.getByRole('button', { name: /Đang kết nối lại/ })).toBeDisabled();
    expect(screen.getByRole('button', { name: 'Đăng xuất' })).toBeDisabled();

    await act(async () => { rejectRetry(new Error('Service Unavailable')); });
    expect(screen.getByRole('alert')).toHaveTextContent('HTTP 503');
    expect(screen.getByRole('button', { name: 'Thử lại' })).toBeEnabled();

    await userEvent.click(screen.getByRole('button', { name: 'Đăng xuất' }));
    expect(await screen.findByRole('heading', { name: 'IPC MANAGEMENT' })).toBeVisible();
    expect(localStorage.getItem('ipc_v3_token')).toBeNull();
  });

  it('keeps fast (< 200ms) operational-mode loads flash-free with no visible bar or completion sweep', async () => {
    vi.useFakeTimers();
    try {
      let resolveMode!: (mode: Awaited<ReturnType<typeof systemApi.getOperationalMode>>) => void;
      vi.spyOn(systemApi, 'getOperationalMode').mockImplementation(() => new Promise(resolve => { resolveMode = resolve; }));
      renderProtectedMode();

      const status = screen.getByRole('status', { name: 'Đang tải không gian làm việc' });
      expect(status).toHaveAttribute('data-loading-phase', 'reserved');
      expect(status).toHaveTextContent('Đang tải không gian làm việc…');
      expect(status.querySelector('.app-bootstrap-top-track')).toBeNull();
      expect(status.querySelector('[data-bootstrap-slow-hint]')).toBeNull();

      await act(async () => {
        await vi.advanceTimersByTimeAsync(100);
      });
      expect(status).toHaveAttribute('data-loading-phase', 'reserved');
      expect(status.querySelector('.app-bootstrap-top-track')).toBeNull();

      await act(async () => resolveMode({
        mode: 'MATERIAL_RECONCILIATION',
        label: 'Đối soát MRX',
        version: 9,
        updatedAt: '2026-10-20T00:00:00Z',
        reasonRequired: false,
        capabilities: { navigation: [], pageTabs: {} },
      }));
      expect(screen.getByLabelText('Chế độ đang hiển thị')).toHaveTextContent('MATERIAL_RECONCILIATION');
      expect(document.querySelector('[data-bootstrap-completing]')).toBeNull();
    } finally {
      vi.useRealTimers();
    }
  });

  it('reveals the top progress bar at 200ms, shows a slow hint at 2.5s, and sweeps cleanly on resolve', async () => {
    vi.useFakeTimers();
    try {
      let resolveMode!: (mode: Awaited<ReturnType<typeof systemApi.getOperationalMode>>) => void;
      vi.spyOn(systemApi, 'getOperationalMode').mockImplementation(() => new Promise(resolve => { resolveMode = resolve; }));
      renderProtectedMode();

      const status = screen.getByRole('status', { name: 'Đang tải không gian làm việc' });
      await act(async () => {
        await vi.advanceTimersByTimeAsync(BOOTSTRAP_SHOW_DELAY_MS);
      });
      expect(status).toHaveAttribute('data-loading-phase', 'visible');
      expect(status.querySelector('.app-bootstrap-top-track .app-bootstrap-top-bar')).not.toBeNull();
      expect(status.querySelector('[data-bootstrap-slow-hint]')).toBeNull();

      await act(async () => {
        await vi.advanceTimersByTimeAsync(BOOTSTRAP_SLOW_HINT_DELAY_MS - BOOTSTRAP_SHOW_DELAY_MS);
      });
      expect(status.querySelector('[data-bootstrap-slow-hint]')).toHaveTextContent('Đang kết nối máy chủ…');

      await act(async () => resolveMode({
        mode: 'MATERIAL_RECONCILIATION',
        label: 'Đối soát MRX',
        version: 9,
        updatedAt: '2026-10-20T00:00:00Z',
        reasonRequired: false,
        capabilities: { navigation: [], pageTabs: {} },
      }));

      expect(screen.getByLabelText('Chế độ đang hiển thị')).toHaveTextContent('MATERIAL_RECONCILIATION');
      expect(screen.queryByRole('status', { name: 'Đang tải không gian làm việc' })).toBeNull();
      expect(document.querySelector('[data-bootstrap-completing]')).not.toBeNull();

      await act(async () => {
        await vi.advanceTimersByTimeAsync(BOOTSTRAP_COMPLETE_DURATION_MS);
      });
      expect(document.querySelector('[data-bootstrap-completing]')).toBeNull();
    } finally {
      vi.useRealTimers();
    }
  });

  it('maintains monotonic document-boot elapsed timing across HTML-to-React handoff', async () => {
    vi.useFakeTimers();
    try {
      const { unmount } = render(<BootstrapLoadingView syncWithDocumentBoot elapsedMs={250} />);
      const lateStatus = screen.getByRole('status', { name: 'Đang tải không gian làm việc' });
      expect(lateStatus).toHaveAttribute('data-loading-phase', 'visible');
      const lateTrack = lateStatus.querySelector('.app-bootstrap-top-track');
      expect(lateTrack).not.toBeNull();
      expect(lateTrack).not.toHaveClass('app-bootstrap-top-track--enter');
      unmount();

      render(<BootstrapLoadingView syncWithDocumentBoot elapsedMs={80} />);
      const partialStatus = screen.getByRole('status', { name: 'Đang tải không gian làm việc' });
      expect(partialStatus).toHaveAttribute('data-loading-phase', 'reserved');

      await act(async () => {
        await vi.advanceTimersByTimeAsync(100);
      });
      expect(partialStatus).toHaveAttribute('data-loading-phase', 'reserved');

      await act(async () => {
        await vi.advanceTimersByTimeAsync(20);
      });
      expect(partialStatus).toHaveAttribute('data-loading-phase', 'visible');
      expect(partialStatus.querySelector('.app-bootstrap-top-track')).toHaveClass('app-bootstrap-top-track--enter');
    } finally {
      vi.useRealTimers();
    }
  });

  it('does not prefetch a feature customer catalog for a Chef session', async () => {
    const customers = vi.spyOn(weeklyMenuApi, 'getCustomers').mockResolvedValue([]);
    vi.spyOn(systemApi, 'getOperationalMode').mockResolvedValue({ mode: 'MATERIAL_RECONCILIATION', label: 'Đối soát MRX', version: 9, updatedAt: '2026-10-20T00:00:00Z', reasonRequired: false, capabilities: { navigation: [], pageTabs: {} } });
    clearAllServerCache();
    localStorage.setItem('ipc_v3_token', 'chef-test-token');
    localStorage.setItem('ipc_v3_user', JSON.stringify({ userId: 'chef-1', username: 'chef', fullName: 'Bếp trưởng', roleCode: 'CHEF', roleName: 'Bếp trưởng', isActive: true, isAdminFullAccess: false, permissions: ['reconciliation.kitchen.read'] }));
    // Exercise the real runtime effect rather than the inherited NODE_ENV test bypass.
    vi.stubEnv('NODE_ENV', 'production');
    try {
      await act(async () => { render(<AuthProvider><span>Phiên bếp trưởng</span></AuthProvider>); });
      expect(screen.getByText('Phiên bếp trưởng')).toBeVisible();
      expect(systemApi.getOperationalMode).toHaveBeenCalled();
      expect(customers).not.toHaveBeenCalled();
    } finally { vi.unstubAllEnvs(); }
  });
  it('LoginPage: renders clean flat login form with single primary button (Rule D7)', () => {
    renderWithProviders(<LoginPage />);

    expect(screen.getByRole('heading', { name: 'IPC MANAGEMENT' })).toBeInTheDocument();
    expect(screen.getByLabelText('Tên đăng nhập')).toBeInTheDocument();
    expect(screen.getByLabelText('Mật khẩu')).toBeInTheDocument();

    const submitBtn = screen.getByRole('button', { name: 'Đăng nhập vào hệ thống' });
    expect(submitBtn).toBeInTheDocument();
    expect(submitBtn).toHaveClass('bg-slate-900'); // Single primary
  });

  it('LoginPage: starts empty and exposes no credential shortcuts', () => {
    renderWithProviders(<LoginPage />);

    expect(screen.getByLabelText('Tên đăng nhập')).toHaveValue('');
    expect(screen.getByLabelText('Mật khẩu')).toHaveValue('');
    expect(screen.queryByText(/Tài khoản mẫu|Admin@123456|beptruong|quick login/i)).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Đăng nhập vào hệ thống' })).toBeInTheDocument();
  });

  it('LoginPage: toggles password visibility using Lucide Eye and EyeOff icons', async () => {
    renderWithProviders(<LoginPage />);

    const passwordInput = screen.getByLabelText('Mật khẩu');
    expect(passwordInput).toHaveAttribute('type', 'password');

    const toggleBtn = screen.getByRole('button', { name: 'Hiện mật khẩu' });
    expect(toggleBtn).toHaveAttribute('aria-pressed', 'false');
    expect(toggleBtn.querySelector('svg')).not.toBeNull();

    await userEvent.click(toggleBtn);
    expect(passwordInput).toHaveAttribute('type', 'text');
    expect(screen.getByRole('button', { name: 'Ẩn mật khẩu' })).toHaveAttribute('aria-pressed', 'true');

    await userEvent.click(screen.getByRole('button', { name: 'Ẩn mật khẩu' }));
    expect(passwordInput).toHaveAttribute('type', 'password');
  });

  it('LoginPage: successfully authenticates and redirects to dashboard', async () => {
    vi.spyOn(systemApi, 'getOperationalMode').mockResolvedValue({ mode: 'DEFAULT', label: 'Mặc định', version: 1, updatedAt: '2026-10-17T00:00:00Z', reasonRequired: false, capabilities: { navigation: ['dashboard'], pageTabs: {} } });
    vi.spyOn(authApi, 'login').mockResolvedValueOnce({
      accessToken: 'test-token',
      tokenType: 'Bearer',
      expiresIn: 3600,
      user: {
        userId: 'u-1',
        username: 'admin',
        fullName: 'Quản trị viên',
        roleCode: 'ADMIN',
        roleName: 'Quản trị viên',
        isActive: true,
        isAdminFullAccess: true,
        permissions: ['*'],
      },
    });

    renderWithProviders(<LoginPage />);

    await userEvent.type(screen.getByLabelText('Tên đăng nhập'), 'admin');
    await userEvent.type(screen.getByLabelText('Mật khẩu'), 'password-from-test-only');
    const submitBtn = screen.getByRole('button', { name: 'Đăng nhập vào hệ thống' });
    await userEvent.click(submitBtn);

    expect(await screen.findByTestId('dashboard-target')).toBeInTheDocument();
  });

  it('LoginPage: requests protected mode only after anonymous login, including StrictMode bootstrap', async () => {
    vi.restoreAllMocks();
    localStorage.clear();
    const requests: { path: string; authorization: string | null }[] = [];
    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = new URL(String(input)).pathname;
      const authorization = new Headers(init?.headers).get('Authorization');
      requests.push({ path, authorization });
      if (path === '/api/auth/login') {
        return new Response(JSON.stringify({ success: true, data: {
          accessToken: 'test-token', tokenType: 'Bearer', expiresIn: 3600,
          user: { userId: 'u-1', username: 'admin', fullName: 'Quản trị viên', roleCode: 'ADMIN', roleName: 'Quản trị viên', isActive: true, isAdminFullAccess: true, permissions: ['*'] },
        } }), { status: 200 });
      }
      if (path === '/api/system-operation-mode') {
        return new Response(JSON.stringify({ success: true, data: { mode: 'MATERIAL_RECONCILIATION', label: 'Đối soát MRX', version: 9, updatedAt: '2026-10-20T00:00:00Z', reasonRequired: false, capabilities: { navigation: [], pageTabs: {} } } }), { status: authorization ? 200 : 401 });
      }
      throw new Error(`Unexpected auth endpoint: ${path}`);
    });
    await act(async () => { renderWithProviders(<LoginPage />); });
    expect(requests).toEqual([]);

    await userEvent.type(screen.getByLabelText('Tên đăng nhập'), 'admin');
    await userEvent.type(screen.getByLabelText('Mật khẩu'), 'password-from-test-only');
    await userEvent.click(screen.getByRole('button', { name: 'Đăng nhập vào hệ thống' }));

    expect(await screen.findByTestId('dashboard-target')).toBeInTheDocument();
    expect(requests).toEqual([
      { path: '/api/auth/login', authorization: null },
      { path: '/api/system-operation-mode', authorization: 'Bearer test-token' },
    ]);
    expect(localStorage.getItem('ipc_v3_mode')).toBe('MATERIAL_RECONCILIATION');
  });

  it('LoginPage: sends a Manager in MRX mode to the dashboard', async () => {
    vi.spyOn(systemApi, 'getOperationalMode')
      .mockRejectedValueOnce(new Error('401 before login'))
      .mockResolvedValueOnce({ mode: 'MATERIAL_RECONCILIATION', label: 'Đối soát MRX', version: 9, updatedAt: '2026-10-20T00:00:00Z', reasonRequired: false, capabilities: { navigation: ['reconciliation'], pageTabs: {} } });
    vi.spyOn(authApi, 'login').mockResolvedValueOnce({
      accessToken: 'manager-token', tokenType: 'Bearer', expiresIn: 3600,
      user: { userId: 'manager-1', username: 'quanly', fullName: 'Quản lý', roleCode: 'MANAGER', roleName: 'Quản lý', isActive: true, isAdminFullAccess: false, permissions: ['reconciliation.read', 'reconciliation.disposition', 'reconciliation.complete'] },
    });
    renderWithProviders(<LoginPage />);

    await userEvent.type(screen.getByLabelText('Tên đăng nhập'), 'quanly');
    await userEvent.type(screen.getByLabelText('Mật khẩu'), 'password-from-test-only');
    await userEvent.click(screen.getByRole('button', { name: 'Đăng nhập vào hệ thống' }));

    expect(await screen.findByTestId('dashboard-target')).toBeInTheDocument();
  });

  it('LoginPage: displays clear error feedback when authentication fails', async () => {
    vi.spyOn(authApi, 'login').mockRejectedValueOnce(
      new Error('Tên đăng nhập hoặc mật khẩu không chính xác.')
    );

    renderWithProviders(<LoginPage />);

    const usernameInput = screen.getByLabelText('Tên đăng nhập');
    await userEvent.clear(usernameInput);
    await userEvent.type(usernameInput, 'wrong_user');
    await userEvent.type(screen.getByLabelText('Mật khẩu'), 'invalid-password');

    const submitBtn = screen.getByRole('button', { name: 'Đăng nhập vào hệ thống' });
    await userEvent.click(submitBtn);

    expect(await screen.findByRole('alert')).toHaveTextContent(
      'Tên đăng nhập hoặc mật khẩu không chính xác.'
    );
  });

  it('ForbiddenPage: returns an authenticated Manager to the MRX reconciliation landing', async () => {
    localStorage.setItem('ipc_v3_token', 'manager-token');
    localStorage.setItem('ipc_v3_mode', 'MATERIAL_RECONCILIATION');
    localStorage.setItem('ipc_v3_user', JSON.stringify({
      userId: 'manager-1', username: 'quanly', fullName: 'Quản lý', roleCode: 'MANAGER', roleName: 'Quản lý', isActive: true,
      isAdminFullAccess: false, permissions: ['reconciliation.read', 'reconciliation.disposition', 'reconciliation.complete'],
    }));
    vi.spyOn(systemApi, 'getOperationalMode').mockResolvedValue({ mode: 'MATERIAL_RECONCILIATION', label: 'Đối soát MRX', version: 9, updatedAt: '2026-10-20T00:00:00Z', reasonRequired: false, capabilities: { navigation: ['reconciliation'], pageTabs: {} } });
    renderWithProviders(<ForbiddenPage />, '/forbidden');

    await userEvent.click(screen.getByRole('button', { name: 'Về bàn điều hành' }));

    expect(await screen.findByTestId('dashboard-target')).toBeInTheDocument();
    localStorage.clear();
  });

  it('ForbiddenPage: renders clean 403 screen with navigation buttons', () => {
    renderWithProviders(<ForbiddenPage />, '/forbidden');

    expect(screen.getByText('403')).toBeInTheDocument();
    expect(screen.getByRole('heading', { name: 'Truy cập bị từ chối' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Quay lại' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Về bàn điều hành' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Đăng xuất' })).toBeInTheDocument();
  });

  it('ForbiddenPage: hides Về bàn điều hành and navigates to /login on Đăng xuất when landingPath itself is /forbidden', async () => {
    localStorage.setItem('ipc_v3_token', 'purchasing-token');
    localStorage.setItem('ipc_v3_mode', 'MATERIAL_RECONCILIATION');
    localStorage.setItem('ipc_v3_user', JSON.stringify({
      userId: 'pur-1', username: 'thumua', fullName: 'Thu mua', roleCode: 'PURCHASING', roleName: 'Purchasing', isActive: true,
      isAdminFullAccess: false, permissions: ['purchase.read'],
    }));
    vi.spyOn(systemApi, 'getOperationalMode').mockResolvedValue({
      mode: 'MATERIAL_RECONCILIATION',
      label: 'Đối soát MRX',
      version: 9,
      updatedAt: '2026-10-20T00:00:00Z',
      reasonRequired: false,
      capabilities: { navigation: [], pageTabs: {} },
    });
    vi.spyOn(authApi, 'logout').mockResolvedValue(undefined);
    renderWithProviders(<LoginPage />, '/forbidden');

    expect(screen.queryByRole('button', { name: 'Về bàn điều hành' })).not.toBeInTheDocument();
    const logoutBtn = screen.getByRole('button', { name: 'Đăng xuất' });
    await userEvent.click(logoutBtn);
    await waitFor(() => expect(localStorage.getItem('ipc_v3_user')).toBeNull());
    expect(await screen.findByLabelText(/Tên đăng nhập/i)).toBeInTheDocument();
  });

  it('Route 1: resolves exact MRX landing page for Coordinator, Warehouse, and Chef', () => {
    const coordinator = { roleCode: 'Coordinator', permissions: ['reconciliation.source.read'] };
    const warehouse = { roleCode: 'WarehouseStaff', permissions: ['reconciliation.warehouse.read'] };
    const chef = { roleCode: 'Chef', permissions: ['reconciliation.kitchen.read'] };

    expect(resolveLandingPath(CANONICAL_ROUTES, coordinator, 'MATERIAL_RECONCILIATION')).toBe('/weekly-menu?view=mrx-batch');
    expect(resolveLandingPath(CANONICAL_ROUTES, warehouse, 'MATERIAL_RECONCILIATION')).toBe('/warehouse?view=mrx-daily');
    expect(resolveLandingPath(CANONICAL_ROUTES, chef, 'MATERIAL_RECONCILIATION')).toBe('/chef?view=mrx-cooking');

    const faviconSvg = readFileSync(resolve(process.cwd(), 'public/favicon.svg'), 'utf8');
    expect(faviconSvg).toContain('#0f172a');
    expect(faviconSvg).toContain('M17 21a1 1 0 0 0 1-1v-5.35');
    expect(faviconSvg).toContain('M6 17h12');
    expect(faviconSvg).not.toContain('#863bff');
  });
});
