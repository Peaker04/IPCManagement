using IPCManagement.Api.Models.Entities;
using IPCManagement.Api.Features.Inventory.Contracts;

namespace IPCManagement.Api.Data.Repositories;

public interface IInventoryReturnRepository : IGenericRepository<InventoryReturn>
{
    Task<(IEnumerable<InventoryReturn> Items, int TotalCount)> GetPagedAsync(InventoryReturnFilterRequestDto request, string? requiredSourceFamily = null);
    Task<InventoryReturn?> GetByIdWithLinesAsync(byte[] id);
    Task<Dictionary<string, decimal>> GetReturnedQuantitiesByIssueAsync(byte[] issueId);
    Task<Dictionary<string, decimal>> GetReturnedQuantitiesBySourceIssueLineAsync(byte[] issueId);
}
