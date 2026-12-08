import { useId, type FormEvent } from 'react';
import { Plus } from 'lucide-react';
import { Button } from '../ui/button';
import { Input } from '../ui/input';
import { Select } from '../ui/select';
import { SearchableCombobox } from '../ui/searchable-combobox';
import { VietnameseDateInput } from '../ui/vietnamese-date-input';
import { toVietnameseDate } from '../../utils/dates';
import type { IngredientItem, UnitItem } from '../../api/adminApi';
import type { DishBomLine } from '../../api/bomApi';
import { DishBomIngredientCreatePanel } from './DishBomIngredientCreatePanel';
import { buildUnitOptionsForIngredient } from './dishBomTypes';

export interface DishBomLineFormProps {
  mode: 'create' | 'edit';
  selectedPriceTier: number;
  scopeLabel: string;
  hasUsableTier: boolean;
  isSubmitting: boolean;
  reloadNeeded: boolean;
  ingredients: IngredientItem[];
  units: UnitItem[];
  selectedIngredientId: string;
  selectedUnitId: string;
  grossQty: string;
  wasteRatePercent: string;
  note: string;
  editingPersistedLine: DishBomLine | null;
  editingDraftName: string | null;
  effectiveFrom: string;
  dateError: string | null;
  reason: string;
  onIngredientChange: (ingredientId: string) => void;
  onIngredientSearchChange: (value: string) => void;
  onUnitChange: (unitId: string) => void;
  onGrossQtyChange: (value: string) => void;
  onWasteRateChange: (value: string) => void;
  onNoteChange: (value: string) => void;
  onEffectiveFromChange: (value: string) => void;
  onDateErrorChange: (error: string | null) => void;
  onReasonChange: (value: string) => void;
  onSubmit: (event: FormEvent) => void;
  onCancelEdit: () => void;
  ingredientCreatePanel: {
    open: boolean;
    name: string;
    unitId: string;
    referencePrice: string;
    freshDaily: boolean;
    units: UnitItem[];
    unitError: string | null;
    searchError: string | null;
    outcomeUnknown: boolean;
    toggle: () => void;
    retryUnits: () => void;
    retrySearch: () => void;
    checkUnknown: () => void;
    setName: (value: string) => void;
    setUnitId: (value: string) => void;
    setReferencePrice: (value: string) => void;
    setFreshDaily: (value: boolean) => void;
    onSubmit: (event: FormEvent) => void;
  };
}

export function DishBomLineForm({
  mode,
  selectedPriceTier,
  scopeLabel,
  hasUsableTier,
  isSubmitting,
  reloadNeeded,
  ingredients,
  units,
  selectedIngredientId,
  selectedUnitId,
  grossQty,
  wasteRatePercent,
  note,
  editingPersistedLine,
  editingDraftName,
  effectiveFrom,
  dateError,
  reason,
  onIngredientChange,
  onIngredientSearchChange,
  onUnitChange,
  onGrossQtyChange,
  onWasteRateChange,
  onNoteChange,
  onEffectiveFromChange,
  onDateErrorChange,
  onReasonChange,
  onSubmit,
  onCancelEdit,
  ingredientCreatePanel,
}: DishBomLineFormProps) {
  const ingSelectId = useId();
  const unitSelectId = useId();
  const qtyInputId = useId();
  const wasteInputId = useId();
  const noteInputId = useId();

  const selectedIngredient = ingredients.find((item) => item.ingredientId === selectedIngredientId) ?? null;
  const unitOptions = buildUnitOptionsForIngredient(
    units,
    selectedIngredient,
    selectedUnitId || editingPersistedLine?.unitId,
    editingPersistedLine?.unitName
  );
  const isEditing = Boolean(editingPersistedLine || editingDraftName);
  const effectiveUnitId = selectedUnitId || selectedIngredient?.unitId || editingPersistedLine?.unitId || unitOptions[0]?.value || '';

  const submitDisabled =
    !hasUsableTier ||
    isSubmitting ||
    reloadNeeded ||
    !selectedIngredientId ||
    !grossQty.trim() ||
    (Boolean(editingPersistedLine) && (!effectiveFrom || Boolean(dateError) || !reason.trim()));

  const heading = editingPersistedLine
    ? `Chỉnh sửa ${editingPersistedLine.ingredientName}`
    : editingDraftName
      ? `Chỉnh sửa dòng ${editingDraftName}`
      : `Thêm nguyên liệu vào mốc giá ${selectedPriceTier.toLocaleString('vi-VN')} ₫`;

  const submitLabel = isSubmitting
    ? 'Đang lưu…'
    : editingPersistedLine
      ? 'Lưu thay đổi BOM'
      : editingDraftName
        ? 'Cập nhật dòng'
        : mode === 'create'
          ? 'Thêm nguyên liệu'
          : 'Thêm vào BOM';

  return (
    <div className="p-3 bg-slate-50 border border-slate-200 rounded-md space-y-3">
      <div className="flex flex-wrap items-center justify-between gap-2 text-xs">
        <span className="font-semibold text-slate-800 flex items-center gap-1.5">
          <Plus size={14} className="text-slate-600" aria-hidden="true" />
          <span>{heading}</span>
        </span>
        <span className="text-slate-600">
          Áp dụng: <strong className="font-semibold text-slate-900">{scopeLabel}</strong>
        </span>
      </div>

      {!editingPersistedLine && (
        <DishBomIngredientCreatePanel
          state={{
            open: ingredientCreatePanel.open,
            name: ingredientCreatePanel.name,
            unitId: ingredientCreatePanel.unitId,
            referencePrice: ingredientCreatePanel.referencePrice,
            freshDaily: ingredientCreatePanel.freshDaily,
            units: ingredientCreatePanel.units,
            unitError: ingredientCreatePanel.unitError,
            searchError: ingredientCreatePanel.searchError,
            outcomeUnknown: ingredientCreatePanel.outcomeUnknown,
            busy: isSubmitting,
            reloadNeeded,
          }}
          actions={{
            toggle: ingredientCreatePanel.toggle,
            retryUnits: ingredientCreatePanel.retryUnits,
            retrySearch: ingredientCreatePanel.retrySearch,
            checkUnknown: ingredientCreatePanel.checkUnknown,
            setName: ingredientCreatePanel.setName,
            setUnitId: ingredientCreatePanel.setUnitId,
            setReferencePrice: ingredientCreatePanel.setReferencePrice,
            setFreshDaily: ingredientCreatePanel.setFreshDaily,
          }}
          onSubmit={ingredientCreatePanel.onSubmit}
        />
      )}

      <form onSubmit={onSubmit} className="space-y-3">
        <div className="grid grid-cols-12 gap-3 items-end">
          <div className="col-span-12 md:col-span-5">
            {editingPersistedLine ? (
              <p className="block text-xs font-medium text-slate-700 mb-1">Nguyên liệu (giữ nguyên)</p>
            ) : (
              <label htmlFor={ingSelectId} className="block text-xs font-medium text-slate-700 mb-1">
                Nguyên liệu <span className="text-rose-600">*</span>
              </label>
            )}
            {editingPersistedLine ? (
              <p className="text-xs font-medium text-slate-900 bg-white border border-slate-200 rounded px-2.5 h-8 flex items-center truncate">
                {editingPersistedLine.ingredientName} · {editingPersistedLine.ingredientCode}
              </p>
            ) : (
              <SearchableCombobox
                id={ingSelectId}
                aria-label="Chọn nguyên liệu"
                value={selectedIngredientId}
                onChange={onIngredientChange}
                onSearchChange={onIngredientSearchChange}
                options={ingredients.map((ing) => ({
                  value: ing.ingredientId,
                  label: ing.ingredientName,
                  sublabel: ing.ingredientCode,
                  badge: ing.unitName || '—',
                }))}
                placeholder="Gõ tên hoặc mã nguyên liệu..."
                className="h-8"
              />
            )}
          </div>

          <div className="col-span-4 md:col-span-2">
            <label htmlFor={unitSelectId} className="block text-xs font-medium text-slate-700 mb-1">
              Đơn vị
            </label>
            <Select
              id={unitSelectId}
              aria-label="Đơn vị tính"
              value={effectiveUnitId}
              disabled={isSubmitting || reloadNeeded || unitOptions.length === 0}
              onChange={(event) => onUnitChange(event.target.value)}
              options={unitOptions.length > 0 ? unitOptions : [{ value: '', label: '—' }]}
              className="h-8 text-xs font-medium"
            />
          </div>

          <div className="col-span-4 md:col-span-3">
            <label htmlFor={qtyInputId} className="block text-xs font-medium text-slate-700 mb-1">
              Định lượng / suất <span className="text-rose-600">*</span>
            </label>
            <Input
              id={qtyInputId}
              aria-label="Định mức / suất"
              type="number"
              step="0.000001"
              min="0.000001"
              disabled={isSubmitting || reloadNeeded}
              placeholder="0.100"
              value={grossQty}
              onChange={(event) => onGrossQtyChange(event.target.value)}
              className="h-8 text-xs font-mono font-semibold text-right"
              required
            />
          </div>

          <div className="col-span-4 md:col-span-2">
            <label htmlFor={wasteInputId} className="block text-xs font-medium text-slate-700 mb-1">
              Hao hụt (%)
            </label>
            <Input
              id={wasteInputId}
              aria-label="Hao hụt (%)"
              type="number"
              step="0.01"
              min="0"
              max="100"
              disabled={isSubmitting || reloadNeeded}
              placeholder="0"
              value={wasteRatePercent}
              onChange={(event) => onWasteRateChange(event.target.value)}
              className="h-8 text-xs font-mono text-right"
            />
          </div>
        </div>

        <div className="grid grid-cols-12 gap-3 items-end">
          <div className="col-span-12 md:col-span-9">
            <label htmlFor={noteInputId} className="block text-xs font-medium text-slate-700 mb-1">
              Ghi chú
            </label>
            <Input
              id={noteInputId}
              aria-label="Ghi chú BOM"
              type="text"
              maxLength={500}
              disabled={isSubmitting || reloadNeeded}
              placeholder="Cách sơ chế, cắt thái hoặc yêu cầu riêng (tùy chọn)..."
              value={note}
              onChange={(event) => onNoteChange(event.target.value)}
              className="h-8 text-xs"
            />
          </div>

          <div className="col-span-12 md:col-span-3 flex items-center gap-2">
            {isEditing && (
              <Button
                type="button"
                variant="outline"
                size="sm"
                onClick={onCancelEdit}
                disabled={isSubmitting}
                className="h-8 text-xs shrink-0"
              >
                Hủy
              </Button>
            )}
            <Button
              type="submit"
              variant={mode === 'create' ? 'outline' : 'default'}
              size="sm"
              disabled={submitDisabled}
              className={
                mode === 'create'
                  ? 'w-full h-8 text-xs font-semibold'
                  : 'w-full h-8 text-xs font-semibold bg-slate-900 text-white hover:bg-slate-800'
              }
            >
              {submitLabel}
            </Button>
          </div>
        </div>

        {editingPersistedLine && (
          <div className="grid grid-cols-12 gap-3 pt-2 border-t border-slate-200 items-start">
            <div className="col-span-12 md:col-span-5 space-y-1">
              <label htmlFor={`${qtyInputId}-date`} className="block text-xs font-medium text-slate-700">
                Ngày hiệu lực mới <span className="text-rose-600">*</span>
              </label>
              <VietnameseDateInput
                id={`${qtyInputId}-date`}
                aria-label="Ngày hiệu lực BOM"
                value={effectiveFrom}
                onChange={onEffectiveFromChange}
                required
                disabled={isSubmitting}
                isDateAllowed={(date) =>
                  editingPersistedLine.bomStatus !== 'PUBLISHED' || date > editingPersistedLine.effectiveFrom
                }
                validationMessage="Ngày hiệu lực mới phải sau ngày bắt đầu của dòng BOM đã phát hành."
                onValidationChange={onDateErrorChange}
              />
              <p className="text-xs text-slate-600">
                Dòng hiện tại bắt đầu {toVietnameseDate(editingPersistedLine.effectiveFrom)}. Giữ nguyên lịch sử phiên bản.
              </p>
            </div>
            <div className="col-span-12 md:col-span-7 space-y-1">
              <label htmlFor={`${qtyInputId}-reason`} className="block text-xs font-medium text-slate-700">
                Lý do chỉnh sửa <span className="text-rose-600">*</span>
              </label>
              <Input
                id={`${qtyInputId}-reason`}
                aria-label="Lý do chỉnh sửa BOM"
                required
                maxLength={500}
                disabled={isSubmitting}
                value={reason}
                onChange={(event) => onReasonChange(event.target.value)}
                placeholder="Ghi rõ lý do tạo phiên bản BOM mới..."
                className="h-8 text-xs"
              />
            </div>
          </div>
        )}
      </form>
    </div>
  );
}
