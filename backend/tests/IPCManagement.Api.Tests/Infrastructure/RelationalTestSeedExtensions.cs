using IPCManagement.Api.Data;
using IPCManagement.Api.Helpers;
using IPCManagement.Api.Models.Entities;

namespace IPCManagement.Api.Tests.Infrastructure;

public static class RelationalTestSeedExtensions
{
    private static string ShortHex(byte[] id) => Convert.ToHexString(id)[..8];

    public static Role EnsureRole(this IpcManagementContext db, byte[]? roleId = null, string roleCode = "ADMIN", string roleName = "Admin")
    {
        var tracked = db.Roles.Local.FirstOrDefault(r =>
            (roleId is not null && r.RoleId.SequenceEqual(roleId)) ||
            string.Equals(r.RoleCode, roleCode, StringComparison.OrdinalIgnoreCase));
        if (tracked is not null) return tracked;

        if (roleId is not null)
        {
            var persisted = db.Roles.Find(roleId);
            if (persisted is not null) return persisted;
        }

        var existingByCode = db.Roles.FirstOrDefault(r => r.RoleCode == roleCode);
        if (existingByCode is not null) return existingByCode;

        var entity = new Role
        {
            RoleId = roleId ?? GuidHelper.NewId(),
            RoleCode = roleCode,
            RoleName = roleName,
        };
        db.Roles.Add(entity);
        return entity;
    }

    public static User EnsureUser(
        this IpcManagementContext db,
        byte[]? userId = null,
        string? username = null,
        string fullName = "Test User",
        string roleCode = "ADMIN")
    {
        var id = userId ?? GuidHelper.NewId();
        var existing = db.Users.Local.FirstOrDefault(u => u.UserId.SequenceEqual(id)) ?? db.Users.Find(id);
        if (existing is not null) return existing;

        var role = db.EnsureRole(roleCode: roleCode, roleName: roleCode);
        var entity = new User
        {
            UserId = id,
            RoleId = role.RoleId,
            Role = role,
            Username = username ?? $"user_{ShortHex(id)}",
            FullName = fullName,
            PasswordHash = "test-password-hash",
            IsActive = true,
            CreatedAt = DateTime.UtcNow,
        };
        db.Users.Add(entity);
        return entity;
    }

    public static Warehouse EnsureWarehouse(
        this IpcManagementContext db,
        byte[]? warehouseId = null,
        string? code = null,
        string name = "Kho test",
        bool isOperationalActive = false)
    {
        var id = warehouseId ?? GuidHelper.NewId();
        var existing = db.Warehouses.Local.FirstOrDefault(w => w.WarehouseId.SequenceEqual(id)) ?? db.Warehouses.Find(id);
        if (existing is not null) return existing;

        var entity = new Warehouse
        {
            WarehouseId = id,
            WarehouseCode = code ?? $"WH-{ShortHex(id)}",
            WarehouseName = name,
            WarehouseType = "KHAC",
            IsOperationalActive = isOperationalActive,
        };
        db.Warehouses.Add(entity);
        return entity;
    }

    public static Unit EnsureUnit(
        this IpcManagementContext db,
        byte[]? unitId = null,
        string? code = null,
        string name = "Kilogram")
    {
        var id = unitId ?? GuidHelper.NewId();
        var existing = db.Units.Local.FirstOrDefault(u => u.UnitId.SequenceEqual(id))
            ?? db.Units.Find(id)
            ?? (code is not null
                ? db.Units.Local.FirstOrDefault(u => string.Equals(u.UnitCode, code, StringComparison.OrdinalIgnoreCase))
                  ?? db.Units.FirstOrDefault(u => u.UnitCode == code)
                : null);
        if (existing is not null) return existing;

        var resolvedCode = code ?? $"U{ShortHex(id)}";
        var entity = new Unit
        {
            UnitId = id,
            UnitCode = resolvedCode,
            UnitName = name,
            BaseUnitCode = resolvedCode,
            ConvertRateToBase = 1m,
        };
        db.Units.Add(entity);
        return entity;
    }

    public static Customer EnsureCustomer(
        this IpcManagementContext db,
        byte[]? customerId = null,
        string? code = null,
        string name = "Khách hàng test")
    {
        var id = customerId ?? GuidHelper.NewId();
        var existing = db.Customers.Local.FirstOrDefault(c => c.CustomerId.SequenceEqual(id)) ?? db.Customers.Find(id);
        if (existing is not null) return existing;

        var entity = new Customer
        {
            CustomerId = id,
            CustomerCode = code ?? $"C-{ShortHex(id)}",
            CustomerName = name,
            IsActive = true,
        };
        db.Customers.Add(entity);
        return entity;
    }

    public static Ingredient EnsureIngredient(
        this IpcManagementContext db,
        byte[]? ingredientId = null,
        byte[]? unitId = null,
        byte[]? warehouseId = null,
        string? code = null,
        string name = "Nguyên liệu test")
    {
        var id = ingredientId ?? GuidHelper.NewId();
        var existing = db.Ingredients.Local.FirstOrDefault(i => i.IngredientId.SequenceEqual(id)) ?? db.Ingredients.Find(id);
        if (existing is not null) return existing;

        var unit = db.EnsureUnit(unitId);
        var warehouse = db.EnsureWarehouse(warehouseId);
        var entity = new Ingredient
        {
            IngredientId = id,
            IngredientCode = code ?? $"ING-{ShortHex(id)}",
            IngredientName = name,
            UnitId = unit.UnitId,
            Unit = unit,
            WarehouseId = warehouse.WarehouseId,
            Warehouse = warehouse,
            ReferencePrice = 10_000m,
            IsActive = true,
        };
        db.Ingredients.Add(entity);
        return entity;
    }

    public static Dish EnsureDish(this IpcManagementContext db, byte[]? dishId = null, string? code = null, string name = "Món test")
    {
        var id = dishId ?? GuidHelper.NewId();
        var existing = db.Dishes.Local.FirstOrDefault(d => d.DishId.SequenceEqual(id)) ?? db.Dishes.Find(id);
        if (existing is not null) return existing;

        var entity = new Dish
        {
            DishId = id,
            DishCode = code ?? $"D-{ShortHex(id)}",
            DishName = name,
            IsActive = true,
        };
        db.Dishes.Add(entity);
        return entity;
    }

    public static Menu EnsureMenu(this IpcManagementContext db, byte[]? menuId = null, string? code = null, string name = "Menu test")
    {
        var id = menuId ?? GuidHelper.NewId();
        var existing = db.Menus.Local.FirstOrDefault(m => m.MenuId.SequenceEqual(id)) ?? db.Menus.Find(id);
        if (existing is not null) return existing;

        var entity = new Menu
        {
            MenuId = id,
            MenuCode = code ?? $"M-{ShortHex(id)}",
            MenuName = name,
            IsActive = true,
        };
        db.Menus.Add(entity);
        return entity;
    }

    public static MenuVersion EnsureMenuVersion(
        this IpcManagementContext db,
        byte[]? menuVersionId = null,
        byte[]? customerId = null,
        byte[]? createdBy = null,
        DateOnly? weekStartDate = null)
    {
        var id = menuVersionId ?? GuidHelper.NewId();
        var existing = db.Menuversions.Local.FirstOrDefault(v => v.MenuVersionId.SequenceEqual(id)) ?? db.Menuversions.Find(id);
        if (existing is not null) return existing;

        var customer = db.EnsureCustomer(customerId);
        var actor = createdBy is not null ? db.EnsureUser(createdBy) : null;
        var resolvedWeek = weekStartDate ?? new DateOnly(2026, 9, 14);
        var nextVersion = Math.Max(
            db.Menuversions.Local.Where(v => v.CustomerId.SequenceEqual(customer.CustomerId) && v.WeekStartDate == resolvedWeek).Select(v => (int?)v.VersionNo).Max() ?? 0,
            db.Menuversions.Where(v => v.CustomerId == customer.CustomerId && v.WeekStartDate == resolvedWeek).Select(v => (int?)v.VersionNo).Max() ?? 0) + 1;
        var entity = new MenuVersion
        {
            MenuVersionId = id,
            CustomerId = customer.CustomerId,
            Customer = customer,
            WeekStartDate = resolvedWeek,
            VersionNo = nextVersion,
            Status = "PUBLISHED",
            CreatedBy = actor?.UserId,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow,
        };
        db.Menuversions.Add(entity);
        return entity;
    }

    public static QuantityImportBatch EnsureQuantityImportBatch(
        this IpcManagementContext db,
        byte[]? importBatchId = null,
        byte[]? menuVersionId = null,
        byte[]? importedBy = null)
    {
        var id = importBatchId ?? GuidHelper.NewId();
        var existing = db.Quantityimportbatches.Local.FirstOrDefault(b => b.ImportBatchId.SequenceEqual(id))
            ?? db.Quantityimportbatches.Find(id);
        if (existing is not null) return existing;

        if (menuVersionId is not null) db.EnsureMenuVersion(menuVersionId, createdBy: importedBy);
        if (importedBy is not null) db.EnsureUser(importedBy);

        var entity = new QuantityImportBatch
        {
            ImportBatchId = id,
            BatchCode = $"IMP-{ShortHex(id)}",
            SourceType = "EXCEL",
            ImportedBy = importedBy,
            ImportedAt = DateTime.UtcNow,
            Status = "CONFIRMED",
            MenuVersionId = menuVersionId,
        };
        db.Quantityimportbatches.Add(entity);
        return entity;
    }

    public static CustomerWeekMenuTier EnsureCustomerWeekMenuTier(
        this IpcManagementContext db,
        byte[] customerId,
        DateOnly weekStartDate,
        decimal priceTierAmount = 25_000m)
    {
        var existing = db.Customerweekmenutiers.Local.FirstOrDefault(t =>
                t.CustomerId.SequenceEqual(customerId) && t.WeekStartDate == weekStartDate)
            ?? db.Customerweekmenutiers.FirstOrDefault(t =>
                t.CustomerId == customerId && t.WeekStartDate == weekStartDate);
        if (existing is not null) return existing;

        var entity = new CustomerWeekMenuTier
        {
            TierId = GuidHelper.NewId(),
            CustomerId = customerId,
            WeekStartDate = weekStartDate,
            PriceTierAmount = priceTierAmount,
            CreatedAt = DateTime.UtcNow,
        };
        db.Customerweekmenutiers.Add(entity);
        return entity;
    }

    public static MenuSchedule EnsureMenuSchedule(
        this IpcManagementContext db,
        byte[]? menuScheduleId = null,
        byte[]? customerId = null,
        byte[]? menuVersionId = null,
        DateOnly? serviceDate = null)
    {
        var id = menuScheduleId ?? GuidHelper.NewId();
        var existing = db.Menuschedules.Local.FirstOrDefault(s => s.MenuScheduleId.SequenceEqual(id))
            ?? db.Menuschedules.Find(id);
        if (existing is not null) return existing;

        var version = db.EnsureMenuVersion(menuVersionId, customerId, weekStartDate: serviceDate ?? new DateOnly(2026, 9, 14));
        db.EnsureCustomerWeekMenuTier(version.CustomerId, version.WeekStartDate);
        var day = serviceDate ?? version.WeekStartDate;
        if (menuScheduleId is null)
        {
            var byScope = db.Menuschedules.Local.FirstOrDefault(s =>
                s.CustomerId.SequenceEqual(version.CustomerId)
                && s.ServiceDate == day
                && s.ShiftName == "MORNING")
                ?? db.Menuschedules.FirstOrDefault(s =>
                s.CustomerId == version.CustomerId
                && s.ServiceDate == day
                && s.ShiftName == "MORNING");
            if (byScope is not null) return byScope;
        }
        var menu = db.EnsureMenu();
        var entity = new MenuSchedule
        {
            MenuScheduleId = id,
            CustomerId = version.CustomerId,
            MenuId = menu.MenuId,
            Menu = menu,
            MenuVersionId = version.MenuVersionId,
            MenuVersion = version,
            WeekStartDate = version.WeekStartDate,
            ServiceDate = day,
            ShiftName = "MORNING",
            MenuPrice = 25_000m,
            BomRatePercent = 100m,
            Status = "ACTIVE",
        };
        db.Menuschedules.Add(entity);
        return entity;
    }

    public static MealQuantityPlanLine EnsureMealQuantityPlanLine(
        this IpcManagementContext db,
        byte[]? planLineId = null,
        byte[]? customerId = null,
        byte[]? menuScheduleId = null,
        byte[]? menuVersionId = null)
    {
        var id = planLineId ?? GuidHelper.NewId();
        var existing = db.Mealquantityplanlines.Local.FirstOrDefault(l => l.QuantityPlanLineId.SequenceEqual(id))
            ?? db.Mealquantityplanlines.Find(id);
        if (existing is not null) return existing;

        var schedule = db.EnsureMenuSchedule(menuScheduleId, customerId, menuVersionId);
        var plan = new MealQuantityPlan
        {
            QuantityPlanId = GuidHelper.NewId(),
            PlanCode = $"MQP-{ShortHex(id)}",
            ServiceDate = schedule.ServiceDate,
            Status = "COMPLETED",
            ConfirmationTime = new TimeOnly(9, 0),
        };
        db.Mealquantityplans.Add(plan);
        var entity = new MealQuantityPlanLine
        {
            QuantityPlanLineId = id,
            QuantityPlanId = plan.QuantityPlanId,
            QuantityPlan = plan,
            MenuScheduleId = schedule.MenuScheduleId,
            MenuSchedule = schedule,
            CustomerId = schedule.CustomerId,
            MenuId = schedule.MenuId,
            ShiftName = schedule.ShiftName,
            ForecastServings = 10,
            ConfirmedServings = 10,
            FinalServings = 10,
        };
        db.Mealquantityplanlines.Add(entity);
        return entity;
    }

    public static DishBom EnsureDishBom(
        this IpcManagementContext db,
        byte[]? bomId = null,
        byte[]? dishId = null,
        byte[]? ingredientId = null,
        byte[]? unitId = null)
    {
        var id = bomId ?? GuidHelper.NewId();
        var existing = db.Dishboms.Local.FirstOrDefault(b => b.BomId.SequenceEqual(id)) ?? db.Dishboms.Find(id);
        if (existing is not null) return existing;

        var dish = db.EnsureDish(dishId);
        var ingredient = db.EnsureIngredient(ingredientId, unitId);
        var entity = new DishBom
        {
            BomId = id,
            DishId = dish.DishId,
            Dish = dish,
            IngredientId = ingredient.IngredientId,
            Ingredient = ingredient,
            UnitId = ingredient.UnitId,
            PriceTierAmount = 25_000m,
            GrossQtyPerServing = 0.1m,
            WasteRatePercent = 0m,
            BomStatus = "PUBLISHED",
            EffectiveFrom = new DateOnly(2026, 1, 1),
        };
        db.Dishboms.Add(entity);
        return entity;
    }

    public static ProductionPlan EnsureProductionPlan(
        this IpcManagementContext db,
        byte[]? planId = null,
        byte[]? createdBy = null,
        DateOnly? planDate = null,
        byte[]? customerId = null,
        byte[]? menuVersionId = null)
    {
        var id = planId ?? GuidHelper.NewId();
        var existing = db.Productionplans.Local.FirstOrDefault(p => p.PlanId.SequenceEqual(id))
            ?? db.Productionplans.Find(id);
        if (existing is not null) return existing;

        var actor = db.EnsureUser(createdBy);
        var entity = new ProductionPlan
        {
            PlanId = id,
            PlanCode = $"PP-{ShortHex(id)}",
            PlanDate = planDate ?? new DateOnly(2026, 7, 20),
            CustomerId = customerId,
            MenuVersionId = menuVersionId,
            Status = "CREATED",
            CreatedBy = actor.UserId,
        };
        db.Productionplans.Add(entity);
        return entity;
    }

    public static MaterialRequest EnsureMaterialRequest(
        this IpcManagementContext db,
        byte[]? requestId = null,
        byte[]? createdBy = null,
        DateOnly? requestDate = null,
        byte[]? planId = null,
        string requestScope = "FULLDAY",
        string status = "EXPORTED")
    {
        var id = requestId ?? GuidHelper.NewId();
        var existing = db.Materialrequests.Local.FirstOrDefault(r => r.RequestId.SequenceEqual(id))
            ?? db.Materialrequests.Find(id);
        if (existing is not null) return existing;

        var actor = db.EnsureUser(createdBy);
        var date = requestDate ?? new DateOnly(2026, 7, 20);
        var plan = db.EnsureProductionPlan(planId, actor.UserId, date);
        var entity = new MaterialRequest
        {
            RequestId = id,
            RequestCode = $"MR-{ShortHex(id)}",
            PlanId = plan.PlanId,
            RequestDate = date,
            RequestScope = requestScope,
            Status = status,
            CreatedBy = actor.UserId,
        };
        db.Materialrequests.Add(entity);
        return entity;
    }

    public static ProductionPlanLine EnsureProductionPlanLine(
        this IpcManagementContext db,
        byte[]? planLineId = null,
        byte[]? planId = null,
        byte[]? customerId = null,
        byte[]? menuId = null,
        byte[]? dishId = null,
        byte[]? quantityPlanLineId = null,
        string shiftName = "MORNING")
    {
        var id = planLineId ?? GuidHelper.NewId();
        var existing = db.Productionplanlines.Local.FirstOrDefault(l => l.PlanLineId.SequenceEqual(id))
            ?? db.Productionplanlines.Find(id);
        if (existing is not null) return existing;

        var plan = db.EnsureProductionPlan(planId, customerId: customerId);
        var customer = db.EnsureCustomer(customerId ?? plan.CustomerId);
        var menu = db.EnsureMenu(menuId);
        var dish = db.EnsureDish(dishId);
        var qtyLine = db.EnsureMealQuantityPlanLine(quantityPlanLineId, customer.CustomerId);
        var entity = new ProductionPlanLine
        {
            PlanLineId = id,
            PlanId = plan.PlanId,
            QuantityPlanLineId = qtyLine.QuantityPlanLineId,
            CustomerId = customer.CustomerId,
            MenuId = menu.MenuId,
            DishId = dish.DishId,
            ShiftName = shiftName,
            TotalServings = 100,
        };
        db.Productionplanlines.Add(entity);
        return entity;
    }

    public static MaterialRequestLine EnsureMaterialRequestLine(
        this IpcManagementContext db,
        byte[]? requestLineId = null,
        byte[]? requestId = null,
        byte[]? planLineId = null,
        byte[]? ingredientId = null,
        byte[]? unitId = null)
    {
        var id = requestLineId ?? GuidHelper.NewId();
        var existing = db.Materialrequestlines.Local.FirstOrDefault(l => l.RequestLineId.SequenceEqual(id))
            ?? db.Materialrequestlines.Find(id);
        if (existing is not null) return existing;

        var request = db.EnsureMaterialRequest(requestId);
        var planLine = db.EnsureProductionPlanLine(planLineId, request.PlanId);
        var unit = db.EnsureUnit(unitId);
        var ingredient = db.EnsureIngredient(ingredientId, unit.UnitId);
        var entity = new MaterialRequestLine
        {
            RequestLineId = id,
            RequestId = request.RequestId,
            PlanLineId = planLine.PlanLineId,
            IngredientId = ingredient.IngredientId,
            UnitId = unit.UnitId,
            TotalServings = 100,
            GrossQtyPerServing = 0.1m,
            BomRatePercent = 100m,
            AppliedPortionRatePercent = 100m,
            TotalRequiredQty = 10m,
            CurrentStockQty = 0m,
            SuggestedPurchaseQty = 0m,
        };
        db.Materialrequestlines.Add(entity);
        return entity;
    }

    public static (MenuVersion MenuVersion, QuantityImportBatch ImportBatch) EnsureReconciliationBatchParents(
        this IpcManagementContext db,
        byte[]? actorId = null,
        DateOnly? weekStartDate = null)
    {
        var actor = db.EnsureUser(actorId);
        var mv = db.EnsureMenuVersion(createdBy: actor.UserId, weekStartDate: weekStartDate);
        var ib = db.EnsureQuantityImportBatch(menuVersionId: mv.MenuVersionId, importedBy: actor.UserId);
        return (mv, ib);
    }
}
