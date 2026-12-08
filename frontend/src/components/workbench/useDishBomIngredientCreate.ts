import { useState, type Dispatch, type FormEvent, type MutableRefObject, type SetStateAction } from 'react';
import { adminApi, type IngredientItem, type UnitItem } from '../../api/adminApi';
import { ApiError } from '../../api/client';

interface UseDishBomIngredientCreateParams {
  isReadOnly: boolean;
  reloadNeeded: boolean;
  pendingRef: MutableRefObject<boolean>;
  units: UnitItem[];
  setUnits: Dispatch<SetStateAction<UnitItem[]>>;
  setIngredients: Dispatch<SetStateAction<IngredientItem[]>>;
  setSelectedIngredientId: Dispatch<SetStateAction<string>>;
  setSelectedUnitId: Dispatch<SetStateAction<string>>;
  setIsSubmitting: Dispatch<SetStateAction<boolean>>;
  setFeedback: Dispatch<SetStateAction<{ type: 'success' | 'error'; message: string } | null>>;
}

export function useDishBomIngredientCreate({
  isReadOnly,
  reloadNeeded,
  pendingRef,
  units,
  setUnits,
  setIngredients,
  setSelectedIngredientId,
  setSelectedUnitId,
  setIsSubmitting,
  setFeedback,
}: UseDishBomIngredientCreateParams) {
  const [open, setOpen] = useState(false);
  const [name, setName] = useState('');
  const [unitId, setUnitId] = useState('');
  const [freshDaily, setFreshDaily] = useState(false);
  const [referencePrice, setReferencePrice] = useState('0');
  const [unitError, setUnitError] = useState<string | null>(null);
  const [outcomeUnknown, setOutcomeUnknown] = useState(false);

  const loadUnits = async () => {
    setUnitError(null);
    try {
      setUnits(await adminApi.getUnits());
    } catch (cause) {
      setUnitError(cause instanceof Error ? cause.message : 'Không tải được đơn vị tính.');
    }
  };

  const toggle = () => {
    setOpen((value) => !value);
    if (!open && units.length === 0) void loadUnits();
  };

  const reset = () => {
    setOpen(false);
    setName('');
    setUnitId('');
    setReferencePrice('0');
    setFreshDaily(false);
    setOutcomeUnknown(false);
    setUnitError(null);
  };

  const checkUnknown = async () => {
    setIsSubmitting(true);
    try {
      const existing = await adminApi.findActiveIngredientByNameAndUnit(name, unitId);
      if (existing) {
        setIngredients((current) =>
          current.some((item) => item.ingredientId === existing.ingredientId) ? current : [...current, existing]
        );
        setSelectedIngredientId(existing.ingredientId);
        setSelectedUnitId(existing.unitId);
        setOpen(false);
        setFeedback({ type: 'success', message: 'Nguyên liệu đã có trong danh mục. Nhập định mức/suất để thêm vào BOM.' });
      } else {
        setFeedback({ type: 'error', message: 'Chưa tìm thấy nguyên liệu cùng tên và đơn vị. Kiểm tra thông tin rồi lưu lại nếu cần.' });
      }
      setOutcomeUnknown(false);
    } catch (cause) {
      setFeedback({ type: 'error', message: cause instanceof Error ? cause.message : 'Không kiểm tra được danh mục.' });
    } finally {
      setIsSubmitting(false);
    }
  };

  const handleSubmit = async (event: FormEvent) => {
    event.preventDefault();
    if (pendingRef.current || isReadOnly || reloadNeeded || !name.trim() || !unitId || unitError) return;
    const price = Number(referencePrice);
    if (!Number.isFinite(price) || price < 0) {
      setFeedback({ type: 'error', message: 'Giá tham chiếu phải lớn hơn hoặc bằng 0.' });
      return;
    }
    pendingRef.current = true;
    setIsSubmitting(true);
    setFeedback(null);
    let writeAttempted = false;
    try {
      const sameName = await adminApi.findActiveIngredientByNameAndUnit(name, unitId);
      if (sameName) {
        setIngredients((current) =>
          current.some((item) => item.ingredientId === sameName.ingredientId) ? current : [...current, sameName]
        );
        setSelectedIngredientId(sameName.ingredientId);
        setSelectedUnitId(sameName.unitId);
        setOpen(false);
        setOutcomeUnknown(false);
        setFeedback({ type: 'success', message: 'Nguyên liệu đã có trong danh mục. Đã chọn để nhập định mức BOM.' });
        return;
      }
      if (outcomeUnknown) {
        setFeedback({ type: 'error', message: 'Chưa xác định kết quả tạo nguyên liệu. Kiểm tra lại danh mục trước khi thử tạo lại.' });
        return;
      }
      writeAttempted = true;
      const created = await adminApi.createIngredient({
        ingredientName: name.trim(),
        unitId,
        isFreshDaily: freshDaily,
        referencePrice: price,
      });
      setIngredients((current) => [...current, created]);
      setSelectedIngredientId(created.ingredientId);
      setSelectedUnitId(created.unitId);
      setOpen(false);
      setName('');
      setUnitId('');
      setReferencePrice('0');
      setFreshDaily(false);
      setFeedback({ type: 'success', message: 'Đã tạo nguyên liệu. Nhập định mức/suất và thêm vào BOM để hoàn tất.' });
    } catch (cause) {
      const unknown = writeAttempted && (!(cause instanceof ApiError) || cause.status >= 500 || cause.code === 'SESSION_CHANGED');
      if (unknown) setOutcomeUnknown(true);
      setFeedback({
        type: 'error',
        message: unknown
          ? 'Chưa xác định kết quả tạo nguyên liệu. Kiểm tra lại danh mục trước khi thử lại.'
          : cause instanceof Error
            ? cause.message
            : 'Không kiểm tra được danh mục nguyên liệu.',
      });
    } finally {
      pendingRef.current = false;
      setIsSubmitting(false);
    }
  };

  return {
    open,
    name,
    unitId,
    referencePrice,
    freshDaily,
    unitError,
    outcomeUnknown,
    isDirty: Boolean(open && (name || unitId)),
    toggle,
    reset,
    retryUnits: () => void loadUnits(),
    checkUnknown: () => void checkUnknown(),
    setName,
    setUnitId,
    setReferencePrice,
    setFreshDaily,
    onSubmit: handleSubmit,
  };
}
