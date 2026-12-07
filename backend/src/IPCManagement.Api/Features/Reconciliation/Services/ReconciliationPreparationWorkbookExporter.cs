using System.Data;
using IPCManagement.Api.Data;
using IPCManagement.Api.Data.Transactions;
using IPCManagement.Api.Exceptions;
using IPCManagement.Api.Features.Inventory.Services;
using IPCManagement.Api.Shared.Contracts;
using IPCManagement.Api.Features.Reconciliation.Contracts;
using IPCManagement.Api.Features.SystemOperation.Services;
using IPCManagement.Api.Helpers;
using Microsoft.EntityFrameworkCore;

namespace IPCManagement.Api.Features.Reconciliation.Services;

public sealed class ReconciliationPreparationWorkbookExporter(
    IpcManagementContext context,
    SystemOperationRequestContext? requestContext = null)
{
    private static void ValidateLayout(ReconciliationPreparationWorkbookQuery query)
    {
        if (query.Layout is not null && !query.IsDemandLayout)
            throw new BusinessRuleException("Bố cục file chuẩn bị không hợp lệ.");
        if (query.IsDemandLayout && query.BatchIds is not { Count: > 0 })
            throw new BusinessRuleException("Chọn ít nhất một lô để xuất nhu cầu nguyên liệu.");
        if (query.IsDemandLayout && query.IsSupplemental == true)
            throw new BusinessRuleException("File nhu cầu theo NCC dùng định lượng đã chốt của các lô đã chọn.");
        if (query.SupplierGroupDemand && !string.IsNullOrWhiteSpace(query.SupplierName))
            throw new BusinessRuleException("Không thể lọc theo nhà cung cấp thực tế khi xuất nhu cầu theo nhóm NCC.");
    }

    public async Task<ReconciliationPreparationWorkbookDto> GetWorkbookAsync(
        ReconciliationPreparationWorkbookQuery query,
        CancellationToken token = default)
    {
        EnsureReconciliationMode();
        ValidateLayout(query);
        // Keep every projection consistent; release read locks before rendering the Excel file.
        return await new EfTransactionRunner(context).ExecuteAsync(
            readToken => ReadWorkbookAsync(query, readToken),
            _ => Task.FromResult(false),
            isolationLevel: IsolationLevel.Serializable,
            cancellationToken: token);
    }

    private async Task<ReconciliationPreparationWorkbookDto> ReadWorkbookAsync(
        ReconciliationPreparationWorkbookQuery query,
        CancellationToken token)
    {
        var (start, end) = query.GetDateRange();

        ReconciliationPreparationWorkbookDto EmptyWorkbook()
        {
            if (query.SupplierGroupDemand)
                throw new BusinessRuleException("Không có nhu cầu nguyên liệu trong ngày hoặc tuần và các lô đã chọn.");
            return new ReconciliationPreparationWorkbookDto([], [], [], 0m, 0m);
        }

        var dailyQuery = context.Reconciliationbatchdailylines.AsNoTracking()
            .Include(d => d.BatchLine).ThenInclude(bl => bl.Ingredient).ThenInclude(i => i.Unit)
            .Include(d => d.BatchLine).ThenInclude(bl => bl.CanonicalUnit)
            .Include(d => d.BatchLine).ThenInclude(bl => bl.Batch)
            .Include(d => d.BatchLine).ThenInclude(bl => bl.Contributors.Where(contributor => contributor.InvalidatedAt == null))
            .Where(d => d.RequiredQuantity >= 0);

        dailyQuery = dailyQuery.Where(d => d.ServiceDate >= start && d.ServiceDate <= end);

        if (query.BatchIds is not null && query.BatchIds.Count > 0)
        {
            var parsedBatchBytes = query.BatchIds.Select(ReconciliationBatchService.RequiredId).ToList();
            dailyQuery = dailyQuery.Where(d => parsedBatchBytes.Contains(d.BatchId));
        }

        var dailyLines = await dailyQuery.ToListAsync(token);
        if (dailyLines.Count == 0)
            return EmptyWorkbook();

        var distinctBatchIds = dailyLines.Select(d => d.BatchId).Distinct(ByteArrayComparer.Instance).ToList();
        var batches = await context.Reconciliationbatches.AsNoTracking()
            .Where(b => distinctBatchIds.Contains(b.BatchId))
            .ToListAsync(token);

        var menuVersionIds = batches.Select(b => b.MenuVersionId).Distinct(ByteArrayComparer.Instance).ToList();
        var menuVersions = await context.Menuversions.AsNoTracking()
            .Include(mv => mv.Customer)
            .Where(mv => menuVersionIds.Contains(mv.MenuVersionId))
            .ToDictionaryAsync(mv => Convert.ToHexString(mv.MenuVersionId), StringComparer.Ordinal, token);

        if (query.CustomerIds is not null && query.CustomerIds.Count > 0)
        {
            var targetCustomerIds = query.CustomerIds.Select(ReconciliationBatchService.RequiredId).ToList();
            batches = batches.Where(b =>
            {
                var mvHex = Convert.ToHexString(b.MenuVersionId);
                return menuVersions.TryGetValue(mvHex, out var mv) && mv?.CustomerId != null && targetCustomerIds.Any(c => c.SequenceEqual(mv.CustomerId));
            }).ToList();

            var allowedBatchIds = batches.Select(b => b.BatchId).ToList();
            dailyLines = dailyLines.Where(d => allowedBatchIds.Any(b => b.SequenceEqual(d.BatchId))).ToList();
        }

        if (dailyLines.Count == 0)
            return EmptyWorkbook();

        var extraMaterials = await ReconciliationApprovedSupplementalQuery.LoadMaterialsAsync(context,
            batches.Select(x => x.BatchId).ToList(), start, end, token);
        var extraDailyIds = extraMaterials.Select(x => Convert.ToHexString(x.DailyLineId)).ToHashSet(StringComparer.Ordinal);
        dailyLines = dailyLines.Where(x => x.RequiredQuantity > 0 || extraDailyIds.Contains(Convert.ToHexString(x.DailyLineId))).ToList();
        var netIssues = await new ReconciliationNetIssueProjection(context).LoadByDailyLineIdsAsync(
            dailyLines.Select(line => line.DailyLineId).ToList(),
            token);
        var issueLinesByDailyLineId = netIssues.ToDictionary(
            item => item.Key,
            item => item.Value.NetIssuedQuantity,
            StringComparer.Ordinal);

        var purposeBalances = await ReconciliationSupplementalFulfillmentQuery.GetManyAsync(context, dailyLines, token);

        var ingredientIds = dailyLines.Select(d => d.IngredientId).Distinct(ByteArrayComparer.Instance).ToList();
        var quotations = query.SupplierGroupDemand ? []
            : await context.Supplierquotations.AsNoTracking()
                .Include(sq => sq.Supplier)
                .Where(sq => ingredientIds.Contains(sq.IngredientId))
                .ToListAsync(token);

        (string Name, string? Id, string? Code) ResolveSupplier(byte[] ingredientId, DateOnly serviceDate)
        {
            var candidates = quotations.Where(q => q.IngredientId.SequenceEqual(ingredientId)).ToList();
            var active = candidates.Where(q => q.IsActive != false && q.Supplier.IsActive != false).ToList();
            var matching = active.Where(q =>
                q.EffectiveFrom <= serviceDate
                && (q.EffectiveTo == null || q.EffectiveTo >= serviceDate)).ToList();

            var distinctSuppliers = matching.Select(q => q.Supplier).DistinctBy(supplier => Convert.ToHexString(supplier.SupplierId)).ToList();
            return distinctSuppliers.Count == 1 ? (distinctSuppliers[0].SupplierName, GuidHelper.ToGuidString(distinctSuppliers[0].SupplierId), distinctSuppliers[0].SupplierCode)
                : (distinctSuppliers.Count > 1 ? "Nhiều nhà cung cấp cùng hiệu lực"
                    : candidates.Count == 0 ? "Chưa xác định nhà cung cấp"
                    : active.Count == 0 ? "Nhà cung cấp hoặc báo giá ngừng áp dụng"
                    : "Không có báo giá hiệu lực ngày phục vụ", null, null);
        }

        var detailRows = new List<ReconciliationPreparationDetailRowDto>();

        foreach (var daily in dailyLines)
        {
            var bHex = Convert.ToHexString(daily.BatchId);
            var batch = batches.FirstOrDefault(b => b.BatchId.SequenceEqual(daily.BatchId));
            if (batch is null) continue;

            var mvHex = Convert.ToHexString(batch.MenuVersionId);
            menuVersions.TryGetValue(mvHex, out var menuVersion);

            var resolvedSupplier = query.SupplierGroupDemand
                ? (Name: string.Empty, Id: (string?)null, Code: (string?)null)
                : ResolveSupplier(daily.IngredientId, daily.ServiceDate);
            var supplier = resolvedSupplier.Name;
            var ingredient = daily.BatchLine.Ingredient;
            var groupCode = ingredient.MrxSupplierGroupCode is { } code && MrxSupplierGroups.Labels.ContainsKey(code)
                ? code : null;
            if (!string.IsNullOrWhiteSpace(query.SupplierName) && !string.Equals(supplier, query.SupplierName.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var dailyHex = Convert.ToHexString(daily.DailyLineId);
            var issued = issueLinesByDailyLineId.TryGetValue(dailyHex, out var issVal) ? issVal : (decimal?)null;
            if (query.IsSupplemental == true)
            {
                continue;
            }

            var contributorShifts = daily.BatchLine.Contributors
                .Where(c => c.InvalidatedAt == null
                    && c.DailyLineId != null && c.DailyLineId.SequenceEqual(daily.DailyLineId))
                .Select(c => c.FrozenShiftName)
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Distinct(StringComparer.Ordinal)
                .ToList();
            var shiftName = contributorShifts.Count == 1 ? contributorShifts[0]! : "Cả ngày";

            var balance = purposeBalances.GetValueOrDefault(dailyHex);
            var hasPurpose = balance is { HasPurposeEvidence: true };
            var baselineIssued = hasPurpose && issued.HasValue ? balance!.BaselineIssuedQuantity : issued;
            var remaining = hasPurpose
                ? balance!.BaselineRemainingQuantity
                : Math.Max(0m, DecimalPolicy.RoundQuantity(daily.RequiredQuantity - (issued ?? 0m)));
            var issueStatus = remaining is null ? "ALLOCATION_REQUIRES_REVIEW"
                : ReconciliationDailyIssuePolicy.ResolveLineStatus(daily.RequiredQuantity, baselineIssued, false).QuantityStatus;

            detailRows.Add(new ReconciliationPreparationDetailRowDto(
                menuVersion?.CustomerId is null ? string.Empty : GuidHelper.ToGuidString(menuVersion.CustomerId),
                menuVersion?.Customer?.CustomerCode ?? string.Empty,
                menuVersion?.Customer?.CustomerName ?? "Chưa rõ khách hàng",
                GuidHelper.ToGuidString(daily.BatchId),
                daily.ServiceDate,
                shiftName,
                GuidHelper.ToGuidString(daily.IngredientId),
                daily.BatchLine.Ingredient.IngredientCode,
                daily.BatchLine.Ingredient.IngredientName,
                GuidHelper.ToGuidString(daily.CanonicalUnitId),
                daily.BatchLine.CanonicalUnit.UnitName,
                daily.RequiredQuantity,
                "Xuất ban đầu",
                issueStatus,
                supplier)
            {
                SupplierId = resolvedSupplier.Id,
                SupplierCode = resolvedSupplier.Code,
                PreparationGroupCode = ingredient.PreparationGroupCode,
                MrxSupplierGroup = query.SupplierGroupDemand ? new(groupCode, MrxSupplierGroups.GetLabel(groupCode)) : null,
                RemainingQuantity = remaining,
                UnplannedIssuedQuantity = balance?.UnplannedIssuedQuantity ?? 0m
            });
        }

        if (!query.SupplierGroupDemand && query.IsSupplemental != false)
        {
            var dailyById = dailyLines.ToDictionary(x => Convert.ToHexString(x.DailyLineId), StringComparer.Ordinal);
            foreach (var material in extraMaterials)
            {
                if (!dailyById.TryGetValue(Convert.ToHexString(material.DailyLineId), out var daily)) continue;
                var batch = batches.Single(x => x.BatchId.SequenceEqual(material.BatchId));
                var menuVersion = menuVersions[Convert.ToHexString(batch.MenuVersionId)];
                var supplier = ResolveSupplier(material.IngredientId, daily.ServiceDate);
                if (!string.IsNullOrWhiteSpace(query.SupplierName) && !string.Equals(supplier.Name, query.SupplierName.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
                var materialId = GuidHelper.ToGuidString(material.DemandMaterialId);
                var balance = purposeBalances.GetValueOrDefault(Convert.ToHexString(daily.DailyLineId))?
                    .ExtraDemands.SingleOrDefault(extra => extra.DemandMaterialId == materialId);
                var shifts = material.Contributions.Select(x => x.DemandDish.ShiftName).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
                detailRows.Add(new ReconciliationPreparationDetailRowDto(GuidHelper.ToGuidString(menuVersion.CustomerId),
                    menuVersion.Customer.CustomerCode, menuVersion.Customer.CustomerName, GuidHelper.ToGuidString(batch.BatchId), daily.ServiceDate,
                    string.Join(" / ", shifts), GuidHelper.ToGuidString(material.IngredientId), daily.BatchLine.Ingredient.IngredientCode,
                    daily.BatchLine.Ingredient.IngredientName, GuidHelper.ToGuidString(material.CanonicalUnitId), daily.BatchLine.CanonicalUnit.UnitName,
                    material.RequiredQuantity, "Suất phát sinh đã duyệt", "Nhu cầu đã duyệt", supplier.Name)
                    { SupplementalDemandId = GuidHelper.ToGuidString(material.DemandId), SupplierId = supplier.Id,
                        RemainingQuantity = balance?.RemainingQuantity,
                        SupplierCode = supplier.Code, PreparationGroupCode = daily.BatchLine.Ingredient.PreparationGroupCode });
            }
            var deltaQuery = context.Reconciliationsourcedeltas.AsNoTracking()
                .Include(d => d.DailyLine).ThenInclude(dl => dl!.BatchLine).ThenInclude(bl => bl.Ingredient)
                .Include(d => d.DailyLine).ThenInclude(dl => dl!.BatchLine).ThenInclude(bl => bl.CanonicalUnit)
                .Where(d => d.WorkKind == "SUPPLEMENTAL_ISSUE" && d.DeltaQuantity > 0);

            deltaQuery = deltaQuery.Where(d => d.ServiceDate >= start && d.ServiceDate <= end);

            if (query.BatchIds is not null && query.BatchIds.Count > 0)
            {
                var parsedBatchBytes = query.BatchIds.Select(ReconciliationBatchService.RequiredId).ToList();
                deltaQuery = deltaQuery.Where(d => parsedBatchBytes.Contains(d.BatchId));
            }

            var deltas = await deltaQuery.ToListAsync(token);
            foreach (var delta in deltas)
            {
                var batch = batches.FirstOrDefault(b => b.BatchId.SequenceEqual(delta.BatchId));
                if (batch is null) continue;

                var mvHex = Convert.ToHexString(batch.MenuVersionId);
                menuVersions.TryGetValue(mvHex, out var menuVersion);

                var resolvedSupplier = ResolveSupplier(delta.IngredientId, delta.ServiceDate);
                var supplier = resolvedSupplier.Name;
                if (!string.IsNullOrWhiteSpace(query.SupplierName) && !string.Equals(supplier, query.SupplierName.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var shiftName = "Cả ngày";
                var issueStatus = delta.Status == "RESOLVED" ? "Đã xuất bổ sung" : "Chờ xuất bổ sung";

                detailRows.Add(new ReconciliationPreparationDetailRowDto(
                    menuVersion?.CustomerId is null ? string.Empty : GuidHelper.ToGuidString(menuVersion.CustomerId),
                    menuVersion?.Customer?.CustomerCode ?? string.Empty,
                    menuVersion?.Customer?.CustomerName ?? "Chưa rõ khách hàng",
                    GuidHelper.ToGuidString(delta.BatchId),
                    delta.ServiceDate,
                    shiftName,
                    GuidHelper.ToGuidString(delta.IngredientId),
                    delta.DailyLine?.BatchLine?.Ingredient?.IngredientCode ?? string.Empty,
                    delta.DailyLine?.BatchLine?.Ingredient?.IngredientName ?? "Nguyên liệu",
                    GuidHelper.ToGuidString(delta.CanonicalUnitId),
                    delta.DailyLine?.BatchLine?.CanonicalUnit?.UnitName ?? string.Empty,
                    delta.DeltaQuantity,
                    "Xuất bổ sung",
                    issueStatus,
                    supplier) { SupplierId = resolvedSupplier.Id, SupplierCode = resolvedSupplier.Code, PreparationGroupCode = delta.DailyLine?.BatchLine?.Ingredient?.PreparationGroupCode ?? "UNCLASSIFIED" });
            }
        }

        var menuRows = new List<ReconciliationPreparationMenuRowDto>();
        var customerDefinitionsById = new Dictionary<string, ReconciliationPreparationCustomerColumnDto>(StringComparer.Ordinal);
        static void RegisterCustomer(
            Dictionary<string, ReconciliationPreparationCustomerColumnDto> map,
            string customerId,
            string customerCode,
            string customerName)
        {
            if (string.IsNullOrWhiteSpace(customerId) || string.IsNullOrWhiteSpace(customerCode))
                throw new InvalidOperationException("Thiếu hoặc không khớp định danh khách hàng trong bảng chuẩn bị.");
            if (map.TryGetValue(customerId, out var existing))
            {
                if (!string.Equals(existing.CustomerCode, customerCode, StringComparison.Ordinal) ||
                    !string.Equals(existing.CustomerName, customerName, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException("Thiếu hoặc không khớp định danh khách hàng trong bảng chuẩn bị.");
                }
                return;
            }
            map[customerId] = new ReconciliationPreparationCustomerColumnDto(customerId, customerCode, customerName);
        }

        foreach (var row in detailRows)
            RegisterCustomer(customerDefinitionsById, row.CustomerId, row.CustomerCode, row.CustomerName);

        if (query.IncludeMenus && !query.IsDemandLayout)
        {
            var cooking = new ReconciliationKitchenExportService(context);
            foreach (var batch in batches.OrderBy(item => Convert.ToHexString(item.BatchId), StringComparer.Ordinal))
            {
                var batchId = GuidHelper.ToGuidString(batch.BatchId);
                var document = await cooking.GetAsync(batchId, token)
                    ?? throw new BusinessRuleException("Không tìm thấy nguồn thực đơn đóng băng cho lô đã chọn.");
                var version = menuVersions[Convert.ToHexString(batch.MenuVersionId)];
                if (version.CustomerId is null || version.Customer is null)
                    throw new BusinessRuleException("Thiếu khách hàng nguồn của thực đơn đóng băng.");
                var customerId = GuidHelper.ToGuidString(version.CustomerId);
                RegisterCustomer(customerDefinitionsById, customerId, version.Customer.CustomerCode, version.Customer.CustomerName);
                var dishes = document.Rows.Where(row => row.ServiceDate >= start && row.ServiceDate <= end)
                    .GroupBy(row => new { row.ServiceDate, row.ShiftName, row.MenuVariant, row.DishCode });
                foreach (var dish in dishes)
                {
                    var first = dish.First();
                    if (dish.Any(row => row.Servings != first.Servings || row.DishName != first.DishName))
                        throw new BusinessRuleException("Các đóng góp của món không thống nhất số suất hoặc tên đóng băng.");
                    menuRows.Add(new ReconciliationPreparationMenuRowDto(
                        customerId, version.Customer.CustomerName, batchId,
                        first.ServiceDate, first.ShiftName switch { "Ca sáng" => "Sáng", "Ca chiều" => "Chiều", _ => first.ShiftName },
                        first.MenuVariant, first.DishCode, first.DishName, first.Servings));
                }
            }
        }

        var customerDefinitions = customerDefinitionsById.Values
            .OrderBy(customer => customer.CustomerCode, StringComparer.Ordinal)
            .ThenBy(customer => customer.CustomerId, StringComparer.Ordinal).ToList();
        var customerColumns = customerDefinitions.Select(customer => $"{customer.CustomerCode} · {customer.CustomerName}").ToList();

        var summaryRows = detailRows
            .GroupBy(d => new
            {
                d.SupplierId,
                d.SupplierName,
                PreparationGroup = query.SupplierGroupDemand ? null : d.PreparationGroupCode,
                SupplierGroup = d.MrxSupplierGroup?.Code,
                d.IngredientId,
                d.CanonicalUnitId
            })
            .Select(g =>
            {
                var first = g.First();
                var customerQtys = new Dictionary<string, decimal>(StringComparer.Ordinal);
                foreach (var customer in customerDefinitions)
                    customerQtys[customer.CustomerId] = g.Where(row => row.CustomerId == customer.CustomerId).Sum(row => row.Quantity);

                var totalQty = customerQtys.Values.Sum();
                return new ReconciliationPreparationSummaryRowDto(
                    first.SupplierName,
                    first.IngredientId,
                    first.IngredientCode,
                    first.IngredientName,
                    first.CanonicalUnitId,
                    first.CanonicalUnitName,
                    customerQtys,
                    totalQty)
                {
                    SupplierId = first.SupplierId,
                    SupplierCode = first.SupplierCode,
                    PreparationGroupCode = first.PreparationGroupCode,
                    MrxSupplierGroup = first.MrxSupplierGroup,
                    RemainingQuantity = g.All(row => row.RemainingQuantity.HasValue) ? g.Sum(row => row.RemainingQuantity!.Value) : null,
                    UnplannedIssuedQuantity = g.Sum(row => row.UnplannedIssuedQuantity)
                };
            });
        var orderedSummaryRows = (query.SupplierGroupDemand
            ? summaryRows.OrderBy(row => row.MrxSupplierGroup?.Code is null)
                .ThenBy(row => row.MrxSupplierGroup?.Code, StringComparer.Ordinal)
                .ThenBy(row => row.IngredientCode, StringComparer.Ordinal)
                .ThenBy(row => row.CanonicalUnitId, StringComparer.Ordinal)
            : summaryRows.OrderBy(row => row.SupplierName).ThenBy(row => row.IngredientName)).ToList();

        var summaryTotal = orderedSummaryRows.Sum(s => s.TotalQuantity);
        var detailTotal = detailRows.Sum(d => d.Quantity);

        return new ReconciliationPreparationWorkbookDto(customerColumns, orderedSummaryRows, detailRows, summaryTotal, detailTotal)
        {
            CustomerColumnDefinitions = customerDefinitions,
            ScopeStartDate = start, ScopeEndDate = end,
            MenuRows = menuRows.OrderBy(row => row.CustomerName, StringComparer.Ordinal)
                .ThenBy(row => row.ServiceDate).ThenBy(row => row.ShiftName, StringComparer.Ordinal)
                .ThenBy(row => row.MenuVariant, StringComparer.Ordinal).ThenBy(row => row.DishCode, StringComparer.Ordinal).ToList()
        };
    }

    public async Task<byte[]> ExportWorkbookXlsxAsync(
        ReconciliationPreparationWorkbookQuery query,
        CancellationToken token = default)
    {
        var workbook = await GetWorkbookAsync(query, token);
        return PreparationWorkbookBuilder.BuildXlsx(workbook, query.IncludeMenus, query.SupplierDemand, query.SupplierGroupDemand);
    }

    private void EnsureReconciliationMode()
    {
        if (requestContext is not null && !string.Equals(requestContext.Mode, SystemOperationEligibility.MaterialReconciliation, StringComparison.Ordinal))
        {
            throw new BusinessRuleException("Chuẩn bị nguyên liệu chỉ được thực hiện trong chế độ đối chiếu nguyên liệu.");
        }
    }

    private sealed class ByteArrayComparer : IEqualityComparer<byte[]>
    {
        public static readonly ByteArrayComparer Instance = new();
        public bool Equals(byte[]? x, byte[]? y) => System.Collections.StructuralComparisons.StructuralEqualityComparer.Equals(x, y);
        public int GetHashCode(byte[] obj) => System.Collections.StructuralComparisons.StructuralEqualityComparer.GetHashCode(obj);
    }
}
