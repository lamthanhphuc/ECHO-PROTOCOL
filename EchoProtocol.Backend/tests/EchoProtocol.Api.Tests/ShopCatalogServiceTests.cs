using EchoProtocol.Api.Common;
using EchoProtocol.Api.Controllers;
using EchoProtocol.Api.Data;
using EchoProtocol.Api.DTOs.Shop;
using EchoProtocol.Api.Entities;
using EchoProtocol.Api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace EchoProtocol.Api.Tests;

public sealed class ShopCatalogServiceTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 9, 20, 15, 0, 0, TimeSpan.Zero);

    [Fact, Trait("Category", "M4ShopUnit")]
    public async Task ReturnsOnlyItemsCurrentlyForSale()
    {
        await using var harness = await ShopHarness.CreateAsync(
            Item("Active A", "CHARACTER", 100, true),
            Item("Active B", "TEAM_TOOL", 50, true),
            Item("Disabled", "CHARACTER", 25, false));

        var result = await harness.Service.GetItemsAsync(null, 1, 20);

        Assert.True(result.IsSuccess);
        Assert.Equal(2, result.Data!.TotalItems);
        Assert.All(result.Data.Items, item => Assert.NotEqual("Disabled", item.Name));
    }

    [Fact, Trait("Category", "M4ShopUnit")]
    public async Task CategoryFilterIsTrimmedAndCaseInsensitive()
    {
        await using var harness = await ShopHarness.CreateAsync(
            Item("Character", "CHARACTER", 100, true),
            Item("Tool", "TEAM_TOOL", 50, true));

        var result = await harness.Service.GetItemsAsync(" character ", 1, 20);

        Assert.True(result.IsSuccess);
        var item = Assert.Single(result.Data!.Items);
        Assert.Equal("Character", item.Name);
        Assert.Equal("CHARACTER", item.Category);
    }

    [Fact, Trait("Category", "M4ShopUnit")]
    public async Task PaginationUsesStableOrderingAndMetadata()
    {
        await using var harness = await ShopHarness.CreateAsync(
            Item("Delta", "TEAM_TOOL", 40, true),
            Item("Alpha", "TEAM_TOOL", 10, true),
            Item("Echo", "TEAM_TOOL", 50, true),
            Item("Bravo", "TEAM_TOOL", 20, true),
            Item("Charlie", "TEAM_TOOL", 30, true));

        var result = await harness.Service.GetItemsAsync(null, 2, 2);

        Assert.True(result.IsSuccess);
        Assert.Equal(2, result.Data!.Page);
        Assert.Equal(2, result.Data.PageSize);
        Assert.Equal(5, result.Data.TotalItems);
        Assert.Equal(3, result.Data.TotalPages);
        Assert.Equal(["Charlie", "Delta"], result.Data.Items.Select(item => item.Name));
    }

    [Fact, Trait("Category", "M4ShopUnit")]
    public async Task DisabledItemsNeverAppearEvenWhenCategoryMatches()
    {
        await using var harness = await ShopHarness.CreateAsync(
            Item("Disabled", "CHARACTER", 25, false));

        var result = await harness.Service.GetItemsAsync("CHARACTER", 1, 20);

        Assert.True(result.IsSuccess);
        Assert.Empty(result.Data!.Items);
        Assert.Equal(0, result.Data.TotalItems);
    }

    [Fact, Trait("Category", "M4ShopUnit")]
    public async Task EmptyCatalogReturnsEmptyFirstPage()
    {
        await using var harness = await ShopHarness.CreateAsync();

        var result = await harness.Service.GetItemsAsync(null, 1, 20);

        Assert.True(result.IsSuccess);
        Assert.Empty(result.Data!.Items);
        Assert.Equal(0, result.Data.TotalPages);
    }

    [Theory, Trait("Category", "M4ShopUnit")]
    [InlineData(0, 20)]
    [InlineData(1, 0)]
    [InlineData(1, 101)]
    [InlineData(2147483647, 100)]
    public async Task InvalidPaginationIsRejected(int page, int pageSize)
    {
        await using var harness = await ShopHarness.CreateAsync();

        var result = await harness.Service.GetItemsAsync(null, page, pageSize);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCodes.ValidationError, result.ErrorCode);
    }

    [Fact, Trait("Category", "M4ShopUnit")]
    public async Task TestCatalogSeedCanRunTwiceWithoutDuplicates()
    {
        await using var harness =
            await ShopHarness.CreateAsync();

        var timeProvider =
            new FixedTimeProvider(Now);

        await ShopCatalogSeeder.SeedTestCatalogAsync(
            harness.Db,
            timeProvider,
            NullLogger.Instance);

        await ShopCatalogSeeder.SeedTestCatalogAsync(
            harness.Db,
            timeProvider,
            NullLogger.Instance);

        // 4 production Team Tools
        // + 3 production Characters
        // + 6 production Character Outfits
        // + 4 Pets
        // + 12 alternate Pet Skins
        // + 2 development-only items
        // = 31 unique catalog entries.
        Assert.Equal(
            31,
            await harness.Db.ShopItems.CountAsync());

        Assert.Equal(
            31,
            await harness.Db.ShopItems
                .Select(item => item.ItemId)
                .Distinct()
                .CountAsync());

        var seededIds =
            await harness.Db.ShopItems
                .Select(item => item.ItemId)
                .ToListAsync();

        var scanner = await harness.Db.ShopItems.SingleAsync(item =>
            item.ItemId == Guid.Parse("12000000-0000-0000-0000-000000000001"));
        Assert.Equal(20, scanner.DailyRentalLimit);
        scanner.DailyRentalLimit = 50;
        await harness.Db.SaveChangesAsync();
        await ShopCatalogSeeder.SeedTestCatalogAsync(harness.Db, timeProvider, NullLogger.Instance);
        Assert.Equal(50, (await harness.Db.ShopItems.AsNoTracking()
            .SingleAsync(item => item.ItemId == scanner.ItemId)).DailyRentalLimit);

        var priestId = Guid.Parse("13000000-0000-0000-0000-000000000002");
        Assert.Equal(1000, (await harness.Db.ShopItems.SingleAsync(item => item.ItemId == priestId)).Price);

        var mercenaryId = Guid.Parse("13000000-0000-0000-0000-000000000003");
        var mercenary = await harness.Db.ShopItems.SingleAsync(item => item.ItemId == mercenaryId);
        Assert.Equal(1500, mercenary.Price);
        Assert.Equal(ShopItemCategories.Character, mercenary.Category);

        // Existing production Team Tools.
        Assert.Contains(
            Guid.Parse(
                "12000000-0000-0000-0000-000000000001"),
            seededIds);

        Assert.Contains(
            Guid.Parse(
                "12000000-0000-0000-0000-000000000002"),
            seededIds);

        Assert.Contains(
            Guid.Parse(
                "12000000-0000-0000-0000-000000000004"),
            seededIds);

        Assert.Contains(
            Guid.Parse(
                "12000000-0000-0000-0000-000000000006"),
            seededIds);

        // Jammo Character.
        Assert.Contains(
            Guid.Parse(
                "13000000-0000-0000-0000-000000000001"),
            seededIds);

        // Four Pet SKUs.
        Assert.Contains(
            Guid.Parse(
                "14000000-0000-0000-0000-000000000001"),
            seededIds);

        Assert.Contains(
            Guid.Parse(
                "14000000-0000-0000-0000-000000000004"),
            seededIds);

        // First and last paid Pet Skin SKUs.
        Assert.Contains(
            Guid.Parse(
                "14100000-0000-0000-0000-000000000101"),
            seededIds);

        Assert.Contains(
            Guid.Parse(
                "14100000-0000-0000-0000-000000000403"),
            seededIds);

        Assert.Equal(
            4,
            await harness.Db.ShopItems.CountAsync(
                item =>
                    item.Category ==
                    ShopItemCategories.Pet));

        Assert.Equal(
            12,
            await harness.Db.ShopItems.CountAsync(
                item =>
                    item.Category ==
                    ShopItemCategories.PetSkin));

        // Jammo, Cursed Priest and Mercenary + development Test Explorer.
        Assert.Equal(
            4,
            await harness.Db.ShopItems.CountAsync(
                item =>
                    item.Category ==
                    ShopItemCategories.Character));

        // 4 production tools + development Test Signal Scanner.
        Assert.Equal(
            5,
            await harness.Db.ShopItems.CountAsync(
                item =>
                    item.Category ==
                    ShopItemCategories.TeamTool));

        // World-only gameplay items must remain outside the shop.
        Assert.DoesNotContain(
            Guid.Parse(
                "12000000-0000-0000-0000-000000000003"),
            seededIds);

        Assert.DoesNotContain(
            Guid.Parse(
                "12000000-0000-0000-0000-000000000005"),
            seededIds);
    }

    [Fact]
    public async Task SeederPreservesAdminPriceAndInactiveStateWhileRetiringLegacyItems()
    {
        await using var harness = await ShopHarness.CreateAsync();
        var clock = new FixedTimeProvider(Now);
        await ShopCatalogSeeder.SeedProductionCatalogAsync(harness.Db, clock, NullLogger.Instance);
        var scannerId = Guid.Parse("12000000-0000-0000-0000-000000000001");
        var scanner = await harness.Db.ShopItems.SingleAsync(item => item.ItemId == scannerId);
        Assert.Equal(300, scanner.Price);
        Assert.True(scanner.IsActive);

        scanner.Price = 777;
        scanner.IsActive = false;
        var legacy = Item("Legacy", "TEAM_TOOL", 20, true);
        legacy.ItemId = Guid.Parse("12000000-0000-0000-0000-000000000003");
        harness.Db.ShopItems.Add(legacy);
        await harness.Db.SaveChangesAsync();
        var count = await harness.Db.ShopItems.CountAsync();

        await ShopCatalogSeeder.SeedProductionCatalogAsync(harness.Db, clock, NullLogger.Instance);
        Assert.Equal(count, await harness.Db.ShopItems.CountAsync());
        Assert.Equal(777, scanner.Price);
        Assert.False(scanner.IsActive);
        Assert.False(legacy.IsActive);
    }

    [Fact, Trait("Category", "M4ShopUnit")]
    public async Task ControllerResponseMatchesPublicCatalogContract()
    {
        var item = Item("Contract Item", "TEAM_TOOL", 75, true);
        await using var harness = await ShopHarness.CreateAsync(item);
        var controller = new ShopController(
            harness.Service,
            NullLogger<ShopController>.Instance);

        var action = await controller.GetItems(null, 1, 20, CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(action.Result);
        var response = Assert.IsType<ApiResponse<ShopCatalogResponse>>(ok.Value);
        Assert.True(response.Success);
        var returned = Assert.Single(response.Data!.Items);
        Assert.Equal(item.ItemId, returned.ItemId);
        Assert.Equal(item.ItemName, returned.Name);
        Assert.Equal(item.Category, returned.Category);
        Assert.Equal(item.Price, returned.Price);
        Assert.Equal(item.Description, returned.Description);
        Assert.Equal(item.AssetReference, returned.AssetReference);
    }

    private static ShopItem Item(
        string name,
        string category,
        int price,
        bool active) => new()
    {
        ItemId = Guid.NewGuid(),
        ItemName = name,
        Description = $"{name} description",
        Category = category,
        Price = price,
        AssetReference = $"test://{category.ToLowerInvariant()}/{name.ToLowerInvariant().Replace(' ', '-')}",
        IsActive = active,
        CreatedAtUtc = Now.UtcDateTime,
        UpdatedAtUtc = Now.UtcDateTime
    };

    private sealed class ShopHarness : IAsyncDisposable
    {
        private readonly SqliteConnection _connection;

        private ShopHarness(SqliteConnection connection, AppDbContext db)
        {
            _connection = connection;
            Db = db;
            Service = new ShopCatalogService(db);
        }

        public AppDbContext Db { get; }
        public ShopCatalogService Service { get; }

        public static async Task<ShopHarness> CreateAsync(params ShopItem[] items)
        {
            var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(connection)
                .Options);
            await db.Database.EnsureCreatedAsync();
            if (items.Length > 0)
            {
                db.ShopItems.AddRange(items);
                await db.SaveChangesAsync();
            }

            return new ShopHarness(connection, db);
        }

        public async ValueTask DisposeAsync()
        {
            await Db.DisposeAsync();
            await _connection.DisposeAsync();
        }
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
