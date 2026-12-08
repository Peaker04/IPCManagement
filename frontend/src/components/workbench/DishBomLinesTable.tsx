import { AlertCircle, Trash2, Utensils } from 'lucide-react';
import { Badge } from '../ui/badge';
import { Button } from '../ui/button';
import { IdentifierText } from '../ui/identifier-text';
import { Num } from '../ui/num';
import { WorkbenchSkeleton } from './WorkbenchSkeleton';
import type { DishBomRowItem } from './dishBomTypes';

export interface DishBomLinesTableProps {
  mode: 'create' | 'edit';
  readOnly: boolean;
  mrxShared: boolean;
  isLoading: boolean;
  selectedPriceTier: number;
  rows: DishBomRowItem[];
  editingRowKey: string | null;
  actionsDisabled: boolean;
  onEditRow: (rowKey: string) => void;
  onDeleteRow: (rowKey: string) => void;
}

export function DishBomLinesTable({
  mode,
  readOnly,
  mrxShared,
  isLoading,
  selectedPriceTier,
  rows,
  editingRowKey,
  actionsDisabled,
  onEditRow,
  onDeleteRow,
}: DishBomLinesTableProps) {
  const showScopeColumn = !mrxShared;
  const columnCount = 5 + (showScopeColumn ? 1 : 0) + (readOnly ? 0 : 1);
  const tierText = `${selectedPriceTier.toLocaleString('vi-VN')} ₫`;

  return (
    <div className="border border-slate-200 rounded-md overflow-hidden bg-white">
      <div className="px-3 py-2 bg-slate-50 border-b border-slate-200 flex flex-wrap items-center justify-between gap-2">
        <span className="text-xs font-semibold text-slate-800 flex items-center gap-1.5">
          <Utensils size={14} className="text-slate-500" aria-hidden="true" />
          <span>
            {mode === 'create'
              ? `Nguyên liệu dự kiến ở mốc giá ${tierText} (${rows.length})`
              : `Nguyên liệu trong định mức tier ${tierText} (${rows.length})`}
          </span>
        </span>
        {rows.length === 0 && !isLoading && (
          <span className="text-xs text-amber-700 font-medium flex items-center gap-1">
            <AlertCircle size={13} aria-hidden="true" />
            <span>
              {mode === 'create'
                ? 'Có thể để trống để tạo món thiếu BOM'
                : `Món ăn chưa có BOM ở mốc giá ${tierText}`}
            </span>
          </span>
        )}
      </div>

      {isLoading ? (
        <WorkbenchSkeleton geometry={{ kind: 'table', columns: columnCount, rows: 5 }} />
      ) : rows.length === 0 ? (
        <div className="px-4 py-6 text-center text-xs text-slate-600 bg-slate-50/40 leading-relaxed">
          {readOnly
            ? 'Chưa có nguyên liệu nào ở mốc giá này.'
            : mode === 'create'
              ? 'Chưa thêm nguyên liệu nào cho món mới. Bấm Tạo món mới để tạo món thiếu BOM, hoặc khai báo từng nguyên liệu ở biểu mẫu bên dưới.'
              : 'Chưa có nguyên liệu nào ở mốc giá này. Sử dụng biểu mẫu bên dưới để thêm nguyên liệu vào định mức.'}
        </div>
      ) : (
        <div className="max-h-60 overflow-y-auto">
          <table className="w-full text-left text-xs border-collapse">
            <thead className="bg-slate-100 text-slate-700 sticky top-0 z-10 border-b border-slate-200">
              <tr>
                <th className="py-2 px-3 font-semibold">Nguyên liệu</th>
                <th className="py-2 px-2 font-semibold text-center w-24">ĐVT</th>
                <th className="py-2 px-3 font-semibold text-right w-32">Định lượng / suất</th>
                <th className="py-2 px-3 font-semibold text-right w-24">Hao hụt (%)</th>
                <th className="py-2 px-3 font-semibold w-48">Ghi chú</th>
                {showScopeColumn && <th className="py-2 px-3 font-semibold text-center w-28">Phạm vi</th>}
                {!readOnly && <th className="py-2 px-2 text-center w-32" aria-label="Thao tác" />}
              </tr>
            </thead>
            <tbody className="divide-y divide-slate-100">
              {rows.map((line) => {
                const isEditingThis = editingRowKey === line.rowKey;
                const rowLocked = actionsDisabled || Boolean(line.readOnlyRow);
                return (
                  <tr
                    key={line.rowKey}
                    className={isEditingThis ? 'bg-slate-100/80' : 'hover:bg-slate-50/80'}
                  >
                    <td className="py-2 px-3 align-middle">
                      <div className="font-medium text-slate-900 leading-snug">{line.ingredientName}</div>
                      {line.ingredientCode && (
                        <div className="mt-0.5">
                          <IdentifierText value={line.ingredientCode} />
                        </div>
                      )}
                    </td>
                    <td className="py-2 px-2 text-center font-mono text-slate-700 align-middle">
                      {line.unitName || '—'}
                    </td>
                    <td className="py-2 px-3 text-right font-mono font-semibold text-slate-900 align-middle">
                      <Num value={line.grossQtyPerServing} format="quantity" decimals={6} />
                    </td>
                    <td className="py-2 px-3 text-right font-mono text-slate-700 align-middle">
                      <Num value={line.wasteRatePercent} format="quantity" decimals={2} />
                    </td>
                    <td className="py-2 px-3 text-slate-600 align-middle">
                      {line.note ? (
                        <span className="block max-w-48 truncate" title={line.note}>
                          {line.note}
                        </span>
                      ) : (
                        <span className="text-slate-400">—</span>
                      )}
                    </td>
                    {showScopeColumn && (
                      <td className="py-2 px-3 text-center align-middle">
                        <Badge variant={line.customerId ? 'info' : 'neutral'} size="sm">
                          {line.customerCode ? `Khách: ${line.customerCode}` : 'Dùng chung'}
                        </Badge>
                      </td>
                    )}
                    {!readOnly && (
                      <td className="py-2 px-2 text-center align-middle">
                        <div className="flex items-center justify-center gap-1">
                          <Button
                            type="button"
                            variant="outline"
                            size="sm"
                            aria-label={`Chỉnh sửa ${line.ingredientName}`}
                            disabled={rowLocked}
                            onClick={() => onEditRow(line.rowKey)}
                          >
                            Chỉnh sửa
                          </Button>
                          <button
                            type="button"
                            aria-label={`Xóa ${line.ingredientName} khỏi BOM`}
                            onClick={() => onDeleteRow(line.rowKey)}
                            disabled={rowLocked}
                            className="text-slate-500 hover:text-rose-600 disabled:opacity-40 p-1 rounded transition-colors cursor-pointer"
                          >
                            <Trash2 size={14} aria-hidden="true" />
                          </button>
                        </div>
                      </td>
                    )}
                  </tr>
                );
              })}
            </tbody>
          </table>
        </div>
      )}
    </div>
  );
}
