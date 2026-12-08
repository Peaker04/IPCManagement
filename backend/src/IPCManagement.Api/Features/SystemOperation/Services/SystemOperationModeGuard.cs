using IPCManagement.Api.Data;
using IPCManagement.Api.Exceptions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace IPCManagement.Api.Features.SystemOperation.Services;

public sealed class SystemOperationModeGuard(IpcManagementContext context, IMemoryCache? cache = null)
{
    private const string ReadCacheKey = "system-operation-mode:snapshot";
    private static readonly TimeSpan ReadCacheTtl = TimeSpan.FromSeconds(3);

    public async Task<SystemOperationSnapshot> ReadRequiredAsync(CancellationToken cancellationToken = default)
    {
        var rows = await context.Systemoperationmodes.AsNoTracking().OrderBy(x => x.Id).Take(2).ToListAsync(cancellationToken);
        if (rows.Count != 1 || rows[0].Id != 1 || rows[0].Version < 1 || !SystemOperationEligibility.IsValidMode(rows[0].Mode))
            throw new SystemOperationAuthorityException("Cấu hình chế độ vận hành không hợp lệ.");
        var row = rows[0];
        return new(row.Mode, row.Version, row.UpdatedAt);
    }

    public async Task<SystemOperationSnapshot> ReadForReadRequestAsync(CancellationToken cancellationToken = default)
    {
        if (cache is not null && cache.TryGetValue(ReadCacheKey, out SystemOperationSnapshot? cached) && cached is not null)
        {
            return cached;
        }

        var snapshot = await ReadRequiredAsync(cancellationToken);
        cache?.Set(ReadCacheKey, snapshot, ReadCacheTtl);
        return snapshot;
    }

    public void InvalidateCache() => InvalidateCache(cache);

    public static void InvalidateCache(IMemoryCache? memoryCache) => memoryCache?.Remove(ReadCacheKey);

    public async Task ValidateAsync(string operationKey, long expectedVersion, OperationDisposition disposition, CancellationToken cancellationToken = default)
    {
        var snapshot = await ReadRequiredAsync(cancellationToken);
        if (snapshot.Version != expectedVersion)
            throw new SystemOperationConflictException("Chế độ vận hành đã thay đổi. Vui lòng tải lại và kiểm tra thao tác.");
        if (!SystemOperationEligibility.IsAllowed(snapshot.Mode, disposition))
            throw new SystemOperationUnavailableException("Chức năng này không sử dụng trong chế độ Đối chiếu nguyên liệu.");
    }
}

public sealed record SystemOperationSnapshot(string Mode, long Version, DateTime UpdatedAt);
public sealed class SystemOperationAuthorityException(string message) : InvalidOperationException(message);
public sealed class SystemOperationConflictException(string message) : InvalidOperationException(message);
