import type { ReactNode } from 'react';
import { WorkspaceHeader } from '../../../components/workbench/WorkspaceHeader';
import { Button, RefreshButton } from '../../../components/ui/button';

export interface MrxDeltaHeaderBranchProps {
  onNavigateDaily: () => void;
  isRefreshing: boolean;
  onRefresh: () => void | Promise<void>;
  filters?: ReactNode;
}

export function MrxDeltaHeaderBranch({
  onNavigateDaily,
  isRefreshing,
  onRefresh,
  filters,
}: MrxDeltaHeaderBranchProps) {
  return (
    <WorkspaceHeader
      responsive
      className="mrx-scope-header mrx-source-header"
      title="Lịch sử thay đổi nguồn"
      breadcrumb="Đối soát MRX · Trạm Kho nguyên liệu"
      contextSelectors={filters}
      actions={
        <div className="flex items-center gap-2">
          <RefreshButton loading={isRefreshing} onClick={onRefresh} />
          <Button
            variant="outline"
            size="default"
            onClick={onNavigateDaily}
          >
            Xuất kho ngày
          </Button>
        </div>
      }
    />
  );
}
