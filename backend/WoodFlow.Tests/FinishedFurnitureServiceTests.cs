using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using WoodFlow.Api.Controllers;
using WoodFlow.Application.DTOs;
using WoodFlow.Application.Interfaces;
using WoodFlow.Application.Services;
using WoodFlow.Domain;
using Xunit;

namespace WoodFlow.Tests;

public sealed class FinishedFurnitureServiceTests
{
    private sealed class StubFinishedFurnitureRepository : IFinishedFurnitureRepository
    {
        public List<FinishedFurnitureItem> Items { get; } = [];
        public List<FinishedFurnitureCategory> Categories { get; } = [];
        public List<ShowroomStockMovementRecord> Movements { get; } = [];
        public RecordStockMovementRequest? LastRecordedMovement { get; private set; }

        public Task<IReadOnlyList<FinishedFurnitureItem>> ListItemsAsync(string? category, string? search, bool includeInactive, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<FinishedFurnitureItem>>(Items.Where(i => includeInactive || i.IsActive).ToList());

        public Task<FinishedFurnitureItem?> FindByIdAsync(int productId, CancellationToken ct) =>
            Task.FromResult(Items.FirstOrDefault(i => i.ProductId == productId));

        public Task<FinishedFurnitureItem?> FindBySkuAsync(string skuCode, CancellationToken ct) =>
            Task.FromResult(Items.FirstOrDefault(i => string.Equals(i.SkuCode, skuCode, StringComparison.OrdinalIgnoreCase)));

        public Task<FinishedFurnitureWriteResult<FinishedFurnitureItem>> CreateItemAsync(int actorId, string actorName, UpsertFinishedFurnitureRequest request, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<FinishedFurnitureWriteResult<FinishedFurnitureItem>> UpdateItemAsync(int actorId, string actorName, int productId, UpsertFinishedFurnitureRequest request, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<FinishedFurnitureWriteResult<bool>> DeleteItemAsync(int actorId, int productId, CancellationToken ct) =>
            Task.FromResult(new FinishedFurnitureWriteResult<bool>(Data: true));

        public Task<IReadOnlyList<ShowroomStockMovementRecord>> ListMovementsAsync(int? productId, string? filterType, DateTimeOffset? from, DateTimeOffset? to, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<ShowroomStockMovementRecord>>(Movements);

        public Task<FinishedFurnitureWriteResult<ShowroomStockMovementRecord>> RecordMovementAsync(int actorId, string actorName, RecordStockMovementRequest request, CancellationToken ct)
        {
            LastRecordedMovement = request;
            return Task.FromResult(new FinishedFurnitureWriteResult<ShowroomStockMovementRecord>(
                Data: new ShowroomStockMovementRecord(1, request.ProductId, "FF-TEST-001", "Test Chair", request.MovementType, request.QuantityChanged, 5, 5 + request.QuantityChanged, request.ReferenceId, actorId, actorName, request.Notes, DateTimeOffset.UtcNow)));
        }

        public Task<FinishedFurnitureWriteResult<StockAuditSessionResultDto>> ApplyStockAuditAsync(int actorId, string actorName, ApplyStockAuditRequest request, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<FinishedFurnitureCategory>> ListCategoriesAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<FinishedFurnitureCategory>>(Categories);

        public Task<FinishedFurnitureWriteResult<FinishedFurnitureCategory>> CreateCategoryAsync(CreateCategoryRequest request, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<FinishedFurnitureWriteResult<FinishedFurnitureCategory>> UpdateCategoryAsync(int categoryId, UpdateCategoryRequest request, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<FinishedFurnitureWriteResult<FinishedFurnitureItem>> RequestRestockAsync(int actorId, string actorName, RequestWorkshopRestockRequest request, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<int> RequestBatchRestockAsync(int actorId, string actorName, CancellationToken ct) =>
            Task.FromResult(0);
    }

    [Fact]
    public async Task RecordMovementRejectsUnsupportedMovementType()
    {
        var repo = new StubFinishedFurnitureRepository();
        var service = new FinishedFurnitureService(repo);

        var result = await service.RecordMovementAsync(
            1,
            "Owner",
            new RecordStockMovementRequest(1, "INVALID_TYPE", 2, null, null),
            CancellationToken.None);

        Assert.Equal(FinishedFurnitureWriteError.ValidationFailed, result.Error);
        Assert.Null(repo.LastRecordedMovement);
    }

    [Fact]
    public async Task RecordMovementNormalizesValidMovementType()
    {
        var repo = new StubFinishedFurnitureRepository();
        var service = new FinishedFurnitureService(repo);

        var result = await service.RecordMovementAsync(
            2,
            "Owner",
            new RecordStockMovementRequest(1, " showroom_intake ", 3, "REF-1", "Restock"),
            CancellationToken.None);

        Assert.Equal(FinishedFurnitureWriteError.None, result.Error);
        Assert.Equal("SHOWROOM_INTAKE", repo.LastRecordedMovement?.MovementType);
    }

    [Fact]
    public async Task LowStockAlertsReportsExactCountsWithoutFabricatedFloors()
    {
        var repo = new StubFinishedFurnitureRepository();
        repo.Items.Add(new FinishedFurnitureItem(
            1, "FF-LIV-001", "8901245001928", "Lounge Set", "Living Room", "Teak",
            145000m, 8, 3, "Standard", "Notes", "Zone A", "lounge", true, false, 0, null, DateTimeOffset.UtcNow));
        var service = new FinishedFurnitureService(repo);

        var alerts = await service.GetLowStockAlertsAsync("ALL", CancellationToken.None);

        Assert.Empty(alerts.Alerts);
        Assert.Equal(0, alerts.OutOfStockCount);
        Assert.Equal(0, alerts.BelowMinReorderCount);
        Assert.Equal(0, alerts.PendingWorkshopUnits);
        Assert.Equal(0, alerts.ActiveRestockTickets);
        Assert.Equal(0, alerts.AutoDeductionsToday);
    }

    [Fact]
    public async Task CatalogResolvesDynamicCustomCategoryCode()
    {
        var repo = new StubFinishedFurnitureRepository();
        repo.Categories.Add(new FinishedFurnitureCategory(7, "CAT-07", "Garden Lounge", "Outdoor teak", true, 7, 1));
        repo.Items.Add(new FinishedFurnitureItem(
            10, "FF-GAR-001", "8901245009999", "Garden Bench", "Garden Lounge", "Burma Teak",
            55000m, 4, 2, "Standard", "Notes", "Patio", "lounge", true, false, 0, null, DateTimeOffset.UtcNow));
        var service = new FinishedFurnitureService(repo);

        var catalog = await service.GetCatalogAsync("All", "", false, CancellationToken.None);

        var item = Assert.Single(catalog.Items);
        Assert.Equal("CAT-07", item.CategoryCode);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("0", true)]
    [InlineData("15", false)]
    public async Task DeleteAndRestockEndpointsRejectInvalidActorBeforeServiceAccess(string? id, bool authenticated)
    {
        var identity = new ClaimsIdentity(authenticated ? "test" : null);
        if (id is not null) identity.AddClaim(new Claim(ClaimTypes.NameIdentifier, id));
        var controller = new FinishedGoodsController(null!)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identity) }
            }
        };

        Assert.IsType<ForbidResult>(await controller.Delete(1, CancellationToken.None));
        Assert.IsType<ForbidResult>(await controller.RequestRestock(new RequestWorkshopRestockRequest(1, 2), CancellationToken.None));
        Assert.IsType<ForbidResult>(await controller.RequestBatchRestock(CancellationToken.None));
    }
}
