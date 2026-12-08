import { useEffect, useMemo, useRef, useState, type FormEvent } from 'react';
import { bomApi, type DishBomLine, type UpdateBomLinePayload } from '../../api/bomApi';
import { adminApi, type DishItem, type IngredientItem, type UnitItem } from '../../api/adminApi';
import { weeklyMenuApi } from '../../api/weeklyMenuApi';
import type { CustomerOption } from '../../types';
import { useSupportedPriceTiers } from '../../hooks/useSupportedPriceTiers';
import { ApiError } from '../../api/client';
import { useDebouncedValue } from '../../hooks/useDebouncedValue';
import { useDishBomIngredientCreate } from './useDishBomIngredientCreate';
import {
  buildCreateBomLinePayload,
  parseWasteRate,
  type DishBomDraftLine,
  type DishBomRowItem,
  type DishBomTarget,
} from './dishBomTypes';

export interface UseDishBomEditorStateParams {
  isOpen: boolean;
  mode: 'create' | 'edit';
  dish: DishBomTarget | null;
  readOnly: boolean;
  initialPriceTier?: number;
  mrxShared: boolean;
  onClose: () => void;
  onSaved?: () => void;
  onCreated?: (dish: DishItem, bomLineCount: number) => void;
}

export function useDishBomEditorState({
  isOpen,
  mode,
  dish,
  readOnly,
  initialPriceTier,
  mrxShared,
  onClose,
  onSaved,
  onCreated,
}: UseDishBomEditorStateParams) {
  const isCreateMode = mode === 'create';
  const isReadOnly = !isCreateMode && readOnly;

  const [dishName, setDishName] = useState(dish?.dishName ?? '');
  const [dishType, setDishType] = useState(dish?.dishType ?? '');
  const [isUpdatingDishType, setIsUpdatingDishType] = useState(false);

  const [bomLines, setBomLines] = useState<DishBomLine[]>([]);
  const [draftLines, setDraftLines] = useState<DishBomDraftLine[]>([]);
  const [editingDraftKey, setEditingDraftKey] = useState<string | null>(null);

  const [ingredients, setIngredients] = useState<IngredientItem[]>([]);
  const [ingredientSearch, setIngredientSearch] = useState('');
  const [ingredientSearchError, setIngredientSearchError] = useState<string | null>(null);
  const [searchRetry, setSearchRetry] = useState(0);
  const hasSearched = useRef(false);
  const ingredientSearchRef = useRef('');
  const debouncedIngredientSearch = useDebouncedValue(ingredientSearch, 250);

  const [units, setUnits] = useState<UnitItem[]>([]);
  const [customers, setCustomers] = useState<CustomerOption[]>([]);
  const [isLoading, setIsLoading] = useState(!isCreateMode);
  const [isSubmitting, setIsSubmitting] = useState(false);
  const [feedback, setFeedback] = useState<{ type: 'success' | 'error'; message: string } | null>(null);

  const { tiers, isLoading: isLoadingTiers, error: tierError, retry: retryTiers } = useSupportedPriceTiers(
    isOpen && (isCreateMode || Boolean(dish))
  );
  const [chosenPriceTier, setSelectedPriceTier] = useState<number | null>(initialPriceTier ?? null);
  const selectedPriceTier = chosenPriceTier ?? tiers[0] ?? 0;
  const hasUsableTier = !isLoadingTiers && !tierError && tiers.includes(selectedPriceTier);
  const [scopeCustomer, setScopeCustomer] = useState<string>('GLOBAL');

  const [selectedIngredientId, setSelectedIngredientId] = useState('');
  const [selectedUnitId, setSelectedUnitId] = useState('');
  const [grossQty, setGrossQty] = useState('');
  const [wasteRatePercent, setWasteRatePercent] = useState('');
  const [note, setNote] = useState('');
  const [editingLine, setEditingLine] = useState<DishBomLine | null>(null);
  const [effectiveFrom, setEffectiveFrom] = useState('');
  const [dateError, setDateError] = useState<string | null>(null);
  const [reason, setReason] = useState('');
  const [reloadNeeded, setReloadNeeded] = useState(false);
  const pending = useRef(false);

  const ingredientCreate = useDishBomIngredientCreate({
    isReadOnly,
    reloadNeeded,
    pendingRef: pending,
    units,
    setUnits,
    setIngredients,
    setSelectedIngredientId,
    setSelectedUnitId,
    setIsSubmitting,
    setFeedback,
  });

  const editingDraftLine = useMemo(
    () => (editingDraftKey ? draftLines.find((line) => line.rowKey === editingDraftKey) ?? null : null),
    [draftLines, editingDraftKey]
  );

  const lineHasInput = Boolean(grossQty.trim() || wasteRatePercent.trim() || note.trim());
  const editDirty = Boolean(
    editingLine &&
      (grossQty !== String(editingLine.grossQtyPerServing) ||
        (selectedUnitId && selectedUnitId !== editingLine.unitId) ||
        (wasteRatePercent !== '' && Number(wasteRatePercent) !== editingLine.wasteRatePercent) ||
        note.trim() !== (editingLine.note ?? '').trim() ||
        effectiveFrom ||
        reason)
  );
  const lineFormDirty = (editingLine ? editDirty : lineHasInput) || ingredientCreate.isDirty;
  const modalDirty = isCreateMode
    ? Boolean(dishName.trim() || dishType || draftLines.length > 0 || lineFormDirty)
    : lineFormDirty;

  const clearLineForm = (keepSelectedIngredient = true) => {
    setEditingLine(null);
    setEditingDraftKey(null);
    setGrossQty('');
    setWasteRatePercent('');
    setNote('');
    setEffectiveFrom('');
    setDateError(null);
    setReason('');
    if (!keepSelectedIngredient) {
      setSelectedIngredientId('');
      setSelectedUnitId('');
    } else {
      const currentIng = ingredients.find((item) => item.ingredientId === selectedIngredientId);
      if (currentIng) setSelectedUnitId(currentIng.unitId);
    }
  };

  const handleIngredientChange = (nextIngredientId: string) => {
    setSelectedIngredientId(nextIngredientId);
    const matched = ingredients.find((item) => item.ingredientId === nextIngredientId);
    setSelectedUnitId(matched?.unitId ?? '');
  };

  const reloadLines = async () => {
    if (!dish) return false;
    try {
      const lines = await bomApi.getDishBomLines(dish.dishId);
      setBomLines(lines);
      setReloadNeeded(false);
      if (reloadNeeded) {
        setFeedback({ type: 'success', message: 'Đã tải lại định mức BOM. Kiểm tra dữ liệu trước khi thực hiện thay đổi khác.' });
      }
      return true;
    } catch {
      setReloadNeeded(true);
      setFeedback({ type: 'error', message: 'Chưa tải lại được định mức BOM. Hãy thử tải lại, không gửi lại thay đổi.' });
      return false;
    }
  };

  const loadEditData = async (dishId: string) => {
    setIsLoading(true);
    setFeedback(null);
    try {
      const [lines, ingResult, custList, unitList] = await Promise.all([
        bomApi.getDishBomLines(dishId),
        isReadOnly ? Promise.resolve({ items: [] as IngredientItem[] }) : adminApi.getIngredients({ pageSize: 200 }).catch(() => ({ items: [] })),
        isReadOnly || mrxShared ? Promise.resolve([] as CustomerOption[]) : weeklyMenuApi.getCustomers().catch(() => []),
        isReadOnly ? Promise.resolve([] as UnitItem[]) : adminApi.getUnits().catch(() => []),
      ]);
      setBomLines(lines || []);
      const ingItems = ingResult?.items || [];
      setIngredients((current) => {
        const selected = current.find((item) => item.ingredientId === selectedIngredientId);
        return selected && !ingItems.some((item) => item.ingredientId === selected.ingredientId)
          ? [...ingItems, selected]
          : ingItems;
      });
      setCustomers(custList || []);
      if (unitList.length > 0) setUnits(unitList);
      if (ingItems.length > 0 && !selectedIngredientId) {
        setSelectedIngredientId(ingItems[0].ingredientId);
        setSelectedUnitId(ingItems[0].unitId);
      }
    } catch (err: unknown) {
      setFeedback({ type: 'error', message: err instanceof Error ? err.message : 'Không thể tải định mức BOM của món ăn.' });
    } finally {
      setIsLoading(false);
    }
  };

  const activeDishId = dish?.dishId;
  useEffect(() => {
    if (!isOpen) return;
    if (!isCreateMode && !activeDishId) return;
    let ignore = false;
    Promise.all([
      isCreateMode ? Promise.resolve([] as DishBomLine[]) : bomApi.getDishBomLines(activeDishId!),
      isReadOnly ? Promise.resolve({ items: [] as IngredientItem[] }) : adminApi.getIngredients({ pageSize: 200 }).catch(() => ({ items: [] })),
      isReadOnly || mrxShared ? Promise.resolve([] as CustomerOption[]) : weeklyMenuApi.getCustomers().catch(() => []),
      isReadOnly ? Promise.resolve([] as UnitItem[]) : adminApi.getUnits().catch(() => []),
    ])
      .then(([lines, ingResult, custList, unitList]) => {
        if (ignore) return;
        setBomLines(lines || []);
        const ingItems = ingResult?.items || [];
        if (!ingredientSearchRef.current.trim()) setIngredients(ingItems);
        setCustomers(custList || []);
        if (unitList.length > 0) setUnits(unitList);
        if (ingItems.length > 0) {
          setSelectedIngredientId((current) => {
            if (current) return current;
            setSelectedUnitId(ingItems[0].unitId);
            return ingItems[0].ingredientId;
          });
        }
      })
      .catch((cause: unknown) => {
        if (!ignore) {
          setFeedback({ type: 'error', message: cause instanceof Error ? cause.message : 'Không thể tải định mức BOM của món ăn.' });
        }
      })
      .finally(() => {
        if (!ignore) setIsLoading(false);
      });
    return () => {
      ignore = true;
    };
  }, [activeDishId, isCreateMode, isOpen, isReadOnly, mrxShared]);

  useEffect(() => {
    if (!isOpen || isReadOnly || (!debouncedIngredientSearch.trim() && !hasSearched.current)) return;
    let ignore = false;
    setIngredientSearchError(null);
    adminApi
      .getIngredients({ searchKeyword: debouncedIngredientSearch.trim() || undefined, pageSize: 100 })
      .then((result) => {
        if (ignore) return;
        setIngredients((current) => {
          const selected = current.find((item) => item.ingredientId === selectedIngredientId);
          return selected && !result.items.some((item) => item.ingredientId === selected.ingredientId)
            ? [...result.items, selected]
            : result.items;
        });
      })
      .catch((cause) => {
        if (!ignore) setIngredientSearchError(cause instanceof Error ? cause.message : 'Không tìm được nguyên liệu.');
      });
    return () => {
      ignore = true;
    };
  }, [debouncedIngredientSearch, isOpen, isReadOnly, searchRetry, selectedIngredientId]);

  const handleDishTypeChange = async (nextDishType: string) => {
    if (isCreateMode) {
      setDishType(nextDishType);
      return;
    }
    if (!dish || isReadOnly || isUpdatingDishType || isSubmitting) return;
    const previous = dishType;
    setDishType(nextDishType);
    setIsUpdatingDishType(true);
    setFeedback(null);
    try {
      await adminApi.updateDish(dish.dishId, { dishType: nextDishType });
      setFeedback({ type: 'success', message: 'Đã cập nhật phân loại món ăn.' });
      onSaved?.();
    } catch (cause) {
      setDishType(previous);
      setFeedback({ type: 'error', message: cause instanceof Error ? cause.message : 'Không thể cập nhật phân loại món ăn.' });
    } finally {
      setIsUpdatingDishType(false);
    }
  };

  const validateAndBuildDraftLine = (): { line: DishBomDraftLine | null; error?: string } => {
    if (!hasUsableTier) return { line: null, error: 'Vui lòng chọn mốc giá BOM hợp lệ.' };
    if (!selectedIngredientId) return { line: null, error: 'Vui lòng chọn nguyên liệu.' };
    const qty = Number(grossQty);
    if (!grossQty.trim() || !Number.isFinite(qty) || qty < 0.000001) {
      return { line: null, error: 'Vui lòng nhập định mức / suất lớn hơn 0.' };
    }
    const waste = parseWasteRate(wasteRatePercent);
    if (!waste.valid) return { line: null, error: 'Hao hụt (%) phải nằm trong khoảng 0 đến 100.' };
    const selectedIng = ingredients.find((item) => item.ingredientId === selectedIngredientId);
    if (!selectedIng) return { line: null, error: 'Không tìm thấy nguyên liệu đã chọn trong danh mục.' };

    const resolvedUnitId = selectedUnitId || selectedIng.unitId;
    const matchedUnit = units.find((unit) => unit.unitId === resolvedUnitId);
    const resolvedUnitName = matchedUnit?.unitName || selectedIng.unitName || '—';
    const isCustomerSpecific = !mrxShared && scopeCustomer !== 'GLOBAL';
    const customer = isCustomerSpecific ? customers.find((c) => c.customerId === scopeCustomer) : undefined;
    const dedupeKey = `${selectedIng.ingredientId}|${resolvedUnitId}|${selectedPriceTier}|${isCustomerSpecific ? scopeCustomer : 'GLOBAL'}`;

    const duplicate = draftLines.some(
      (item) =>
        item.rowKey !== editingDraftKey &&
        `${item.ingredientId}|${item.unitId}|${item.priceTierAmount}|${item.customerId ?? 'GLOBAL'}` === dedupeKey
    );
    if (duplicate) {
      return { line: null, error: 'Nguyên liệu và đơn vị này đã có trong danh sách định mức cho cùng mốc giá/phạm vi.' };
    }

    return {
      line: {
        rowKey: editingDraftKey ?? `draft:${dedupeKey}:${Date.now()}`,
        ingredientId: selectedIng.ingredientId,
        ingredientCode: selectedIng.ingredientCode,
        ingredientName: selectedIng.ingredientName,
        unitId: resolvedUnitId,
        unitName: resolvedUnitName,
        priceTierAmount: selectedPriceTier,
        customerId: isCustomerSpecific ? scopeCustomer : null,
        customerCode: customer?.customerCode ?? null,
        bomScope: isCustomerSpecific ? 'customer' : 'global',
        grossQtyPerServing: qty,
        wasteRatePercent: waste.numeric,
        note: note.trim() || null,
      },
    };
  };

  const handleLineSubmit = async (event: FormEvent) => {
    event.preventDefault();
    if (isReadOnly || pending.current || reloadNeeded) return;
    if (isCreateMode) {
      const { line, error: lineError } = validateAndBuildDraftLine();
      if (!line) {
        setFeedback({ type: 'error', message: lineError || 'Thông tin dòng nguyên liệu chưa hợp lệ.' });
        return;
      }
      setDraftLines((current) =>
        editingDraftKey ? current.map((item) => (item.rowKey === editingDraftKey ? line : item)) : [...current, line]
      );
      clearLineForm(true);
      setFeedback({
        type: 'success',
        message: editingDraftKey
          ? `Đã cập nhật dòng nguyên liệu "${line.ingredientName}".`
          : `Đã thêm "${line.ingredientName}" vào danh sách định mức dự kiến.`,
      });
      return;
    }

    if (!hasUsableTier || !dish?.dishId || !selectedIngredientId || !grossQty) return;
    const qty = Number(grossQty);
    if (!Number.isFinite(qty) || qty < 0.000001) {
      setFeedback({ type: 'error', message: 'Vui lòng nhập định mức / suất lớn hơn 0.' });
      return;
    }
    const waste = parseWasteRate(wasteRatePercent);
    if (!waste.valid) {
      setFeedback({ type: 'error', message: 'Hao hụt (%) phải nằm trong khoảng 0 đến 100.' });
      return;
    }
    if (
      editingLine &&
      (!effectiveFrom || dateError || !reason.trim() || (editingLine.bomStatus === 'PUBLISHED' && effectiveFrom <= editingLine.effectiveFrom))
    ) {
      setFeedback({ type: 'error', message: 'Nhập lý do và ngày hiệu lực mới sau ngày bắt đầu của dòng BOM đã phát hành.' });
      return;
    }

    pending.current = true;
    setIsSubmitting(true);
    setFeedback(null);
    try {
      if (editingLine) {
        const updatePayload: UpdateBomLinePayload = { grossQtyPerServing: qty, effectiveFrom, reason: reason.trim() };
        const resolvedUnitId = selectedUnitId || editingLine.unitId;
        if (resolvedUnitId !== editingLine.unitId) updatePayload.unitId = resolvedUnitId;
        if (waste.numeric !== editingLine.wasteRatePercent) updatePayload.wasteRatePercent = waste.numeric;
        const trimmedNote = note.trim();
        if (trimmedNote !== (editingLine.note ?? '').trim()) updatePayload.note = trimmedNote;
        const saved = await bomApi.updateDishBomLine(dish.dishId, editingLine.bomId, updatePayload);
        setBomLines((current) =>
          saved.bomId === editingLine.bomId ? current.map((line) => (line.bomId === saved.bomId ? saved : line)) : [...current, saved]
        );
        clearLineForm(true);
        setFeedback({ type: 'success', message: 'Đã cập nhật định mức BOM; lịch sử phiên bản được giữ nguyên.' });
        onSaved?.();
        await reloadLines();
        return;
      }

      const selectedIng = ingredients.find((item) => item.ingredientId === selectedIngredientId);
      const isCustomerSpecific = !mrxShared && scopeCustomer !== 'GLOBAL';
      await bomApi.addDishBomLine(
        dish.dishId,
        buildCreateBomLinePayload({
          ingredientId: selectedIngredientId,
          grossQtyPerServing: qty,
          unitId: selectedUnitId || selectedIng?.unitId,
          priceTierAmount: selectedPriceTier,
          customerId: isCustomerSpecific ? scopeCustomer : undefined,
          bomScope: isCustomerSpecific ? 'customer' : 'global',
          wasteRatePercent: waste.numeric,
          note,
        })
      );
      clearLineForm(true);
      setFeedback({ type: 'success', message: 'Đã thêm nguyên liệu vào định mức BOM thành công.' });
      await loadEditData(dish.dishId);
      onSaved?.();
    } catch (err: unknown) {
      const unknownOutcome = !(err instanceof ApiError) || err.status >= 500 || err.code === 'SESSION_CHANGED';
      if (unknownOutcome) setReloadNeeded(true);
      setFeedback({
        type: 'error',
        message: unknownOutcome
          ? 'Chưa xác định kết quả lưu. Hãy tải lại định mức và kiểm tra, không gửi lại thay đổi.'
          : err.message,
      });
    } finally {
      pending.current = false;
      setIsSubmitting(false);
    }
  };

  const handleCreateDishSubmit = async () => {
    if (!isCreateMode || pending.current || isSubmitting) return;
    const normalizedName = dishName.trim();
    if (!normalizedName) {
      setFeedback({ type: 'error', message: 'Vui lòng nhập tên món ăn.' });
      return;
    }

    let linesToSubmit = [...draftLines];
    if (lineHasInput) {
      const { line, error: lineError } = validateAndBuildDraftLine();
      if (!line) {
        setFeedback({
          type: 'error',
          message: `Dòng nguyên liệu đang nhập dở chưa hợp lệ: ${lineError || 'kiểm tra lại hoặc xóa trống trước khi tạo món.'}`,
        });
        return;
      }
      linesToSubmit = editingDraftKey
        ? linesToSubmit.map((item) => (item.rowKey === editingDraftKey ? line : item))
        : [...linesToSubmit, line];
    }

    pending.current = true;
    setIsSubmitting(true);
    setFeedback(null);
    try {
      const created = await adminApi.createDish({
        dishName: normalizedName,
        dishType: dishType || undefined,
        ...(linesToSubmit.length > 0
          ? {
              initialBomLines: linesToSubmit.map((line) =>
                buildCreateBomLinePayload({
                  ingredientId: line.ingredientId,
                  grossQtyPerServing: line.grossQtyPerServing,
                  unitId: line.unitId,
                  priceTierAmount: line.priceTierAmount,
                  customerId: line.customerId ?? undefined,
                  bomScope: line.bomScope,
                  wasteRatePercent: line.wasteRatePercent,
                  note: line.note ?? '',
                })
              ),
            }
          : {}),
      });
      onCreated?.(created, linesToSubmit.length);
      onClose();
    } catch (cause: unknown) {
      setFeedback({ type: 'error', message: cause instanceof Error ? cause.message : 'Không thể tạo món ăn mới. Vui lòng thử lại.' });
    } finally {
      pending.current = false;
      setIsSubmitting(false);
    }
  };

  const handleDeleteRow = async (rowKey: string) => {
    if (isCreateMode) {
      setDraftLines((current) => current.filter((item) => item.rowKey !== rowKey));
      if (editingDraftKey === rowKey) clearLineForm(true);
      return;
    }
    if (isReadOnly || pending.current || reloadNeeded || editingLine || lineHasInput || !dish?.dishId) return;
    pending.current = true;
    setIsSubmitting(true);
    setFeedback(null);
    try {
      await bomApi.closeDishBomLine(dish.dishId, rowKey);
      setFeedback({ type: 'success', message: 'Đã xóa dòng định mức BOM.' });
      await loadEditData(dish.dishId);
      onSaved?.();
    } catch (err: unknown) {
      setFeedback({ type: 'error', message: err instanceof Error ? err.message : 'Không thể xóa dòng BOM.' });
    } finally {
      pending.current = false;
      setIsSubmitting(false);
    }
  };

  const handleEditRow = (rowKey: string) => {
    if (isCreateMode) {
      const target = draftLines.find((item) => item.rowKey === rowKey);
      if (!target) return;
      setEditingDraftKey(target.rowKey);
      setSelectedIngredientId(target.ingredientId);
      setSelectedUnitId(target.unitId);
      setGrossQty(String(target.grossQtyPerServing));
      setWasteRatePercent(target.wasteRatePercent > 0 ? String(target.wasteRatePercent) : '');
      setNote(target.note ?? '');
      setScopeCustomer(target.customerId || 'GLOBAL');
      setFeedback(null);
      return;
    }
    const line = bomLines.find((item) => item.bomId === rowKey);
    if (!line) return;
    setEditingLine(line);
    setSelectedIngredientId(line.ingredientId);
    setSelectedUnitId(line.unitId);
    setGrossQty(String(line.grossQtyPerServing));
    setWasteRatePercent(line.wasteRatePercent > 0 ? String(line.wasteRatePercent) : '');
    setNote(line.note ?? '');
    setScopeCustomer(line.customerId || 'GLOBAL');
    setFeedback(null);
  };

  const handleClose = () => {
    if (isSubmitting || isUpdatingDishType) return;
    clearLineForm(false);
    setDraftLines([]);
    ingredientCreate.reset();
    setIngredientSearch('');
    ingredientSearchRef.current = '';
    hasSearched.current = false;
    onClose();
  };

  const visibleTableRows = useMemo<DishBomRowItem[]>(() => {
    if (isCreateMode) return draftLines.filter((line) => line.priceTierAmount === selectedPriceTier);
    return bomLines
      .filter((line) => line.priceTierAmount === selectedPriceTier)
      .map((line) => ({
        rowKey: line.bomId,
        ingredientId: line.ingredientId,
        ingredientCode: line.ingredientCode,
        ingredientName: line.ingredientName,
        unitId: line.unitId,
        unitName: line.unitName,
        priceTierAmount: line.priceTierAmount,
        customerId: line.customerId,
        customerCode: line.customerCode,
        grossQtyPerServing: line.grossQtyPerServing,
        wasteRatePercent: line.wasteRatePercent,
        note: line.note,
        readOnlyRow: mrxShared && Boolean(line.customerId),
      }));
  }, [bomLines, draftLines, isCreateMode, mrxShared, selectedPriceTier]);

  const scopeLabel =
    mrxShared || scopeCustomer === 'GLOBAL'
      ? 'Dùng chung'
      : `Khách ${customers.find((c) => c.customerId === scopeCustomer)?.customerCode || ''}`;

  return {
    isCreateMode, isReadOnly, dishName, setDishName, dishType, isUpdatingDishType, handleDishTypeChange,
    draftLines, visibleTableRows, editingLine, editingDraftKey, editingDraftLine,
    ingredients, units, customers, isLoading, isSubmitting, feedback, setFeedback,
    tiers, isLoadingTiers, tierError, retryTiers, selectedPriceTier, setSelectedPriceTier, hasUsableTier,
    scopeCustomer, setScopeCustomer, scopeLabel,
    selectedIngredientId, selectedUnitId, setSelectedUnitId, grossQty, setGrossQty,
    wasteRatePercent, setWasteRatePercent, note, setNote, effectiveFrom, setEffectiveFrom,
    dateError, setDateError, reason, setReason, reloadNeeded, reloadLines,
    lineHasInput, modalDirty, clearLineForm, handleIngredientChange,
    onIngredientSearchChange: (value: string) => {
      ingredientSearchRef.current = value;
      if (value.trim()) hasSearched.current = true;
      setIngredientSearch(value);
    },
    ingredientSearchError, retrySearch: () => setSearchRetry((value) => value + 1),
    ingredientCreate, handleLineSubmit, handleCreateDishSubmit, handleEditRow, handleDeleteRow, handleClose,
  };
}
