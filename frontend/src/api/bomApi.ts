import { apiClient } from './client';
import { invalidateMrxCaches } from './mrxCacheInvalidation';

export interface BomCoverageDish {
  dishId: string;
  dishCode: string;
  dishName: string;
  dishType?: string;
  dishGroup?: string;
  bomLineCount: number;
  hasBom: boolean;
  status: string;
  statusLabel: string;
}

export interface BomCoverageReport {
  priceTier?: number | null;
  generatedAt: string;
  totalDishes: number;
  completeDishes: number;
  missingBomDishes: number;
  totalBomLines: number;
  dishes: BomCoverageDish[];
}

export interface DishBomLine {
  bomId: string;
  dishId: string;
  dishCode: string;
  dishName: string;
  ingredientId: string;
  ingredientCode: string;
  ingredientName: string;
  unitId: string;
  unitCode: string;
  unitName: string;
  customerId?: string | null;
  customerCode?: string | null;
  customerName?: string | null;
  priceTierAmount: number;
  bomScope: string;
  grossQtyPerServing: number;
  wasteRatePercent: number;
  bomStatus: string;
  bomStatusLabel: string;
  effectiveFrom: string;
  effectiveTo?: string | null;
  note?: string | null;
  referencePrice: number;
}

export interface CreateBomLinePayload {
  ingredientId: string;
  grossQtyPerServing: number;
  unitId?: string;
  priceTierAmount?: number;
  customerId?: string;
  bomScope?: string;
  wasteRatePercent?: number;
  effectiveFrom?: string;
  effectiveTo?: string;
  note?: string;
}

export interface UpdateBomLinePayload {
  unitId?: string;
  grossQtyPerServing?: number;
  wasteRatePercent?: number;
  effectiveFrom?: string;
  effectiveTo?: string;
  note?: string;
  reason?: string;
}

export interface BomImportPreviewRow {
  rowNumber: number;
  dishCode: string;
  dishName: string;
  dishType?: string | null;
  ingredientCode: string;
  ingredientName: string;
  unitCode: string;
  grossQtyPerServing: number;
  wasteRatePercent: number;
  effectiveFrom: string;
  status: string;
  action: string;
  errors: string[];
  warnings: string[];
}

export interface BomImportPreviewResult {
  previewFingerprint?: string | null;
  generatedAt: string;
  priceTier: number;
  customerId?: string | null;
  bomScope: string;
  totalRows: number;
  validRows: number;
  errorRows: number;
  warningRows: number;
  canCommit: boolean;
  rows: BomImportPreviewRow[];
  warnings: string[];
}

export interface BomImportCommitResult extends BomImportPreviewResult {
  createdDishes?: number;
  createdRows: number;
  updatedRows: number;
  archivedRows: number;
  auditBatchCode: string;
}

export interface MrxWeeklyBomCoverage {
  customerId: string;
  weekStartDate: string;
  menuVersionId: string;
  priceTierAmount: number;
  missingDishes: {
    dishId: string;
    dishCode: string;
    dishName: string;
    occurrences: { serviceDate: string; shiftName: string }[];
  }[];
}

export const bomApi = {
  getSupportedPriceTiers(): Promise<number[]> {
    return apiClient<number[]>('/Dishes/bom-price-tiers');
  },
  getBomTemplateUrl(priceTier: number, customerId?: string, templateType = 'by-dish', scope?: { effectiveDate?: string; weekStartDate?: string; menuVersionId?: string; mrxShared?: boolean }): string {
    const query = new URLSearchParams({
      TemplateType: templateType,
      PriceTier: String(priceTier),
    });
    if (customerId) query.set(scope?.mrxShared ? 'ScopeCustomerId' : 'CustomerId', customerId);
    if (scope?.effectiveDate) query.set('EffectiveDate', scope.effectiveDate);
    if (scope?.weekStartDate) query.set('WeekStartDate', scope.weekStartDate);
    if (scope?.menuVersionId) query.set('MenuVersionId', scope.menuVersionId);
    return `/api/Dishes/${scope?.mrxShared ? 'mrx/' : ''}bom-template?${query.toString()}`;
  },

  getMrxWeeklyCoverage(customerId: string, weekStartDate: string, menuVersionId: string, signal?: AbortSignal) {
    const query = new URLSearchParams({ customerId, weekStartDate, menuVersionId });
    return apiClient<MrxWeeklyBomCoverage>(`/reconciliation/weekly-menu/bom-coverage?${query}`, { signal });
  },

  previewBomImport(formData: FormData, mrxShared = false): Promise<BomImportPreviewResult> {
    return apiClient<BomImportPreviewResult>(`/Dishes/${mrxShared ? 'mrx/' : ''}bom-import/preview`, {
      method: 'POST',
      body: formData,
    });
  },

  async commitBomImport(formData: FormData, mrxShared = false): Promise<BomImportCommitResult> {
    const result = await apiClient<BomImportCommitResult>(`/Dishes/${mrxShared ? 'mrx/' : ''}bom-import/commit`, {
      method: 'POST',
      body: formData,
    });
    invalidateMrxCaches();
    return result;
  },

  async getBomCoverage(priceTier?: number, signal?: AbortSignal, effectiveDate?: string): Promise<BomCoverageReport> {
    const query = new URLSearchParams();
    if (priceTier !== undefined) query.set('priceTier', String(priceTier));
    if (effectiveDate) query.set('effectiveDate', effectiveDate);
    const report = await apiClient<BomCoverageReport>(`/Dishes/bom-coverage${query.size ? `?${query}` : ''}`, { signal });
    if (priceTier !== undefined && report.priceTier !== priceTier) throw new Error('Báo cáo BOM không khớp mốc giá đã chọn. Vui lòng cập nhật máy chủ và tải lại.');
    return report;
  },

  getDishBomLines(dishId: string): Promise<DishBomLine[]> {
    return apiClient<DishBomLine[]>(`/Dishes/${encodeURIComponent(dishId)}/bom`);
  },

  async addDishBomLine(dishId: string, payload: CreateBomLinePayload): Promise<DishBomLine> {
    const result = await apiClient<DishBomLine>(`/Dishes/${encodeURIComponent(dishId)}/bom`, {
      method: 'POST',
      body: JSON.stringify(payload),
    });
    invalidateMrxCaches();
    return result;
  },

  async updateDishBomLine(dishId: string, bomId: string, payload: UpdateBomLinePayload): Promise<DishBomLine> {
    const result = await apiClient<DishBomLine>(`/Dishes/${encodeURIComponent(dishId)}/bom/${encodeURIComponent(bomId)}`, {
      method: 'PUT',
      body: JSON.stringify(payload),
    });
    invalidateMrxCaches();
    return result;
  },

  async closeDishBomLine(dishId: string, bomId: string): Promise<unknown> {
    const result = await apiClient(`/Dishes/${encodeURIComponent(dishId)}/bom/${encodeURIComponent(bomId)}`, {
      method: 'DELETE',
    });
    invalidateMrxCaches();
    return result;
  },
};
