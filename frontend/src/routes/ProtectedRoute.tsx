import { useCallback, useEffect, useState } from 'react';
import { Navigate, Outlet, useLocation } from 'react-router-dom';
import { AlertCircle, ChefHat } from 'lucide-react';
import { useAuth } from '../store/useAuth';
import { Button } from '../components/ui/button';
import {
  BootstrapCompletionBar,
  BootstrapLoadingView,
} from '../components/workbench/BootstrapLoadingView';
import {
  BOOTSTRAP_COMPLETE_DURATION_MS,
  markInitialDocumentBootComplete,
} from '../components/workbench/bootstrapTiming';
import { formatDisplayErrorMessage } from '../utils/errorMessages';

export function ProtectedRoute() {
  const {
    isAuthenticated,
    isLoading,
    isOperationalModeReady,
    operationalModeError,
    reloadOperationalMode,
    logout,
  } = useAuth();
  const { pathname, search, hash } = useLocation();
  const [isRetrying, setIsRetrying] = useState(false);
  const [wasBarVisible, setWasBarVisible] = useState(false);
  const [showCompletionBar, setShowCompletionBar] = useState(false);

  const isBootstrapPending = isLoading || (isAuthenticated && !isOperationalModeReady && !operationalModeError);
  const [prevBootstrapPending, setPrevBootstrapPending] = useState(isBootstrapPending);

  if (prevBootstrapPending !== isBootstrapPending) {
    setPrevBootstrapPending(isBootstrapPending);
    if (prevBootstrapPending && !isBootstrapPending) {
      if (isAuthenticated && isOperationalModeReady && wasBarVisible) {
        setShowCompletionBar(true);
      }
      setWasBarVisible(false);
    }
  }

  const handleBootstrapVisible = useCallback(() => {
    setWasBarVisible(true);
  }, []);

  useEffect(() => {
    if ((isAuthenticated && !isLoading && isOperationalModeReady) || operationalModeError) {
      markInitialDocumentBootComplete();
    }
  }, [isAuthenticated, isLoading, isOperationalModeReady, operationalModeError]);

  useEffect(() => {
    if (!showCompletionBar) return;
    const timer = setTimeout(() => setShowCompletionBar(false), BOOTSTRAP_COMPLETE_DURATION_MS);
    return () => clearTimeout(timer);
  }, [showCompletionBar]);

  if (isLoading) {
    return (
      <BootstrapLoadingView
        label="Đang xác thực thông tin…"
        ariaLabel="Đang xác thực thông tin"
        onVisible={handleBootstrapVisible}
      />
    );
  }

  if (!isAuthenticated) {
    return <Navigate to="/login" replace state={{ returnTo: { pathname, search, hash } }} />;
  }

  if (!isOperationalModeReady) {
    if (operationalModeError) {
      return (
        <main className="app-bootstrap p-4 sm:p-6">
          <section
            role="alert"
            aria-labelledby="bootstrap-error-title"
            className="w-full max-w-md rounded-xl border border-slate-200 bg-white p-7 shadow-sm text-left"
          >
            <div className="flex items-center gap-2.5 pb-4 mb-5 border-b border-slate-100">
              <div aria-hidden="true" className="flex h-8 w-8 shrink-0 items-center justify-center rounded-lg bg-slate-900 text-white">
                <ChefHat size={17} strokeWidth={2} />
              </div>
              <span className="text-sm font-semibold text-slate-900 tracking-tight">IPC Management</span>
            </div>

            <div className="flex items-start gap-3.5">
              <div aria-hidden="true" className="flex h-10 w-10 shrink-0 items-center justify-center rounded-lg bg-rose-50 border border-rose-200 text-rose-600">
                <AlertCircle size={20} strokeWidth={2} />
              </div>
              <div className="min-w-0 flex-1">
                <h1 id="bootstrap-error-title" className="text-base font-semibold text-slate-900 leading-snug">
                  Không thể tải không gian làm việc
                </h1>
                <p className="mt-1.5 text-sm text-slate-600 leading-relaxed [overflow-wrap:anywhere]">
                  {formatDisplayErrorMessage(operationalModeError, 'Không thể tải chế độ vận hành.')}
                </p>
              </div>
            </div>

            <div className="mt-6 pt-4 border-t border-slate-100 flex flex-wrap items-center justify-end gap-2">
              <Button
                type="button"
                variant="outline"
                size="sm"
                disabled={isRetrying}
                onClick={() => { void logout().catch(() => undefined); }}
              >
                Đăng xuất
              </Button>
              <Button
                type="button"
                variant="default"
                size="sm"
                loading={isRetrying}
                loadingText="Đang kết nối lại…"
                onClick={() => {
                  setIsRetrying(true);
                  void reloadOperationalMode().catch(() => undefined).finally(() => setIsRetrying(false));
                }}
              >
                Thử lại
              </Button>
            </div>
          </section>
        </main>
      );
    }
    return <BootstrapLoadingView syncWithDocumentBoot onVisible={handleBootstrapVisible} />;
  }

  return (
    <>
      {showCompletionBar && <BootstrapCompletionBar />}
      <Outlet />
    </>
  );
}
