import { Suspense, lazy } from 'react';
import { useAuth } from '../../store/useAuth';
import { useUrlWorkbenchState } from '../../hooks/useUrlWorkbenchState';
import { WorkspaceHeader } from '../../components/workbench/WorkspaceHeader';
import { WorkspaceFrame } from '../../components/workbench/WorkspaceFrame';
import { WorkbenchSkeleton } from '../../components/workbench/WorkbenchSkeleton';
import { AdminCatalogBranch } from './branches/AdminCatalogBranch';

const AdminBomBranch = lazy(() =>
  import('./branches/AdminBomBranch').then((m) => ({ default: m.AdminBomBranch }))
);
const AdminCustomersBranch = lazy(() =>
  import('./branches/AdminCustomersBranch').then((m) => ({ default: m.AdminCustomersBranch }))
);

export function AdminDataPage() {
  const { view } = useUrlWorkbenchState({ defaultView: 'ingredients' });
  const { user, operationalMode } = useAuth();

  if (view === 'bom') {
    return (
      <Suspense fallback={<WorkbenchSkeleton geometry={{ kind: 'table', rows: 8, columns: 6, toolbar: true }} />}>
        <AdminBomBranch />
      </Suspense>
    );
  }

  if (view === 'customers') {
    return (
      <WorkspaceFrame.Root className="select-text">
        <WorkspaceHeader
          title="Quản trị dữ liệu & Danh mục"
          breadcrumb="Hệ thống · Quản trị dữ liệu · Khách hàng & Hợp đồng"
        />
        <Suspense fallback={<WorkbenchSkeleton geometry={{ kind: 'table', rows: 8, columns: 5 }} />}>
          <AdminCustomersBranch />
        </Suspense>
      </WorkspaceFrame.Root>
    );
  }

  return <AdminCatalogBranch key={JSON.stringify([user?.userId, user?.roleCode, operationalMode])} activeView={view === 'dishes' ? 'dishes' : 'ingredients'} />;
}
