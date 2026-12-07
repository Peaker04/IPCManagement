import { useLocation } from 'react-router-dom';
import { WorkbenchSkeleton } from '../components/workbench/WorkbenchSkeleton';
import { resolveWorkbenchSurface } from './workbenchSurfaceRegistry';
import { CANONICAL_ROUTES } from './routeRegistry';
import { WorkspaceFrame } from '../components/workbench/WorkspaceFrame';
import { WorkspaceHeader } from '../components/workbench/WorkspaceHeader';

const FALLBACK_PAGE_TITLES: Record<string, string> = {
  '/warehouse?view=mrx-daily': 'Xuất kho nguyên liệu theo ngày',
  '/warehouse?view=mrx-preparation': 'Chuẩn bị nguyên liệu đa khách hàng',
  '/reconciliation': 'Đối soát nguyên liệu',
  '/reconciliation?view=audit': 'Nhật ký kiểm toán',
  '/admin-data': 'Quản trị dữ liệu & Danh mục',
  '/weekly-menu?view=mrx-batch': 'Chuẩn bị lô đối soát',
  '/weekly-menu?view=mrx-materials': 'Định lượng nguyên liệu',
  '/weekly-menu?view=mrx-plans': 'Kế hoạch theo ca',
  '/chef?view=mrx-cooking': 'Phiếu nấu theo lô',
  '/approvals': 'Duyệt vận hành',
};

export function RouteWorkbenchLoadingFallback() {
  const location = useLocation();
  const surface = resolveWorkbenchSurface(location.pathname, location.search);
  const route = CANONICAL_ROUTES.find(item => item.path === location.pathname);
  const view = new URLSearchParams(location.search).get('view');
  const leaf = route?.leaves?.find(item => new URLSearchParams(item.to.split('?')[1]).get('view') === view);
  const exactKey = view ? `${location.pathname}?view=${view}` : location.pathname;
  const title = FALLBACK_PAGE_TITLES[exactKey] || FALLBACK_PAGE_TITLES[location.pathname] || leaf?.label || route?.title || 'Không gian làm việc';
  return <WorkspaceFrame.Root>
    <WorkspaceHeader title={title} responsive />
    <WorkspaceFrame.Body><WorkbenchSkeleton geometry={surface.geometry} /></WorkspaceFrame.Body>
  </WorkspaceFrame.Root>;
}
