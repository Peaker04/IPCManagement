import { Badge } from '../../components/ui/badge';
import { InlineBanner } from '../../components/ui/inline-banner';
import type { MrxQuantityDiagnosticGroup } from '../../api/mrxApi';
import {
  formatDishOccurrenceWindow,
  normalizeMrxDiagnostics,
  type MrxMissingBomDishCoverage,
} from '../../utils/mrxDiagnostics';

interface MrxMissingBomBannerProps {
  isBlockingPreview: boolean;
  missingBoms: readonly MrxMissingBomDishCoverage[];
  previewDiagnostics?: readonly string[];
  previewDiagnosticGroups?: readonly MrxQuantityDiagnosticGroup[] | null;
  canWriteBom: boolean;
  canTriggerBomAction: boolean;
  onOpenBomImport: () => void;
}

export function MrxMissingBomBanner({
  isBlockingPreview,
  missingBoms,
  previewDiagnostics,
  previewDiagnosticGroups,
  canWriteBom,
  canTriggerBomAction,
  onOpenBomImport,
}: MrxMissingBomBannerProps) {
  const { dishGroups, totalOccurrences, otherIssues } = normalizeMrxDiagnostics({
    missingBoms,
    diagnosticGroups: previewDiagnosticGroups,
    diagnostics: previewDiagnostics,
  });

  if (dishGroups.length === 0 && otherIssues.length === 0) {
    return null;
  }

  const title = isBlockingPreview
    ? 'Chưa thể tạo lô đối soát'
    : 'Thực đơn có món chưa đủ định mức BOM';

  return (
    <InlineBanner
      variant="warning"
      title={title}
      actionLabel={canTriggerBomAction ? 'Bổ sung BOM' : undefined}
      onAction={canTriggerBomAction ? onOpenBomImport : undefined}
    >
      {dishGroups.length > 0 && (
        <div className="space-y-1.5">
          <div className="flex flex-wrap items-center gap-x-2 gap-y-1">
            <Badge variant="warning">{dishGroups.length} món thiếu BOM</Badge>
            <span className="text-amber-950">
              {dishGroups.slice(0, 3).map((dish) => dish.dishName).join(', ')}
              {dishGroups.length > 3 ? ` và ${dishGroups.length - 3} món khác` : ''}
              {totalOccurrences > 0 ? ` (${totalOccurrences} ca phục vụ)` : ''}
            </span>
          </div>
          <details>
            <summary className="cursor-pointer select-none font-medium text-amber-950 underline-offset-2 hover:underline focus-visible:outline-none focus-visible:ring-1 focus-visible:ring-amber-700 rounded-xs">
              Xem danh sách {dishGroups.length} món thiếu định mức
            </summary>
            <ul className="mt-1.5 max-h-40 overflow-y-auto space-y-1 pr-1 text-xs">
              {dishGroups.map((dish) => (
                <li key={dish.key}>
                  <span className="font-medium text-amber-950">{dish.dishName}</span>
                  {' · '}
                  <span>{formatDishOccurrenceWindow(dish.occurrences)}</span>
                </li>
              ))}
            </ul>
          </details>
          {!canWriteBom && <p>Gửi danh sách này cho người có quyền quản lý BOM.</p>}
        </div>
      )}

      {otherIssues.length > 0 && (
        <div className={dishGroups.length > 0 ? 'mt-2 border-t border-amber-200/80 pt-1.5' : undefined}>
          <ul className="space-y-0.5">
            {otherIssues.slice(0, 2).map((issue, idx) => (
              <li key={idx}>{issue}</li>
            ))}
          </ul>
          {otherIssues.length > 2 && (
            <details className="mt-1">
              <summary className="cursor-pointer select-none font-medium text-amber-950 underline-offset-2 hover:underline">
                Xem thêm {otherIssues.length - 2} cảnh báo khác
              </summary>
              <ul className="mt-1 max-h-36 overflow-y-auto space-y-0.5 pr-1">
                {otherIssues.slice(2).map((issue, idx) => (
                  <li key={idx}>{issue}</li>
                ))}
              </ul>
            </details>
          )}
        </div>
      )}
    </InlineBanner>
  );
}
