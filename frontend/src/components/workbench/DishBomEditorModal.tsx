import { useId } from 'react';
import { clsx } from 'clsx';
import { Modal } from '../ui/modal';
import { Button } from '../ui/button';
import { Input } from '../ui/input';
import { Select } from '../ui/select';
import { InlineBanner } from '../ui/inline-banner';
import type { DishItem } from '../../api/adminApi';
import { DISH_TYPE_OPTIONS } from '../../constants/mrxConstants';
import { DishBomLinesTable } from './DishBomLinesTable';
import { DishBomLineForm } from './DishBomLineForm';
import { useDishBomEditorState } from './useDishBomEditorState';
import type { DishBomTarget } from './dishBomTypes';

export interface DishBomEditorModalProps {
  isOpen: boolean;
  onClose: () => void;
  mode?: 'create' | 'edit';
  dish: DishBomTarget | null;
  onSaved?: () => void;
  onCreated?: (dish: DishItem, bomLineCount: number) => void;
  readOnly?: boolean;
  initialPriceTier?: number;
  mrxShared?: boolean;
}

export function DishBomEditorModal({
  isOpen,
  onClose,
  mode = 'edit',
  dish,
  onSaved,
  onCreated,
  readOnly = false,
  initialPriceTier,
  mrxShared = false,
}: DishBomEditorModalProps) {
  const dishNameInputId = useId();
  const dishTypeSelectId = useId();

  const state = useDishBomEditorState({
    isOpen,
    mode,
    dish,
    readOnly,
    initialPriceTier,
    mrxShared,
    onClose,
    onSaved,
    onCreated,
  });

  if (!state.isCreateMode && !dish) return null;

  const modalTitle = state.isCreateMode ? 'Thêm món ăn & định mức BOM' : `Định mức BOM: ${dish!.dishName}`;
  const modalDescription = state.isCreateMode
    ? 'Mã món tự động sinh theo chuẩn hệ thống. Có thể để trống danh sách nguyên liệu nếu chỉ tạo món thiếu BOM.'
    : state.isReadOnly
      ? 'Chi tiết nguyên liệu theo mốc giá · Chỉ xem.'
      : 'Quản lý phân loại món và định lượng BOM theo mốc giá, đơn vị, hao hụt và ghi chú.';

  return (
    <Modal
      isOpen={isOpen}
      isDirty={!state.isReadOnly && state.modalDirty}
      closeDisabled={state.isSubmitting || state.isUpdatingDishType}
      onClose={state.handleClose}
      title={modalTitle}
      description={modalDescription}
      maxWidth="max-w-5xl"
      className={state.isReadOnly ? 'h-[min(40rem,85dvh)]' : 'h-[min(48rem,90dvh)]'}
      bodyClassName="min-h-0"
      footer={(requestClose) => (
        <div className="flex items-center justify-between w-full gap-3">
          <div className="text-xs text-slate-600">
            {state.isCreateMode ? (
              state.draftLines.length === 0 ? (
                <span>Chưa khai báo nguyên liệu · Món sẽ hiển thị ở mục Món thiếu BOM</span>
              ) : (
                <span>
                  Tổng cộng: <strong className="font-mono text-slate-900">{state.draftLines.length}</strong> dòng nguyên liệu sẽ tạo cùng món mới
                </span>
              )
            ) : (
              <span>
                Tổng cộng: <strong className="font-mono text-slate-900">{state.visibleTableRows.length}</strong> nguyên liệu ở tier{' '}
                {state.selectedPriceTier.toLocaleString('vi-VN')} ₫
              </span>
            )}
          </div>
          <div className="flex items-center gap-2">
            <Button variant="outline" size="sm" onClick={requestClose} disabled={state.isSubmitting || state.isUpdatingDishType}>
              {state.isCreateMode ? 'Hủy' : 'Đóng'}
            </Button>
            {state.isCreateMode && (
              <Button
                type="button"
                variant="default"
                size="sm"
                onClick={() => void state.handleCreateDishSubmit()}
                disabled={state.isSubmitting || !state.dishName.trim()}
                className="bg-slate-900 text-white hover:bg-slate-800"
              >
                {state.isSubmitting ? 'Đang tạo…' : 'Tạo món mới'}
              </Button>
            )}
          </div>
        </div>
      )}
    >
      <div className="space-y-4">
        {state.isLoadingTiers && (
          <p role="status" className="sr-only">
            Đang tải mốc giá BOM…
          </p>
        )}
        {state.tierError && (
          <InlineBanner variant="error" actionLabel="Tải lại mốc giá" onAction={() => void state.retryTiers()}>
            {state.tierError.message}
          </InlineBanner>
        )}
        {state.feedback && (
          <InlineBanner variant={state.feedback.type} onClose={() => state.setFeedback(null)}>
            {state.feedback.message}
          </InlineBanner>
        )}
        {state.reloadNeeded && (
          <Button
            variant="outline"
            size="sm"
            disabled={state.isSubmitting}
            onClick={() =>
              void state.reloadLines().then((loaded) => {
                if (loaded) state.clearLineForm(true);
              })
            }
          >
            Tải lại dữ liệu BOM
          </Button>
        )}

        {state.isCreateMode && (
          <div className="grid grid-cols-12 gap-3 p-3 bg-slate-50 border border-slate-200 rounded-md">
            <div className="col-span-12 md:col-span-7 space-y-1">
              <label htmlFor={dishNameInputId} className="block text-xs font-semibold text-slate-700">
                Tên món ăn <span className="text-rose-600">*</span>
              </label>
              <Input
                id={dishNameInputId}
                type="text"
                value={state.dishName}
                onChange={(event) => {
                  state.setDishName(event.target.value);
                  if (state.feedback?.type === 'error') state.setFeedback(null);
                }}
                placeholder="Ví dụ: Cá thu kho tộ"
                maxLength={200}
                disabled={state.isSubmitting}
                autoFocus
                required
                className="h-8 text-xs"
              />
            </div>
            <div className="col-span-12 md:col-span-5 space-y-1">
              <label htmlFor={dishTypeSelectId} className="block text-xs font-semibold text-slate-700">
                Phân loại
              </label>
              <Select
                id={dishTypeSelectId}
                aria-label="Phân loại món ăn"
                value={state.dishType}
                disabled={state.isSubmitting}
                onChange={(event) => void state.handleDishTypeChange(event.target.value)}
                options={[
                  { value: '', label: 'Chưa phân loại' },
                  ...DISH_TYPE_OPTIONS.map((option) => ({ value: option, label: option })),
                ]}
                className="h-8 text-xs font-medium"
              />
            </div>
          </div>
        )}

        <div className="flex flex-wrap items-center justify-between gap-3 p-2.5 bg-slate-50 border border-slate-200 rounded-md text-xs">
          <div className="flex flex-wrap items-center gap-3">
            <div className="flex items-center gap-2">
              <span className="font-semibold text-slate-700">Mốc giá suất ăn chuẩn:</span>
              <div className="flex gap-1 min-h-7" role="radiogroup" aria-label="Mốc giá BOM" aria-busy={state.isLoadingTiers || undefined}>
                {state.tiers.map((tier) => {
                  const isSelected = state.selectedPriceTier === tier;
                  return (
                    <button
                      key={tier}
                      type="button"
                      role="radio"
                      aria-checked={isSelected}
                      disabled={state.isSubmitting || Boolean(state.editingLine) || Boolean(state.editingDraftKey) || state.lineHasInput}
                      onClick={() => state.setSelectedPriceTier(tier)}
                      className={clsx(
                        'px-2.5 py-1 rounded text-xs font-mono transition-colors cursor-pointer',
                        isSelected
                          ? 'bg-slate-900 text-white font-bold shadow-xs'
                          : 'bg-white border border-slate-200 text-slate-700 hover:bg-slate-100'
                      )}
                    >
                      {tier.toLocaleString('vi-VN')} ₫
                    </button>
                  );
                })}
              </div>
            </div>

            {!state.isCreateMode && (
              <div className="flex items-center gap-2 shrink-0">
                <label htmlFor={dishTypeSelectId} className="font-semibold text-slate-700 whitespace-nowrap">
                  Phân loại:
                </label>
                {state.isReadOnly ? (
                  <span className="text-slate-700 font-medium whitespace-nowrap">{state.dishType || 'Chưa phân loại'}</span>
                ) : (
                  <Select
                    id={dishTypeSelectId}
                    aria-label="Phân loại món ăn"
                    value={state.dishType}
                    disabled={state.isSubmitting || state.isUpdatingDishType}
                    onChange={(event) => void state.handleDishTypeChange(event.target.value)}
                    options={[
                      { value: '', label: 'Chưa phân loại' },
                      ...DISH_TYPE_OPTIONS.map((option) => ({ value: option, label: option })),
                    ]}
                    className="h-7 text-xs font-medium w-44"
                  />
                )}
              </div>
            )}
          </div>

          {!state.isReadOnly &&
            (mrxShared ? (
              <p className="text-slate-700">
                <strong>Phạm vi</strong> · Dùng chung
              </p>
            ) : (
              <div className="flex items-center gap-2">
                <span className="font-semibold text-slate-700">Phạm vi áp dụng:</span>
                <Select
                  aria-label="Phạm vi áp dụng BOM"
                  value={state.scopeCustomer}
                  disabled={state.isSubmitting || Boolean(state.editingLine)}
                  onChange={(event) => state.setScopeCustomer(event.target.value)}
                  options={[
                    { value: 'GLOBAL', label: 'Dùng chung toàn hệ thống' },
                    ...state.customers.map((c) => ({ value: c.customerId, label: `Khách: ${c.customerCode} - ${c.customerName}` })),
                  ]}
                  className="h-7 text-xs font-medium w-52"
                />
              </div>
            ))}
        </div>

        <DishBomLinesTable
          mode={state.isCreateMode ? 'create' : 'edit'}
          readOnly={state.isReadOnly}
          mrxShared={mrxShared}
          isLoading={state.isLoading}
          selectedPriceTier={state.selectedPriceTier}
          rows={state.visibleTableRows}
          editingRowKey={state.editingLine?.bomId ?? state.editingDraftKey}
          actionsDisabled={
            state.isSubmitting || state.reloadNeeded || Boolean(state.editingLine) || Boolean(state.editingDraftKey) || state.lineHasInput
          }
          onEditRow={state.handleEditRow}
          onDeleteRow={(rowKey) => void state.handleDeleteRow(rowKey)}
        />

        {!state.isReadOnly && (
          <DishBomLineForm
            mode={state.isCreateMode ? 'create' : 'edit'}
            selectedPriceTier={state.selectedPriceTier}
            scopeLabel={state.scopeLabel}
            hasUsableTier={state.hasUsableTier}
            isSubmitting={state.isSubmitting}
            reloadNeeded={state.reloadNeeded}
            ingredients={state.ingredients}
            units={state.units}
            selectedIngredientId={state.selectedIngredientId}
            selectedUnitId={state.selectedUnitId}
            grossQty={state.grossQty}
            wasteRatePercent={state.wasteRatePercent}
            note={state.note}
            editingPersistedLine={state.editingLine}
            editingDraftName={state.editingDraftLine?.ingredientName ?? null}
            effectiveFrom={state.effectiveFrom}
            dateError={state.dateError}
            reason={state.reason}
            onIngredientChange={state.handleIngredientChange}
            onIngredientSearchChange={state.onIngredientSearchChange}
            onUnitChange={state.setSelectedUnitId}
            onGrossQtyChange={state.setGrossQty}
            onWasteRateChange={state.setWasteRatePercent}
            onNoteChange={state.setNote}
            onEffectiveFromChange={state.setEffectiveFrom}
            onDateErrorChange={state.setDateError}
            onReasonChange={state.setReason}
            onSubmit={state.handleLineSubmit}
            onCancelEdit={() => state.clearLineForm(true)}
            ingredientCreatePanel={{
              open: state.ingredientCreate.open,
              name: state.ingredientCreate.name,
              unitId: state.ingredientCreate.unitId,
              referencePrice: state.ingredientCreate.referencePrice,
              freshDaily: state.ingredientCreate.freshDaily,
              units: state.units,
              unitError: state.ingredientCreate.unitError,
              searchError: state.ingredientSearchError,
              outcomeUnknown: state.ingredientCreate.outcomeUnknown,
              toggle: state.ingredientCreate.toggle,
              retryUnits: state.ingredientCreate.retryUnits,
              retrySearch: state.retrySearch,
              checkUnknown: state.ingredientCreate.checkUnknown,
              setName: state.ingredientCreate.setName,
              setUnitId: state.ingredientCreate.setUnitId,
              setReferencePrice: state.ingredientCreate.setReferencePrice,
              setFreshDaily: state.ingredientCreate.setFreshDaily,
              onSubmit: state.ingredientCreate.onSubmit,
            }}
          />
        )}
      </div>
    </Modal>
  );
}
