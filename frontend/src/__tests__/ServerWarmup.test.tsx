import { afterEach, describe, expect, it, vi } from 'vitest';
import { act, fireEvent, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { AuthProvider } from '../store/authContext';
import { LoginPage } from '../features/auth/LoginPage';
import { VietnameseDateInput } from '../components/ui/vietnamese-date-input';
import { authApi } from '../api/authApi';
import { apiClient } from '../api/client';
import {
  getServerWarmupStatus,
  resetServerWarmupForTest,
  startServerWarmup,
} from '../api/serverWarmup';

function renderLogin() {
  return render(
    <AuthProvider>
      <MemoryRouter initialEntries={['/login']}>
        <Routes>
          <Route path="/login" element={<LoginPage />} />
          <Route path="/" element={<div data-testid="home-page">Trang chủ</div>} />
        </Routes>
      </MemoryRouter>
    </AuthProvider>
  );
}

describe('Server warmup, cold-start UX and FloatingPopover', () => {
  afterEach(() => {
    resetServerWarmupForTest();
    vi.useRealTimers();
    vi.restoreAllMocks();
    vi.unstubAllGlobals();
  });

  it('transitions serverWarmup warming -> slow -> ready across a 504 cold-start retry', async () => {
    vi.useFakeTimers();
    const fetchMock = vi
      .fn()
      .mockResolvedValueOnce(new Response('', { status: 504 }))
      .mockResolvedValueOnce(new Response('{"status":"Healthy"}', { status: 200 }));
    vi.stubGlobal('fetch', fetchMock);

    const warmupPromise = startServerWarmup({ slowDelayMs: 2500, retryDelayMs: 3000 });
    expect(getServerWarmupStatus()).toBe('warming');

    await vi.advanceTimersByTimeAsync(2500);
    expect(getServerWarmupStatus()).toBe('slow');

    await vi.advanceTimersByTimeAsync(500);
    await warmupPromise;
    expect(getServerWarmupStatus()).toBe('ready');
    expect(fetchMock).toHaveBeenCalledTimes(2);
    expect(fetchMock).toHaveBeenNthCalledWith(1, '/health/live', {
      method: 'GET',
      cache: 'no-store',
    });
  });

  it('shows professional Vietnamese startup banners on LoginPage without mentioning free tier', async () => {
    localStorage.clear();
    vi.useFakeTimers();
    let resolveHealth!: (response: Response) => void;
    vi.stubGlobal(
      'fetch',
      vi.fn().mockImplementation((input: string) => {
        if (input === '/health/live') {
          return new Promise<Response>((resolve) => { resolveHealth = resolve; });
        }
        return Promise.resolve(new Response('', { status: 401 }));
      })
    );

    const warmupPromise = startServerWarmup({ slowDelayMs: 2500, retryDelayMs: 3000 });
    renderLogin();

    expect(screen.queryByText(/Hệ thống đang khởi động máy chủ/)).not.toBeInTheDocument();
    await act(async () => {
      await vi.advanceTimersByTimeAsync(2500);
    });
    const warmupBanner = screen.getByText(/Hệ thống đang khởi động máy chủ/).closest('[role="status"]');
    expect(warmupBanner).toBeInTheDocument();
    expect(warmupBanner?.textContent).not.toMatch(/miễn phí|render/i);

    await act(async () => {
      resolveHealth(new Response('{"status":"Healthy"}', { status: 200 }));
      await warmupPromise;
    });
    expect(screen.queryByText(/Hệ thống đang khởi động máy chủ/)).not.toBeInTheDocument();

    let rejectLogin!: (error: Error) => void;
    vi.spyOn(authApi, 'login').mockImplementation(
      () => new Promise((_, reject) => { rejectLogin = reject; })
    );

    fireEvent.change(screen.getByLabelText('Tên đăng nhập'), { target: { value: 'admin' } });
    fireEvent.change(screen.getByLabelText('Mật khẩu'), { target: { value: 'secret' } });
    fireEvent.submit(screen.getByRole('button', { name: 'Đăng nhập vào hệ thống' }).closest('form')!);

    await act(async () => {
      await vi.advanceTimersByTimeAsync(3000);
    });
    const slowSubmitBanner = screen.getByText(/Đang thiết lập kết nối máy chủ/).closest('[role="status"]');
    expect(slowSubmitBanner).toBeInTheDocument();
    expect(slowSubmitBanner?.textContent).not.toMatch(/miễn phí|render/i);

    await act(async () => {
      rejectLogin(new Error('Máy chủ đang khởi động lại hoặc hết thời gian chờ phản hồi (HTTP 504). Vui lòng đợi vài giây rồi thử lại.'));
    });
    expect(screen.queryByText(/Đang thiết lập kết nối máy chủ/)).not.toBeInTheDocument();
    expect(screen.getByRole('alert')).toHaveTextContent('HTTP 504');
  });

  it('maps empty-body 504 gateway timeout to Vietnamese copy while preserving backend JSON messages', async () => {
    const fetchMock = vi
      .fn()
      .mockResolvedValueOnce(new Response('<html>504 Gateway Timeout</html>', { status: 504 }))
      .mockResolvedValueOnce(
        new Response(JSON.stringify({ success: false, message: 'Danh sách lô tạm ngừng' }), {
          status: 503,
          headers: { 'Content-Type': 'application/json' },
        })
      );
    vi.stubGlobal('fetch', fetchMock);

    await expect(apiClient('/reconciliation/read')).rejects.toMatchObject({
      status: 504,
      message: 'Máy chủ đang khởi động lại hoặc hết thời gian chờ phản hồi (HTTP 504). Vui lòng đợi vài giây rồi thử lại.',
    });
    await expect(apiClient('/reconciliation/read')).rejects.toMatchObject({
      status: 503,
      message: 'Danh sách lô tạm ngừng',
    });
    expect(fetchMock).toHaveBeenCalledTimes(2);
  });

  it('VietnameseDateInput renders FloatingPopover calendar in document.body portal and restores focus on Escape', async () => {
    const { container } = render(
      <div>
        <button type="button">Ngoài lịch</button>
        <VietnameseDateInput aria-label="Ngày đối soát" value="2026-10-12" onChange={vi.fn()} />
      </div>
    );
    const trigger = screen.getByRole('button', { name: 'Mở lịch chọn ngày' });
    expect(trigger).toHaveAttribute('aria-expanded', 'false');

    await userEvent.click(trigger);
    const dialog = screen.getByRole('dialog', { name: 'Lịch chọn ngày' });
    expect(trigger).toHaveAttribute('aria-expanded', 'true');
    expect(container.contains(dialog)).toBe(false);
    expect(document.body.contains(dialog)).toBe(true);

    fireEvent.keyDown(document, { key: 'Escape' });
    expect(screen.queryByRole('dialog', { name: 'Lịch chọn ngày' })).not.toBeInTheDocument();
    expect(trigger).toHaveAttribute('aria-expanded', 'false');
    expect(trigger).toHaveFocus();

    await userEvent.click(trigger);
    expect(screen.getByRole('dialog', { name: 'Lịch chọn ngày' })).toBeInTheDocument();
    fireEvent.mouseDown(screen.getByRole('button', { name: 'Ngoài lịch' }));
    expect(screen.queryByRole('dialog', { name: 'Lịch chọn ngày' })).not.toBeInTheDocument();
  });
});
