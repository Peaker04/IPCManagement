import type { SystemOperationModeDto } from '../api/systemApi';
import type { BomCoverageDish, BomCoverageReport } from '../api/bomApi';
import type {
  MrxBatch,
  MrxBatchLine,
  MrxBatchSummary,
  MrxEditScope,
  MrxKitchenCooking,
  MrxVarianceRegisterReport,
  MrxWarehouseDaily,
  MrxWeeklySource,
} from '../api/mrxApi';
import type { components } from '../shared/api/contracts/schema';

type Schema = components['schemas'];
type UserInfoDto = Schema['UserInfoDto'];
type UserProfileResponseDto = Schema['UserProfileResponseDto'];

export type CanonicalRoleKey = 'ADMIN' | 'MANAGER' | 'COORDINATOR' | 'WAREHOUSESTAFF' | 'CHEF' | 'PURCHASING';

export const AUTHORIZATION_ROLE_PERMISSIONS: Record<CanonicalRoleKey, readonly string[]> = {
  ADMIN: [
    'auth.profile.read', 'dashboard.read', 'catalog.read', 'catalog.write',
    'coordination.read', 'coordination.order.lock', 'coordination.order.adjust', 'coordination.order.signoff',
    'demand.generate', 'inventory.read', 'purchase.read', 'purchase.generate',
    'material-demand.approve', 'purchase.price-exception.approve', 'purchase.request.approve',
    'purchase.quotation.manage', 'inventory.receipt.approve', 'inventory.issue.approve',
    'inventory.adjustment.approve', 'production.read', 'warehouse.read', 'report.read',
    'reconciliation.read', 'reconciliation.source.read', 'reconciliation.warehouse.read',
    'reconciliation.kitchen.read', 'reconciliation.disposition', 'reconciliation.complete',
  ],
  MANAGER: [
    'auth.profile.read', 'dashboard.read', 'catalog.read', 'catalog.write',
    'coordination.read', 'coordination.order.lock', 'coordination.order.adjust', 'coordination.order.signoff',
    'demand.generate', 'inventory.read', 'purchase.read', 'purchase.generate',
    'material-demand.approve', 'purchase.price-exception.approve', 'purchase.request.approve',
    'purchase.quotation.manage', 'inventory.receipt.approve', 'inventory.issue.approve',
    'inventory.adjustment.approve', 'production.read', 'warehouse.read', 'report.read',
    'reconciliation.read', 'reconciliation.source.read', 'reconciliation.disposition', 'reconciliation.complete',
  ],
  COORDINATOR: [
    'auth.profile.read', 'dashboard.read', 'catalog.read',
    'coordination.read', 'coordination.order.lock', 'coordination.order.adjust', 'coordination.order.signoff',
    'demand.generate', 'warehouse.read', 'report.read', 'reconciliation.read', 'reconciliation.source.read',
  ],
  WAREHOUSESTAFF: [
    'auth.profile.read', 'dashboard.read', 'inventory.read', 'inventory.receipt.approve',
    'inventory.issue.approve', 'inventory.adjustment.approve', 'warehouse.read', 'report.read',
    'reconciliation.read', 'reconciliation.warehouse.read',
  ],
  CHEF: [
    'auth.profile.read', 'dashboard.read', 'catalog.read', 'production.read',
    'report.read', 'reconciliation.kitchen.read',
  ],
  PURCHASING: [
    'auth.profile.read', 'dashboard.read', 'inventory.read', 'purchase.read',
    'purchase.generate', 'purchase.quotation.manage', 'inventory.receipt.approve', 'report.read',
  ],
};

const ROLE_DISPLAY: Record<CanonicalRoleKey, { roleCode: string; roleName: string; fullName: string; username: string; userId: string }> = {
  ADMIN: {
    userId: '10000000-0000-0000-0000-000000000001',
    username: 'admin',
    fullName: 'Quản trị hệ thống',
    roleCode: 'ADMIN',
    roleName: 'Admin',
  },
  MANAGER: {
    userId: '10000000-0000-0000-0000-000000000002',
    username: 'manager',
    fullName: 'Quản lý vận hành',
    roleCode: 'MANAGER',
    roleName: 'Manager',
  },
  COORDINATOR: {
    userId: '10000000-0000-0000-0000-000000000003',
    username: 'coordinator',
    fullName: 'Điều phối viên',
    roleCode: 'COORDINATOR',
    roleName: 'Coordinator',
  },
  WAREHOUSESTAFF: {
    userId: '10000000-0000-0000-0000-000000000004',
    username: 'warehouse',
    fullName: 'Thủ kho',
    roleCode: 'WAREHOUSESTAFF',
    roleName: 'WarehouseStaff',
  },
  CHEF: {
    userId: '10000000-0000-0000-0000-000000000005',
    username: 'chef',
    fullName: 'Bếp trưởng',
    roleCode: 'CHEF',
    roleName: 'Chef',
  },
  PURCHASING: {
    userId: '10000000-0000-0000-0000-000000000006',
    username: 'purchasing',
    fullName: 'Nhân viên mua hàng',
    roleCode: 'PURCHASING',
    roleName: 'Purchasing',
  },
};

export function buildUserInfoDto(role: CanonicalRoleKey, overrides: Partial<UserInfoDto> = {}): UserInfoDto {
  const meta = ROLE_DISPLAY[role];
  const permissions = [...AUTHORIZATION_ROLE_PERMISSIONS[role]];
  return {
    userId: meta.userId,
    username: meta.username,
    fullName: meta.fullName,
    roleCode: meta.roleCode,
    roleName: meta.roleName,
    isActive: true,
    isAdminFullAccess: role === 'ADMIN',
    permissions,
    ...overrides,
  };
}

export function buildUserProfileResponseDto(role: CanonicalRoleKey, overrides: Partial<UserInfoDto> = {}): UserProfileResponseDto {
  const user = buildUserInfoDto(role, overrides);
  return {
    user,
    permissions: user.permissions,
    isAdmin: Boolean(user.isAdminFullAccess),
  };
}

export function buildSystemOperationModeDto(
  mode: 'DEFAULT' | 'MATERIAL_RECONCILIATION' = 'MATERIAL_RECONCILIATION',
  overrides: Partial<SystemOperationModeDto> = {},
): SystemOperationModeDto {
  const capabilities: SystemOperationModeDto['capabilities'] = mode === 'MATERIAL_RECONCILIATION'
    ? {
        navigation: ['weekly-menu', 'reconciliation', 'warehouse', 'chef', 'admin-data', 'advanced-settings', 'approvals'],
        pageTabs: {
          'weekly-menu': ['mrx-batch', 'mrx-materials', 'mrx-plans'],
          warehouse: ['mrx-daily', 'mrx-issues'],
          chef: ['mrx-cooking'],
          approvals: ['queue', 'history'],
          'admin-data': ['ingredients', 'dishes', 'customers'],
        },
      }
    : {
        navigation: ['dashboard', 'weekly-menu', 'meal-orders', 'approvals', 'purchasing', 'warehouse', 'chef-dashboard', 'reports', 'admin-data', 'approval-rules'],
        pageTabs: {
          'weekly-menu': ['schedule', 'demand', 'production-plan', 'purchase-summary', 'cost', 'dish-materials'],
          warehouse: ['receiving', 'demand', 'exceptions', 'movement'],
          approvals: ['queue', 'history'],
          purchasing: ['workflow', 'supplemental', 'quotations'],
          chef: ['production', 'documents'],
          reports: ['price', 'demand', 'purchase', 'stock', 'movement', 'kitchen', 'usage', 'audit', 'data-quality'],
          'admin-data': ['bom-import', 'contracts', 'cleanup', 'inventory', 'statistics', 'audit', 'employees'],
        },
      };

  return {
    mode,
    label: mode === 'MATERIAL_RECONCILIATION' ? 'Đối chiếu nguyên liệu' : 'Mặc định',
    version: 1,
    updatedAt: '2026-11-01T00:00:00Z',
    reasonRequired: false,
    capabilities,
    ...overrides,
  };
}

export function buildMrxBatchSummaryDto(overrides: Partial<MrxBatchSummary> = {}): MrxBatchSummary {
  return {
    batchId: '11111111-1111-4111-8111-111111111111',
    status: 'IN_PROGRESS',
    version: 1,
    createdAt: '2026-10-25T00:00:00Z',
    customerId: '22222222-2222-4222-8222-222222222222',
    customerCode: 'ANV',
    customerName: 'AMANN',
    weekStartDate: '2026-10-26',
    weekEndDate: '2026-10-31',
    ...overrides,
  };
}

export function buildMrxBatchLineDto(overrides: Partial<MrxBatchLine> = {}): MrxBatchLine {
  const requiredQuantity = overrides.requiredQuantity ?? 25.5;
  const issuedQuantity = overrides.issuedQuantity !== undefined ? overrides.issuedQuantity : 25.5;
  const diff = issuedQuantity === null || issuedQuantity === undefined ? null : Number((issuedQuantity - requiredQuantity).toFixed(6));
  return {
    batchLineId: '33333333-3333-4333-8333-333333333331',
    dailyLineId: '44444444-4444-4444-8444-444444444441',
    serviceDate: '2026-10-26',
    ingredientId: '55555555-5555-4555-8555-555555555551',
    ingredientCode: 'NL-CA-LOC',
    ingredientName: 'Cá lóc tươi làm sạch',
    canonicalUnitId: '66666666-6666-4666-8666-666666666661',
    canonicalUnitName: 'kg',
    requiredQuantity,
    frozenTolerance: 0,
    purchasedQuantity: null,
    purchasedVersion: null,
    issuedQuantity,
    issuedVersion: null,
    purchasedRequiredDifference: null,
    issuedRequiredDifference: diff,
    purchasedIssuedDifference: null,
    triggers: diff !== null && diff !== 0 ? ['ISSUED_REQUIRED'] : [],
    status: diff !== null && diff > 0 ? 'NEEDS_REVIEW' : issuedQuantity === null ? 'INCOMPLETE' : 'MATCHED',
    version: 1,
    disposition: undefined,
    issueNotes: [],
    ...overrides,
  };
}

export function buildMrxBatchDto(overrides: Partial<MrxBatch> = {}): MrxBatch {
  const defaultLine = buildMrxBatchLineDto();
  const lines = overrides.lines ?? [defaultLine];
  return {
    batchId: '11111111-1111-4111-8111-111111111111',
    menuVersionId: '77777777-7777-4777-8777-777777777771',
    quantityImportBatchId: '88888888-8888-4888-8888-888888888881',
    customerId: '22222222-2222-4222-8222-222222222222',
    customerCode: 'ANV',
    customerName: 'AMANN',
    weekStartDate: '2026-10-26',
    weekEndDate: '2026-10-31',
    status: 'IN_PROGRESS',
    version: 5,
    createdAt: '2026-10-25T00:00:00Z',
    readyAt: '2026-10-25T01:00:00Z',
    completedAt: null,
    canComplete: true,
    completionBlocker: null,
    lines,
    dailyReview: {
      weeklyStatus: 'WEEK_COMPLETE',
      lines,
    },
    ...overrides,
  };
}

export function buildWarehouseDailyDto(overrides: Partial<MrxWarehouseDaily> = {}): MrxWarehouseDaily {
  return {
    batchId: '11111111-1111-4111-8111-111111111111',
    batchStatus: 'IN_PROGRESS',
    sourceVersion: 3,
    weeklyStatus: 'IN_PROGRESS',
    compatibility: { canRead: true, canIssueByDate: true, reasonCode: null },
    dates: [
      {
        serviceDate: '2026-10-26',
        status: 'PARTIAL',
        isApplicable: true,
        requiredQuantity: 15,
        issuedQuantity: 10,
        returnedQuantity: 0,
        remainingQuantity: 5,
        lines: [
          {
            dailyLineId: '44444444-4444-4444-8444-444444444441',
            batchLineId: '33333333-3333-4333-8333-333333333331',
            ingredientId: '55555555-5555-4555-8555-555555555551',
            ingredientCode: 'NL-THIT-HEO',
            ingredientName: 'Thịt heo nạc đùi',
            canonicalUnitId: '66666666-6666-4666-8666-666666666661',
            canonicalUnitName: 'kg',
            requiredQuantity: 15,
            frozenBaselineQuantity: 15,
            approvedSupplementalQuantity: 0,
            issuedQuantity: 10,
            returnedQuantity: 0,
            remainingQuantity: 5,
            quantityStatus: 'UNDER_ISSUED',
            hasValidDisposition: false,
          },
        ],
      },
    ],
    ...overrides,
  };
}

export function buildMrxWeeklySourceDto(overrides: Partial<MrxWeeklySource> = {}): MrxWeeklySource {
  return {
    customerId: '22222222-2222-4222-8222-222222222222',
    customerCode: 'ANV',
    customerName: 'AMANN',
    weekStartDate: '2026-10-26',
    weekEndDate: '2026-10-31',
    menuVersionId: '77777777-7777-4777-8777-777777777771',
    menuVersionNo: 4,
    menuVersionStatus: 'PUBLISHED',
    warnings: [],
    validation: { isValid: true, hasCriticalErrors: false, errorCount: 0, warningCount: 0, issues: [] },
    ...overrides,
  };
}

export function buildMrxEditScopeDto(overrides: Partial<MrxEditScope> = {}): MrxEditScope {
  return {
    batchId: '11111111-1111-4111-8111-111111111111',
    batchStatus: 'IN_PROGRESS',
    batchVersion: 1,
    menuVersionId: '77777777-7777-4777-8777-777777777771',
    days: [
      {
        serviceDate: '2026-11-02',
        isLocked: false,
        lockReason: null,
        shifts: [
          {
            shiftName: 'MORNING',
            savoryServings: 100,
            vegetarianServings: 0,
            slots: [
              { dishSlot: 'savory-main', menuVariant: 'savory', slotLabel: 'Món mặn 1', dishId: 'd-1', dishCode: 'M1', dishName: 'Gà kho' },
              { dishSlot: 'savory-sub1', menuVariant: 'savory', slotLabel: 'Món mặn 2', dishId: 'd-1', dishCode: 'M1', dishName: 'Gà kho' },
            ],
          },
        ],
      },
    ],
    ...overrides,
  };
}

export function buildKitchenCookingExportDto(overrides: Partial<MrxKitchenCooking> = {}): MrxKitchenCooking {
  return {
    batchId: '11111111-1111-4111-8111-111111111111',
    sourceVersion: 3,
    rows: [
      {
        serviceDate: '2026-10-26',
        weekday: 'Thứ 2',
        shiftName: 'Ca sáng',
        dishCode: 'M-01',
        dishName: 'Thịt kho tàu',
        servings: 120,
        frozenBaselineServings: 120,
        approvedExtraServings: 0,
        approvedDemandIds: [],
        menuVariant: 'savory',
        ingredientCode: 'NL-THIT',
        ingredientName: 'Thịt ba rọi',
        unitName: 'kg',
        bomQuantityPerServing: 0.125,
        wasteRatePercent: 0,
        totalRequiredQuantity: 15,
        quantityUnavailableReasonCode: null,
      },
    ],
    ...overrides,
  };
}

export function buildVarianceRegisterReportDto(overrides: Partial<MrxVarianceRegisterReport> = {}): MrxVarianceRegisterReport {
  return {
    totalCount: 1,
    rows: [
      {
        batchId: '11111111-1111-4111-8111-111111111111',
        customerName: 'AMANN',
        serviceDate: '2026-10-26',
        shiftName: 'MORNING',
        ingredientCode: 'NL-THIT-01',
        ingredientName: 'Thịt đùi heo tươi',
        canonicalUnitName: 'kg',
        requiredQuantity: 72,
        issuedQuantity: 72.5,
        difference: 0.5,
        varianceType: 'OVER_ISSUED',
        unplannedIssuedQuantity: 0,
        dispositionCategory: null,
        dispositionReason: null,
        disposedBy: null,
        disposedAt: null,
        issueNotes: ['Xuất vượt định mức do chia gói'],
      },
    ],
    ...overrides,
  };
}

export function buildBomCoverageReportDto(dishes?: BomCoverageDish[]): BomCoverageReport {
  const items: BomCoverageDish[] = dishes ?? [
    {
      dishId: '99999999-9999-4999-8999-999999999991',
      dishCode: 'MON-01',
      dishName: 'Thịt kho tàu',
      dishGroup: 'Món mặn',
      dishType: 'Savory',
      hasBom: true,
      bomLineCount: 3,
      status: 'complete',
      statusLabel: 'Đủ BOM',
    },
  ];
  return {
    generatedAt: '2026-11-01T00:00:00Z',
    priceTier: 30000,
    totalDishes: items.length,
    completeDishes: items.filter((d) => d.status === 'complete').length,
    missingBomDishes: items.filter((d) => d.status !== 'complete').length,
    totalBomLines: items.reduce((sum, d) => sum + d.bomLineCount, 0),
    dishes: items,
  };
}
