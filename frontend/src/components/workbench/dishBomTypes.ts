import type { IngredientItem, UnitItem } from '../../api/adminApi';
import type { CreateBomLinePayload } from '../../api/bomApi';

export interface DishBomTarget {
  dishId: string;
  dishCode: string;
  dishName: string;
  dishType?: string;
}

export interface DishBomRowItem {
  rowKey: string;
  ingredientId: string;
  ingredientCode: string;
  ingredientName: string;
  unitId: string;
  unitName: string;
  priceTierAmount: number;
  customerId?: string | null;
  customerCode?: string | null;
  grossQtyPerServing: number;
  wasteRatePercent: number;
  note?: string | null;
  readOnlyRow?: boolean;
}

export interface DishBomDraftLine extends DishBomRowItem {
  bomScope: 'global' | 'customer';
}

export function canonicalUnitFamily(unit?: Pick<UnitItem, 'unitCode' | 'baseUnitCode'> | null): string | null {
  if (!unit) return null;
  const raw = (unit.baseUnitCode || unit.unitCode || '').trim().toUpperCase();
  if (!raw) return null;
  if (raw === 'G' || raw === 'GRAM') return 'KG';
  if (raw === 'ML') return 'L';
  return raw;
}

export function buildUnitOptionsForIngredient(
  units: UnitItem[],
  ingredient?: IngredientItem | null,
  currentUnitId?: string,
  currentUnitName?: string
): { value: string; label: string }[] {
  const byId = new Map<string, UnitItem>();
  for (const unit of units) {
    byId.set(unit.unitId, unit);
  }

  const ordered: { value: string; label: string }[] = [];
  const seen = new Set<string>();
  const pushOption = (unitId?: string, label?: string) => {
    if (!unitId || seen.has(unitId)) return;
    seen.add(unitId);
    ordered.push({ value: unitId, label: label || unitId });
  };

  const baseUnit = ingredient?.unitId ? byId.get(ingredient.unitId) : undefined;
  if (baseUnit) {
    pushOption(baseUnit.unitId, baseUnit.unitName);
  } else if (ingredient?.unitId) {
    pushOption(ingredient.unitId, ingredient.unitName || 'Đơn vị mặc định');
  }

  const baseFamily = canonicalUnitFamily(baseUnit);
  if (baseFamily) {
    for (const unit of units) {
      if (canonicalUnitFamily(unit) === baseFamily) {
        pushOption(unit.unitId, unit.unitName);
      }
    }
  }

  if (currentUnitId && !seen.has(currentUnitId)) {
    const existing = byId.get(currentUnitId);
    pushOption(currentUnitId, existing?.unitName || currentUnitName || currentUnitId);
  }

  for (const unit of units) {
    pushOption(unit.unitId, unit.unitName);
  }

  return ordered;
}

export function buildCreateBomLinePayload(input: {
  ingredientId: string;
  grossQtyPerServing: number;
  unitId?: string;
  priceTierAmount: number;
  customerId?: string;
  bomScope: 'global' | 'customer';
  wasteRatePercent: number;
  note: string;
}): CreateBomLinePayload {
  const payload: CreateBomLinePayload = {
    ingredientId: input.ingredientId,
    grossQtyPerServing: input.grossQtyPerServing,
    unitId: input.unitId,
    priceTierAmount: input.priceTierAmount,
    ...(input.customerId ? { customerId: input.customerId } : {}),
    bomScope: input.bomScope,
  };
  if (input.wasteRatePercent > 0) {
    payload.wasteRatePercent = input.wasteRatePercent;
  }
  const trimmedNote = input.note.trim();
  if (trimmedNote) {
    payload.note = trimmedNote;
  }
  return payload;
}

export function parseWasteRate(value: string): { valid: boolean; numeric: number } {
  const trimmed = value.trim();
  if (!trimmed) {
    return { valid: true, numeric: 0 };
  }
  const numeric = Number(trimmed);
  if (!Number.isFinite(numeric) || numeric < 0 || numeric > 100) {
    return { valid: false, numeric: 0 };
  }
  return { valid: true, numeric };
}
