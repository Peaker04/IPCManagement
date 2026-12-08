import { useState } from 'react';
import { useNavigate } from 'react-router-dom';
import { ShieldAlert } from 'lucide-react';
import { Button } from '../../components/ui/button';
import { useAuth } from '../../store/useAuth';

export function ForbiddenPage() {
  const navigate = useNavigate();
  const { landingPath, operationalMode, hasRole, logout } = useAuth();
  const [isLoggingOut, setIsLoggingOut] = useState(false);
  const isAdmin = hasRole(['Admin', 'ADMIN', 'Quản trị viên']);
  const canReturnHome = Boolean(landingPath && landingPath !== '/forbidden');

  const handleLogout = async () => {
    if (isLoggingOut) return;
    setIsLoggingOut(true);
    try {
      await logout();
    } catch {
      // AuthProvider clears local session state in finally even if revoke fails.
    } finally {
      setIsLoggingOut(false);
      navigate('/login', { replace: true });
    }
  };

  return (
    <div className="flex h-full w-full flex-col items-center justify-center p-8 text-center bg-white">
      <div className="mb-4 flex flex-col items-center justify-center gap-1.5">
        <div className="flex h-12 w-12 items-center justify-center rounded-full bg-amber-50 text-amber-600 border border-amber-200">
          <ShieldAlert className="size-6 text-amber-600" aria-hidden="true" />
        </div>
        <span className="font-mono text-xs font-bold text-amber-700 bg-amber-100/80 px-2 py-0.5 rounded border border-amber-200/80">
          403
        </span>
      </div>
      <h1 className="text-base font-bold text-slate-900 mb-1">Truy cập bị từ chối</h1>
      <p className="text-xs text-slate-500 max-w-sm mb-6 leading-relaxed">
        Tài khoản của bạn không có đủ thẩm quyền truy cập vào phân hệ này, hoặc phân hệ không thuộc chế độ vận hành hiện tại. Hiện đang ở chế độ: <strong className="text-slate-700">{operationalMode === 'MATERIAL_RECONCILIATION' ? 'Đối soát MRX' : 'Mặc định (DEFAULT)'}</strong>.
      </p>
      <div className="flex flex-wrap items-center justify-center gap-2">
        <Button variant="outline" size="sm" disabled={isLoggingOut} onClick={() => navigate(-1)}>
          Quay lại
        </Button>
        {isAdmin && (
          <Button variant="outline" size="sm" disabled={isLoggingOut} onClick={() => navigate('/settings/advanced?view=mode')}>
            Cấu hình chế độ vận hành
          </Button>
        )}
        {canReturnHome && (
          <Button variant="default" size="sm" disabled={isLoggingOut} onClick={() => navigate(landingPath)}>
            Về bàn điều hành
          </Button>
        )}
        <Button
          variant={canReturnHome ? 'outline' : 'default'}
          size="sm"
          loading={isLoggingOut}
          loadingText="Đang đăng xuất..."
          onClick={() => void handleLogout()}
        >
          Đăng xuất
        </Button>
      </div>
    </div>
  );
}
