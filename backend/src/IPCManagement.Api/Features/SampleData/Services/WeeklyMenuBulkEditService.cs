using IPCManagement.Api.Data;
using IPCManagement.Api.Data.Transactions;
using IPCManagement.Api.Features.Coordination.Contracts;
using IPCManagement.Api.Features.Coordination.Services;
using IPCManagement.Api.Features.SampleData.Contracts;
using IPCManagement.Api.Features.SystemOperation.Services;
using IPCManagement.Api.Helpers;
using IPCManagement.Api.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace IPCManagement.Api.Features.SampleData.Services;

internal sealed class WeeklyMenuBulkEditService(
    IpcManagementContext context,
    IEfTransactionRunner transactionRunner,
    SystemOperationRequestContext? requestContext = null) : IWeeklyMenuBulkEditService
{
    public async Task<(bool Success, string Message, List<string> Warnings)> BulkUpdateWeeklyMenuAsync(
        BulkUpdateWeeklyMenuRequest request,
        string? actorUserId,
        CancellationToken cancellationToken = default)
    {
        var customerBytes = GuidHelper.ParseGuidString(request.CustomerId);
        var actorBytes = GuidHelper.ParseGuidString(actorUserId);
        if (customerBytes is null)
        {
            return (false, "ID khách hàng không hợp lệ.", []);
        }

        var warnings = new List<string>();
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        try
        {
            return await transactionRunner.ExecuteAsync(
                async token =>
                {
                    foreach (var slot in request.Slots)
                    {
                        var dishBytes = GuidHelper.ParseGuidString(slot.DishId);
                        if (dishBytes is null)
                        {
                            return (false, $"ID món ăn không hợp lệ: {slot.DishId}", []);
                        }

                        var dish = await context.Dishes
                            .AsNoTracking()
                            .FirstOrDefaultAsync(
                                item => item.DishId.SequenceEqual(dishBytes),
                                        token);
                        if (dish is null)
                        {
                            return (false, $"Món ăn với ID {slot.DishId} không tồn tại trong hệ thống.", []);
                        }

                        var hasActiveBom = await context.Dishboms.AnyAsync(
                            bom =>
                                bom.DishId.SequenceEqual(dishBytes) &&
                                (bom.EffectiveTo == null || bom.EffectiveTo >= today),
                                token);
                        if (!hasActiveBom)
                        {
                            var warning = $"Món '{dish.DishName}' chưa được cấu hình định lượng (BOM).";
                            if (!warnings.Contains(warning))
                            {
                                warnings.Add(warning);
                            }
                        }

                        var dbShiftName = MenuSchedulePolicy.NormalizeShiftName(slot.ShiftName)
                            ?? (string.Equals(slot.ShiftName, "Ca Sáng", StringComparison.OrdinalIgnoreCase)
                                || string.Equals(slot.ShiftName, "Ca sáng", StringComparison.OrdinalIgnoreCase)
                                || string.Equals(slot.ShiftName, "MORNING", StringComparison.OrdinalIgnoreCase)
                                    ? "MORNING"
                                    : "AFTERNOON");
                        if (string.Equals(
                                requestContext?.Mode,
                                SystemOperationEligibility.MaterialReconciliation,
                                StringComparison.Ordinal))
                        {
                            ServiceCalendar.EnsureServiceDay(slot.ServiceDate);
                        }
                        var schedule = await context.Menuschedules
                            .Include(item => item.Menu)
                                .ThenInclude(menu => menu.Menuitems)
                            .FirstOrDefaultAsync(
                                item =>
                                    item.CustomerId.SequenceEqual(customerBytes) &&
                                    item.ServiceDate == slot.ServiceDate &&
                                    item.ShiftName == dbShiftName,
                                        token);
                        if (schedule is null)
                        {
                            return (false,
                                $"Không tìm thấy lịch thực đơn cho ngày {slot.ServiceDate:dd/MM/yyyy} {slot.ShiftName}. Vui lòng import thực đơn Excel trước.",
                                []);
                        }

                        if (string.Equals(
                                requestContext?.Mode,
                                SystemOperationEligibility.MaterialReconciliation,
                                StringComparison.Ordinal) &&
                            await MrxReconBatchGuard.AnyBatchAsync(context, schedule.WeekStartDate, customerBytes, token))
                        {
                            return (false, MrxReconBatchGuard.BatchExistsMessage, []);
                        }

                        if (!string.Equals(schedule.Status, "DRAFT", StringComparison.OrdinalIgnoreCase))
                        {
                            return (false,
                                $"Không thể chỉnh sửa thực đơn vì lịch ngày {slot.ServiceDate:dd/MM/yyyy} {slot.ShiftName} đã ở trạng thái {schedule.Status}.",
                                []);
                        }

                        var variantKey = slot.SlotType.Contains("Vegetarian", StringComparison.OrdinalIgnoreCase)
                            ? "vegetarian"
                            : "savory";
                        var dishSlot = slot.SlotType.Contains('-')
                            ? slot.SlotType
                            : $"{variantKey}-main";
                        var menuItem = schedule.Menu.Menuitems.FirstOrDefault(item => item.DishSlot == dishSlot);
                        if (menuItem is not null)
                        {
                            var previousDishId = menuItem.DishId;
                            menuItem.DishId = dishBytes;
                            context.Menuitems.Update(menuItem);
                            if (actorBytes is not null && !previousDishId.SequenceEqual(dishBytes))
                            {
                                context.Auditlogs.Add(new AuditLog
                                {
                                    AuditId = GuidHelper.NewId(), ChangedAt = DateTime.UtcNow, ChangedBy = actorBytes,
                                    BusinessArea = "MenuVersion", EntityName = nameof(MenuItem), EntityId = schedule.MenuScheduleId,
                                    FieldName = nameof(MenuItem.DishId), OldValue = GuidHelper.ToGuidString(previousDishId),
                                    NewValue = GuidHelper.ToGuidString(dishBytes), Reason = "Điều chỉnh món trong kế hoạch tuần"
                                });
                            }
                        }
                        else
                        {
                            var insertedItem = new MenuItem
                            {
                                MenuItemId = GuidHelper.NewId(),
                                MenuId = schedule.Menu.MenuId,
                                DishId = dishBytes,
                                DishSlot = dishSlot,
                                DisplayOrder = schedule.Menu.Menuitems.Count + 1
                            };
                            await context.Menuitems.AddAsync(insertedItem, token);
                            if (actorBytes is not null)
                            {
                                context.Auditlogs.Add(new AuditLog
                                {
                                    AuditId = GuidHelper.NewId(), ChangedAt = DateTime.UtcNow, ChangedBy = actorBytes,
                                    BusinessArea = "MenuVersion", EntityName = nameof(MenuItem), EntityId = schedule.MenuScheduleId,
                                    FieldName = nameof(MenuItem.DishId), OldValue = null,
                                    NewValue = GuidHelper.ToGuidString(dishBytes), Reason = "Thêm món vào kế hoạch tuần"
                                });
                            }
                        }
                    }

                    await context.SaveChangesAsync(token);
                    return (true, "Đã lưu thực đơn chỉnh sửa thành công.", warnings);
                },
                async token =>
                {
                    foreach (var slot in request.Slots)
                    {
                        var dishId = GuidHelper.ParseGuidString(slot.DishId);
                        if (dishId is null)
                        {
                            return false;
                        }

                        var shiftName = MenuSchedulePolicy.NormalizeShiftName(slot.ShiftName)
                            ?? (slot.ShiftName.Equals("Ca Sáng", StringComparison.OrdinalIgnoreCase)
                                || slot.ShiftName.Equals("Ca sáng", StringComparison.OrdinalIgnoreCase)
                                || slot.ShiftName.Equals("MORNING", StringComparison.OrdinalIgnoreCase)
                                ? "MORNING"
                                : "AFTERNOON");
                        var dishSlot = slot.SlotType.Contains('-')
                            ? slot.SlotType
                            : (slot.SlotType.Contains("Vegetarian", StringComparison.OrdinalIgnoreCase)
                                ? "vegetarian-main"
                                : "savory-main");
                        var persisted = await context.Menuschedules
                            .AsNoTracking()
                            .Where(schedule =>
                                schedule.CustomerId == customerBytes &&
                                schedule.ServiceDate == slot.ServiceDate &&
                                schedule.ShiftName == shiftName)
                            .SelectMany(schedule => schedule.Menu.Menuitems)
                            .AnyAsync(
                                item => item.DishSlot == dishSlot && item.DishId == dishId,
                                token);
                        if (!persisted)
                        {
                            return false;
                        }
                    }

                    return true;
                },
                cancellationToken: cancellationToken);
        }
        catch (SystemOperationConflictException)
        {
            throw;
        }
        catch (Exception ex) when (ex is ArgumentException or Exceptions.BusinessRuleException)
        {
            return (false, ex.Message, []);
        }
        catch (Exception ex)
        {
            return (false, $"Lỗi hệ thống khi lưu thực đơn: {ex.Message}", []);
        }
    }
}
