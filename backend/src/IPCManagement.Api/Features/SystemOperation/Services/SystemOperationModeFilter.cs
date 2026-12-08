using System.Collections.Concurrent;
using System.Reflection;
using IPCManagement.Api.Data.Transactions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;

namespace IPCManagement.Api.Features.SystemOperation.Services;

// Action filters run only after authentication and authorization have produced
// their canonical 401/403 result. Mode eligibility is deliberately third.
public sealed class SystemOperationModeFilter(SystemOperationModeGuard guard, SystemOperationRequestContext requestContext) : IAsyncActionFilter
{
    private readonly record struct ActionModeMetadata(OperationDisposition Disposition, string OperationKey);
    private static readonly ConcurrentDictionary<(Type ControllerType, MethodInfo Method), ActionModeMetadata> MetadataCache = new();

    private static ActionModeMetadata ResolveMetadata(ControllerActionDescriptor action)
    {
        var key = (action.ControllerTypeInfo.AsType(), action.MethodInfo);
        return MetadataCache.GetOrAdd(key, static (_, descriptor) =>
        {
            var explicitMetadata = descriptor.MethodInfo.GetCustomAttributes(true).OfType<SystemOperationAttribute>().FirstOrDefault()
                ?? descriptor.ControllerTypeInfo.GetCustomAttributes(true).OfType<SystemOperationAttribute>().FirstOrDefault();
            var neutral = descriptor.MethodInfo.IsDefined(typeof(SystemOperationNeutralAttribute), true)
                || descriptor.ControllerTypeInfo.IsDefined(typeof(SystemOperationNeutralAttribute), true);
            var controller = descriptor.ControllerName;
            var disposition = neutral ? OperationDisposition.Neutral : explicitMetadata?.Disposition ?? SystemOperationEligibility.Classify(controller, descriptor.ActionName);
            var operationKey = explicitMetadata?.OperationKey ?? SystemOperationEligibility.OperationKey(controller, descriptor.ActionName);
            return new ActionModeMetadata(disposition, operationKey);
        }, action);
    }

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        if (context.ActionDescriptor is not ControllerActionDescriptor action)
        {
            await next();
            return;
        }
        var metadata = ResolveMetadata(action);
        var disposition = metadata.Disposition;
        if (disposition == OperationDisposition.Neutral)
        {
            await next();
            return;
        }

        try
        {
            var httpMethod = context.HttpContext.Request.Method;
            var isReadOnlyRequest = HttpMethods.IsGet(httpMethod) || HttpMethods.IsHead(httpMethod);
            var snapshot = isReadOnlyRequest
                ? await guard.ReadForReadRequestAsync(context.HttpContext.RequestAborted)
                : await guard.ReadRequiredAsync(context.HttpContext.RequestAborted);
            if (!SystemOperationEligibility.IsAllowed(snapshot.Mode, disposition))
            {
                var message = disposition == OperationDisposition.ReconciliationOnly
                    ? "Chức năng này chỉ sử dụng trong chế độ Đối chiếu nguyên liệu."
                    : "Chức năng này không sử dụng trong chế độ Đối chiếu nguyên liệu.";
                context.Result = new ObjectResult(new { success = false, code = "MODE_UNAVAILABLE", message }) { StatusCode = StatusCodes.Status409Conflict };
                return;
            }
            requestContext.Mode = snapshot.Mode;
            requestContext.OperationKey = metadata.OperationKey;
            requestContext.ExpectedModeVersion = snapshot.Version;
            requestContext.Disposition = disposition;
        }
        catch (SystemOperationAuthorityException exception)
        {
            context.Result = new ObjectResult(new { success = false, code = "MODE_AUTHORITY_INVALID", message = exception.Message }) { StatusCode = StatusCodes.Status503ServiceUnavailable };
            return;
        }

        await next();
    }
}
