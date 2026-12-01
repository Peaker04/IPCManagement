using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using IPCManagement.Api.Data;
using IPCManagement.Api.Data.Repositories;
using IPCManagement.Api.Data.Transactions;
using IPCManagement.Api.Helpers;
using IPCManagement.Api.Models.Entities;
using NSubstitute;
using Xunit;
using IPCManagement.Api.Features.Inventory.Contracts;
using IPCManagement.Api.Features.Inventory.Services;

namespace IPCManagement.Api.Tests;

public class InventoryReceiptServiceTests
{
    private readonly IInventoryReceiptRepository _receiptRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IStockLedgerService _stockLedgerService;
    private readonly ImmediateTransactionRunner _transactionRunner;
    private readonly IOperationalWarehouseResolver _operationalWarehouseResolver;
    private readonly InventoryReceiptService _service;

    public InventoryReceiptServiceTests()
    {
        _receiptRepository = Substitute.For<IInventoryReceiptRepository>();
        _unitOfWork = Substitute.For<IUnitOfWork>();
        _stockLedgerService = Substitute.For<IStockLedgerService>();
        _transactionRunner = new ImmediateTransactionRunner();
        _operationalWarehouseResolver = Substitute.For<IOperationalWarehouseResolver>();

        _service = new InventoryReceiptService(
            _receiptRepository,
            _unitOfWork,
            _stockLedgerService,
            _transactionRunner,
            _operationalWarehouseResolver);
    }

    [Fact]
    public async Task GetPagedAsync_Should_ForwardPurchaseOrderPredicateBeforeRepositoryPagination()
    {
        var request = new InventoryReceiptFilterRequestDto
        {
            PageNumber = 3,
            PageSize = 20,
            PurchaseOrderOnly = true,
            PurchaseOrderId = "purchase-order-1"
        };
        _receiptRepository.GetPagedAsync(request)
            .Returns((Array.Empty<InventoryReceipt>(), 0));

        await _service.GetPagedAsync(request);

        await _receiptRepository.Received(1).GetPagedAsync(Arg.Is<InventoryReceiptFilterRequestDto>(value =>
            value.PageNumber == 3 && value.PageSize == 20 && value.PurchaseOrderOnly && value.PurchaseOrderId == "purchase-order-1"));
    }

    [Fact]
    public async Task CreateAsync_Should_CreateReceipt_UpdateCurrentStock_And_CommitTransaction()
    {
        // Arrange
        var userId = Guid.NewGuid().ToString();
        var warehouseId = Guid.NewGuid().ToString();
        _operationalWarehouseResolver.ResolveAsync(Arg.Any<CancellationToken>())
            .Returns(GuidHelper.ParseGuidString(warehouseId)!);
        var supplierId = Guid.NewGuid().ToString();
        var ingredientId = Guid.NewGuid().ToString();
        var unitId = Guid.NewGuid().ToString();

        var dto = new CreateInventoryReceiptRequest
        {
            ReceiptDate = DateOnly.FromDateTime(DateTime.UtcNow),
            SupplierId = supplierId,
            WarehouseId = warehouseId,
            Lines = new List<CreateInventoryReceiptLineRequest>
            {
                new()
                {
                    IngredientId = ingredientId,
                    Quantity = 10,
                    UnitId = unitId,
                    UnitPrice = 1000
                }
            }
        };

        // Act
        var result = await _service.CreateAsync(dto, userId);

        // Assert
        result.Should().NotBeNull();
        result!.ReceiptCode.Should().StartWith("RCP-");

        // Verify receipt is added
        _receiptRepository.Received(1).Add(Arg.Is<InventoryReceipt>(r =>
            r.WarehouseId != null &&
            r.SupplierId != null &&
            r.Inventoryreceiptlines.Count == 1));

        // Verify stock ledger service is called to add stock
        await _stockLedgerService.Received(1).AddStockAsync(
            Arg.Any<byte[]>(),
            Arg.Any<byte[]>(),
            Arg.Any<byte[]>(),
            10,
            "RECEIPT",
            "inventoryreceipts",
            Arg.Any<byte[]>(),
            Arg.Any<byte[]>(),
            "Nhập kho mua hàng",
            Arg.Any<string>());

        // Verify UnitOfWork saved changes and transaction committed
        await _unitOfWork.Received(1).SaveChangesAsync();
        _transactionRunner.ExecutionCount.Should().Be(1);
    }

    private IpcManagementContext CreateInMemoryContext()
    {
        var connection = new Microsoft.Data.Sqlite.SqliteConnection("DataSource=:memory:");
        connection.Open();

        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE purchaserequests (
                purchaseRequestId BLOB PRIMARY KEY,
                purchaseRequestCode TEXT,
                requestDate TEXT,
                purchaseForDate TEXT,
                shiftName TEXT,
                status TEXT,
                createdBy BLOB,
                approvedBy BLOB,
                approvedAt TEXT
            );

            CREATE TABLE purchaserequestlines (
                purchaseRequestLineId BLOB PRIMARY KEY,
                purchaseRequestId BLOB,
                materialRequestLineId BLOB,
                ingredientId BLOB,
                supplierId BLOB,
                isLegacySupplierSnapshot INTEGER NOT NULL DEFAULT 0,
                unitId BLOB,
                requiredQty REAL,
                currentStockQty REAL,
                purchaseQty REAL,
                estimatedUnitPrice REAL,
                expectedDeliveryDate TEXT,
                note TEXT
            );

            CREATE TABLE inventoryreceipts (
                receiptId BLOB PRIMARY KEY,
                receiptCode TEXT,
                receiptDate TEXT,
                warehouseId BLOB,
                supplierId BLOB,
                purchaseRequestId BLOB,
                purchaseOrderId BLOB,
                createdBy BLOB,
                createdAt TEXT,
                status TEXT NOT NULL DEFAULT 'DRAFT',
                qualityStatus TEXT NOT NULL DEFAULT 'PENDING_INSPECTION',
                concurrencyVersion INTEGER NOT NULL DEFAULT 0,
                qualityCheckedBy BLOB,
                qualityCheckedAt TEXT,
                managerApprovedBy BLOB,
                managerApprovedAt TEXT,
                managerApprovalReason TEXT,
                postedBy BLOB,
                postedAt TEXT,
                rejectedBy BLOB,
                rejectedAt TEXT,
                rejectionReason TEXT
            );

            CREATE TABLE inventoryreceiptlines (
                receiptLineId BLOB PRIMARY KEY,
                receiptId BLOB,
                purchaseRequestLineId BLOB,
                ingredientId BLOB,
                unitId BLOB,
                quantity REAL,
                unitPrice REAL,
                amount REAL,
                lotNumber TEXT,
                manufactureDate TEXT,
                expiredDate TEXT,
                packageQuantitySnapshot REAL,
                packageBaseUnitIdSnapshot BLOB,
                packagePolicyVersionSnapshot TEXT,
                acceptedQuantity REAL,
                rejectedQuantity REAL,
                qualityReason TEXT
            );

            CREATE TABLE auditlogs (
                auditId BLOB PRIMARY KEY,
                changedAt TEXT, mrxSupplierGroupChangedAt TEXT NULL,
                changedBy BLOB,
                businessArea TEXT,
                entityName TEXT,
                entityId BLOB,
                fieldName TEXT,
                oldValue TEXT,
                newValue TEXT,
                reason TEXT,
                correlationId TEXT
            );
        """;
        command.ExecuteNonQuery();

        var options = new Microsoft.EntityFrameworkCore.DbContextOptionsBuilder<IpcManagementContext>()
            .UseSqlite(connection)
            .Options;
        var context = new IpcManagementContext(options);
        return context;
    }

    [Fact]
    public async Task CreateFromPurchaseRequestAsync_Should_Throw_When_ContextIsNull()
    {
        var dto = new CreateInventoryReceiptFromPurchaseRequest();
        var action = () => _service.CreateFromPurchaseRequestAsync(dto, Guid.NewGuid().ToString());
        await action.Should().ThrowAsync<InvalidOperationException>().WithMessage("Chưa cấu hình dữ liệu để nhập kho từ phiếu mua.");
    }

    [Fact]
    public async Task CreateFromPurchaseRequestAsync_Should_Throw_When_PurchaseRequest_NotFound()
    {
        using var context = CreateInMemoryContext();
        var dto = new CreateInventoryReceiptFromPurchaseRequest
        {
            PurchaseRequestId = Guid.NewGuid().ToString(),
            SupplierId = Guid.NewGuid().ToString(),
            WarehouseId = Guid.NewGuid().ToString(),
            Lines = new List<CreateInventoryReceiptFromPurchaseLineRequest> { new() }
        };
        var service = new InventoryReceiptService(
            _receiptRepository,
            _unitOfWork,
            _stockLedgerService,
            new EfTransactionRunner(context),
            CreateOperationalWarehouseResolver(GuidHelper.ParseGuidString(dto.WarehouseId)!),
            context);

        var action = () => service.CreateFromPurchaseRequestAsync(dto, Guid.NewGuid().ToString());
        await action.Should().ThrowAsync<ArgumentException>().WithMessage("Không tìm thấy phiếu mua.");
    }

    [Fact]
    public async Task CreateFromPurchaseRequestAsync_Should_CreateReceipt_UpdateStock_And_ChangeStatus()
    {
        using var context = CreateInMemoryContext();
        var userId = IPCManagement.Api.Helpers.GuidHelper.NewId();
        var purchaseRequestId = IPCManagement.Api.Helpers.GuidHelper.NewId();
        var purchaseLineId = IPCManagement.Api.Helpers.GuidHelper.NewId();
        var supplierId = IPCManagement.Api.Helpers.GuidHelper.NewId();
        var warehouseId = IPCManagement.Api.Helpers.GuidHelper.NewId();
        var service = new InventoryReceiptService(
            _receiptRepository,
            _unitOfWork,
            _stockLedgerService,
            new EfTransactionRunner(context),
            CreateOperationalWarehouseResolver(warehouseId),
            context);
        var ingredientId = IPCManagement.Api.Helpers.GuidHelper.NewId();
        var unitId = IPCManagement.Api.Helpers.GuidHelper.NewId();

        // Arrange database state
        var pr = new PurchaseRequest
        {
            PurchaseRequestId = purchaseRequestId,
            PurchaseRequestCode = "PR-123",
            RequestDate = DateOnly.FromDateTime(DateTime.UtcNow),
            PurchaseForDate = DateOnly.FromDateTime(DateTime.UtcNow),
            Status = "SENTTOSUPPLIER",
            CreatedBy = userId
        };
        pr.Purchaserequestlines.Add(new PurchaseRequestLine
        {
            PurchaseRequestLineId = purchaseLineId,
            PurchaseRequestId = purchaseRequestId,
            MaterialRequestLineId = IPCManagement.Api.Helpers.GuidHelper.NewId(),
            IngredientId = ingredientId,
            PurchaseQty = 100,
            RequiredQty = 100,
            CurrentStockQty = 0,
            UnitId = unitId,
            SupplierId = supplierId,
            EstimatedUnitPrice = 5000
        });

        context.Purchaserequests.Add(pr);
        await context.SaveChangesAsync();

        var dto = new CreateInventoryReceiptFromPurchaseRequest
        {
            PurchaseRequestId = IPCManagement.Api.Helpers.GuidHelper.ToGuidString(purchaseRequestId),
            SupplierId = IPCManagement.Api.Helpers.GuidHelper.ToGuidString(supplierId),
            WarehouseId = IPCManagement.Api.Helpers.GuidHelper.ToGuidString(warehouseId),
            ReceiptDate = DateOnly.FromDateTime(DateTime.UtcNow),
            Lines = new List<CreateInventoryReceiptFromPurchaseLineRequest>
            {
                new()
                {
                    PurchaseRequestLineId = IPCManagement.Api.Helpers.GuidHelper.ToGuidString(purchaseLineId),
                    ReceivedQty = 50,
                    UnitId = IPCManagement.Api.Helpers.GuidHelper.ToGuidString(unitId)
                }
            }
        };

        // Act
        var result = await service.CreateFromPurchaseRequestAsync(dto, IPCManagement.Api.Helpers.GuidHelper.ToGuidString(userId));

        // Assert
        result.Should().NotBeNull();
        result!.ReceiptCode.Should().StartWith("RCP-");

        // Verify status changed to PARTIALRECEIVED
        pr.Status.Should().Be("PARTIALRECEIVED");

        // Verify receipt is added
        _receiptRepository.Received(1).Add(Arg.Is<InventoryReceipt>(r =>
            r.PurchaseRequestId != null &&
            r.Inventoryreceiptlines.Count == 1 &&
            r.Inventoryreceiptlines.First().Quantity == 50));

        // Verify stock ledger service is called
        await _stockLedgerService.Received(1).AddStockAsync(
            Arg.Any<byte[]>(),
            Arg.Any<byte[]>(),
            Arg.Any<byte[]>(),
            50,
            "RECEIPT",
            "inventoryreceipts",
            Arg.Any<byte[]>(),
            Arg.Any<byte[]>(),
            "Nhập kho từ phiếu mua",
            Arg.Any<string>(),
            Arg.Any<string>(),
            Arg.Any<DateOnly?>(),
            Arg.Any<DateOnly?>());

        // Verify persistence boundary
        await _unitOfWork.Received(1).SaveChangesAsync();
    }

    [Fact]
    public async Task CreateFromPurchaseRequestAsync_Should_Track_ReceivedQuantity_ByPurchaseLine()
    {
        using var context = CreateInMemoryContext();
        var userId = IPCManagement.Api.Helpers.GuidHelper.NewId();
        var purchaseRequestId = IPCManagement.Api.Helpers.GuidHelper.NewId();
        var firstPurchaseLineId = IPCManagement.Api.Helpers.GuidHelper.NewId();
        var secondPurchaseLineId = IPCManagement.Api.Helpers.GuidHelper.NewId();
        var supplierId = IPCManagement.Api.Helpers.GuidHelper.NewId();
        var warehouseId = IPCManagement.Api.Helpers.GuidHelper.NewId();
        var service = new InventoryReceiptService(
            _receiptRepository,
            _unitOfWork,
            _stockLedgerService,
            new EfTransactionRunner(context),
            CreateOperationalWarehouseResolver(warehouseId),
            context);
        var ingredientId = IPCManagement.Api.Helpers.GuidHelper.NewId();
        var unitId = IPCManagement.Api.Helpers.GuidHelper.NewId();

        var request = new PurchaseRequest
        {
            PurchaseRequestId = purchaseRequestId,
            PurchaseRequestCode = "PR-DUP",
            RequestDate = DateOnly.FromDateTime(DateTime.UtcNow),
            PurchaseForDate = DateOnly.FromDateTime(DateTime.UtcNow),
            Status = "SENTTOSUPPLIER",
            CreatedBy = userId
        };
        request.Purchaserequestlines.Add(new PurchaseRequestLine
        {
            PurchaseRequestLineId = firstPurchaseLineId,
            PurchaseRequestId = purchaseRequestId,
            MaterialRequestLineId = IPCManagement.Api.Helpers.GuidHelper.NewId(),
            IngredientId = ingredientId,
            SupplierId = supplierId,
            UnitId = unitId,
            RequiredQty = 50,
            PurchaseQty = 50,
            EstimatedUnitPrice = 5000
        });
        request.Purchaserequestlines.Add(new PurchaseRequestLine
        {
            PurchaseRequestLineId = secondPurchaseLineId,
            PurchaseRequestId = purchaseRequestId,
            MaterialRequestLineId = IPCManagement.Api.Helpers.GuidHelper.NewId(),
            IngredientId = ingredientId,
            SupplierId = supplierId,
            UnitId = unitId,
            RequiredQty = 50,
            PurchaseQty = 50,
            EstimatedUnitPrice = 5000
        });
        context.Purchaserequests.Add(request);
        await context.SaveChangesAsync();

        var dto = new CreateInventoryReceiptFromPurchaseRequest
        {
            PurchaseRequestId = IPCManagement.Api.Helpers.GuidHelper.ToGuidString(purchaseRequestId),
            SupplierId = IPCManagement.Api.Helpers.GuidHelper.ToGuidString(supplierId),
            WarehouseId = IPCManagement.Api.Helpers.GuidHelper.ToGuidString(warehouseId),
            ReceiptDate = DateOnly.FromDateTime(DateTime.UtcNow),
            Lines =
            [
                new()
                {
                    PurchaseRequestLineId = IPCManagement.Api.Helpers.GuidHelper.ToGuidString(firstPurchaseLineId),
                    ReceivedQty = 50,
                    UnitId = IPCManagement.Api.Helpers.GuidHelper.ToGuidString(unitId)
                },
                new()
                {
                    PurchaseRequestLineId = IPCManagement.Api.Helpers.GuidHelper.ToGuidString(secondPurchaseLineId),
                    ReceivedQty = 50,
                    UnitId = IPCManagement.Api.Helpers.GuidHelper.ToGuidString(unitId)
                }
            ]
        };

        var result = await service.CreateFromPurchaseRequestAsync(dto, IPCManagement.Api.Helpers.GuidHelper.ToGuidString(userId));

        result.Should().NotBeNull();
        request.Status.Should().Be("RECEIVED");
        _receiptRepository.Received(1).Add(Arg.Is<InventoryReceipt>(receipt =>
            receipt.Inventoryreceiptlines.Count == 2 &&
            receipt.Inventoryreceiptlines.All(line => line.PurchaseRequestLineId != null)));
    }
    private static IOperationalWarehouseResolver CreateOperationalWarehouseResolver(byte[] warehouseId)
    {
        var resolver = Substitute.For<IOperationalWarehouseResolver>();
        resolver.ResolveAsync(Arg.Any<CancellationToken>()).Returns(warehouseId);
        return resolver;
    }

}
