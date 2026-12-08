import React, { useEffect, useState, useSyncExternalStore } from 'react';
import { useLocation, useNavigate } from 'react-router-dom';
import { ChefHat, Eye, EyeOff } from 'lucide-react';
import { useAuth } from '../../store/useAuth';
import { Button } from '../../components/ui/button';
import { Input } from '../../components/ui/input';
import { InlineBanner } from '../../components/ui/inline-banner';
import { getServerWarmupStatus, subscribeServerWarmup } from '../../api/serverWarmup';
import type { OperationalMode, UserInfo } from '../../types';

const SLOW_SUBMIT_NOTICE_MS = 3000;

interface LoginPageProps {
  isReturnDestinationEligible?: (user: UserInfo, mode: OperationalMode, pathname: string, search: string) => boolean;
}

export function LoginPage({ isReturnDestinationEligible }: LoginPageProps) {
  const [username, setUsername] = useState('');
  const [password, setPassword] = useState('');
  const [showPassword, setShowPassword] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [isSubmitting, setIsSubmitting] = useState(false);
  const [isSubmitSlow, setIsSubmitSlow] = useState(false);
  const warmupStatus = useSyncExternalStore(subscribeServerWarmup, getServerWarmupStatus, () => 'idle');
  const { login } = useAuth();
  const navigate = useNavigate();
  const { state } = useLocation();
  const [loginNotice] = useState(() => sessionStorage.getItem('ipc_login_notice'));

  useEffect(() => {
    if (!isSubmitting) return;
    const timer = window.setTimeout(() => {
      setIsSubmitSlow(true);
    }, SLOW_SUBMIT_NOTICE_MS);
    return () => {
      window.clearTimeout(timer);
    };
  }, [isSubmitting]);

  const handleSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    setError(null);
    setIsSubmitSlow(false);
    setIsSubmitting(true);

    try {
      const result = await login(username, password);
      const returnTo = state?.returnTo;
      if (result.operationalMode === 'MATERIAL_RECONCILIATION'
        && typeof returnTo?.pathname === 'string'
        && typeof returnTo.search === 'string'
        && typeof returnTo.hash === 'string'
        && returnTo.pathname !== '/login' && returnTo.pathname !== '/forbidden'
        && isReturnDestinationEligible?.(result.user, result.operationalMode, returnTo.pathname, returnTo.search)) {
        navigate({ pathname: returnTo.pathname, search: returnTo.search, hash: returnTo.hash }, { replace: true });
      } else {
        navigate(result.landingPath);
      }
    } catch (err: unknown) {
      const msg = err instanceof Error ? err.message : 'Tên đăng nhập hoặc mật khẩu không chính xác.';
      setError(msg);
    } finally {
      setIsSubmitting(false);
      setIsSubmitSlow(false);
    }
  };

  return (
    <div className="flex min-h-dvh w-full items-center justify-center bg-slate-100/70 p-4">
      <div className="w-full max-w-md rounded-xl border border-slate-200 bg-white p-7 shadow-sm">
        {/* Header */}
        <div className="mb-6 flex flex-col items-center text-center">
          <div className="mb-2.5 flex h-11 w-11 items-center justify-center rounded-xl bg-slate-900 text-white shadow-2xs">
            <ChefHat size={24} />
          </div>
          <h1 className="text-lg font-bold text-slate-900 tracking-tight">
            IPC MANAGEMENT
          </h1>
          <p className="text-xs text-slate-500 mt-0.5">
            Hệ thống điều hành bếp ăn công nghiệp v3.0
          </p>
        </div>

        {loginNotice && <InlineBanner variant="info" className="mb-4">{loginNotice}</InlineBanner>}
        {isSubmitting && isSubmitSlow ? (
          <InlineBanner variant="info" title="Đang thiết lập kết nối máy chủ" className="mb-4">
            Máy chủ đang khởi động lại, quá trình xác thực có thể mất thêm vài chục giây. Vui lòng giữ nguyên trang và chờ trong giây lát.
          </InlineBanner>
        ) : !error && warmupStatus === 'slow' ? (
          <InlineBanner variant="info" title="Hệ thống đang khởi động máy chủ" className="mb-4">
            Quá trình thiết lập kết nối có thể mất khoảng 30–50 giây. Bạn có thể nhập sẵn thông tin tài khoản, hệ thống sẽ sẵn sàng ngay khi hoàn tất.
          </InlineBanner>
        ) : null}
        {/* Error Feedback */}
        {error && (
          <InlineBanner variant="error" title="Đăng nhập thất bại" className="mb-4">
            {error}
          </InlineBanner>
        )}

        {/* Form */}
        <form onSubmit={handleSubmit} className="space-y-4">
          <div className="space-y-1.5">
            <label
              htmlFor="username"
              className="block text-xs font-semibold text-slate-700"
            >
              Tên đăng nhập
            </label>
            <Input
              id="username"
              autoComplete="username"
              value={username}
              onChange={(e) => setUsername(e.target.value)}
              placeholder="Nhập tên tài khoản"
              required
              autoFocus
              className="h-10 text-sm"
            />
          </div>

          <div className="space-y-1.5">
            <label
              htmlFor="password"
              className="block text-xs font-semibold text-slate-700"
            >
              Mật khẩu
            </label>
            <div className="relative">
              <Input
                id="password"
                type={showPassword ? 'text' : 'password'}
                autoComplete="current-password"
                value={password}
                onChange={(e) => setPassword(e.target.value)}
                placeholder="••••••••"
                required
                className="h-10 pr-10 text-sm"
              />
              <button
                type="button"
                onClick={() => setShowPassword((prev) => !prev)}
                aria-label={showPassword ? 'Ẩn mật khẩu' : 'Hiện mật khẩu'}
                aria-pressed={showPassword}
                title={showPassword ? 'Ẩn mật khẩu' : 'Hiện mật khẩu'}
                className="absolute inset-y-0 right-0 flex w-10 items-center justify-center rounded-r text-slate-500 transition-colors hover:text-slate-800 focus-visible:outline-none focus-visible:ring-1 focus-visible:ring-slate-400 cursor-pointer"
              >
                {showPassword ? <EyeOff size={18} aria-hidden="true" /> : <Eye size={18} aria-hidden="true" />}
              </button>
            </div>
          </div>

          <Button
            type="submit"
            variant="default"
            disabled={isSubmitting}
            className="w-full h-10 font-semibold text-sm shadow-2xs mt-2"
          >
            {isSubmitting ? 'Đang xác thực...' : 'Đăng nhập vào hệ thống'}
          </Button>
        </form>

      </div>
    </div>
  );
}
