using System.Net;
using System.Net.Http.Json;
using Alsav.ApiGateway.Data;
using Alsav.ApiGateway.Data.Entities;
using Alsav.ApiGateway.Models;
using Alsav.ApiGateway.Services;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Alsav.ApiGateway.Tests.Integration;

public sealed class InternalStocksReadTests
{
    private static WebApplicationFactory<Program> CreateFactory(string dbPath) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ConnectionStrings:GatewayDb", $"Data Source={dbPath}");
            builder.UseSetting("InternalApi:SecretKey", "test-secret");
            builder.UseSetting("StockSeed:Enabled", "false");
            builder.UseSetting("StockCalculation:DefaultWarehouse", "WH");
        });

    [Fact]
    public async Task PreparedEndpoint_ReturnsCache_WhenRawDataPresent()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"gw-internal-prepared-{Guid.NewGuid():N}.db");
        await using var factory = CreateFactory(dbPath);
        await SeedAsync(factory, 10m, -3m);

        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Internal-Secret", "test-secret");

        var resp = await client.GetAsync("/api/internal/v1/stocks/prepared?article=A-CALC&limit=10&offset=0");
        var body = await resp.Content.ReadFromJsonAsync<StocksResponse>();

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.Contains(body!.Data, x => x.Article == "A-CALC" && x.Name == "Cached" && x.Stock == 999);
    }

    [Fact]
    public async Task CalculatedEndpoint_ReturnsCalculation_WhenRawDataPresent()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"gw-internal-calculated-{Guid.NewGuid():N}.db");
        await using var factory = CreateFactory(dbPath);
        await SeedAsync(factory, 10m, -3m);

        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Internal-Secret", "test-secret");

        var resp = await client.GetAsync("/api/internal/v1/stocks/calculated?article=A-CALC&limit=10&offset=0");
        var body = await resp.Content.ReadFromJsonAsync<StocksResponse>();

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.Contains(body!.Data, x => x.Article == "A-CALC" && x.Name == "Raw" && x.Stock == 7);
    }

    [Fact]
    public async Task CalculatedEndpoint_ReturnsSnapshot_WhenMovementsMissing()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"gw-internal-snapshot-{Guid.NewGuid():N}.db");
        await using var factory = CreateFactory(dbPath);
        await SeedAsync(factory, 10m, null);

        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Internal-Secret", "test-secret");

        var resp = await client.GetAsync("/api/internal/v1/stocks/calculated?article=A-CALC&limit=10&offset=0");
        var body = await resp.Content.ReadFromJsonAsync<StocksResponse>();

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.Contains(body!.Data, x => x.Article == "A-CALC" && x.Name == "Raw" && x.Stock == 10);
    }

    [Fact]
    public async Task DifferenceEndpoint_ReturnsOnlyItemsWithDifferentStock()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"gw-internal-difference-{Guid.NewGuid():N}.db");
        await using var factory = CreateFactory(dbPath);
        await SeedAsync(factory, 10m, -3m, 999m);

        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Internal-Secret", "test-secret");

        var resp = await client.GetAsync("/api/internal/v1/stocks/difference?article=A-CALC&limit=10&offset=0");
        var body = await resp.Content.ReadFromJsonAsync<StocksDifferenceResponse>();

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        var item = Assert.Single(body!.Data);
        Assert.Equal((decimal?)999m, item.PreparedStock);
        Assert.Equal((decimal?)7m, item.CalculatedStock);
        Assert.Equal(-992m, item.Difference);
        Assert.Equal(1, body.Total);
        Assert.Equal(1, body.PreparedCount);
        Assert.Equal(1, body.CalculatedCount);
    }

    [Fact]
    public async Task DifferenceEndpoint_ReturnsEmpty_WhenStocksMatch()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"gw-internal-equal-{Guid.NewGuid():N}.db");
        await using var factory = CreateFactory(dbPath);
        await SeedAsync(factory, 10m, -3m, 7m);

        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Internal-Secret", "test-secret");

        var resp = await client.GetAsync("/api/internal/v1/stocks/difference");
        var body = await resp.Content.ReadFromJsonAsync<StocksDifferenceResponse>();

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.Empty(body!.Data);
        Assert.Equal(0, body.Total);
    }

    [Fact]
    public async Task DifferenceEndpoint_IncludesPreparedItemMissingInCalculation()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"gw-internal-missing-{Guid.NewGuid():N}.db");
        await using var factory = CreateFactory(dbPath);
        await SeedAsync(factory, 10m, -3m, 7m, "A-PREPARED-ONLY");

        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Internal-Secret", "test-secret");

        var resp = await client.GetAsync("/api/internal/v1/stocks/difference?article=A-PREPARED-ONLY");
        var body = await resp.Content.ReadFromJsonAsync<StocksDifferenceResponse>();

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        var item = Assert.Single(body!.Data);
        Assert.Equal((decimal?)2m, item.PreparedStock);
        Assert.Null(item.CalculatedStock);
        Assert.Equal(-2m, item.Difference);
    }

    [Fact]
    public async Task DifferenceEndpoint_SkipsZeroDifferenceForItemMissingInCalculation()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"gw-internal-zero-missing-{Guid.NewGuid():N}.db");
        await using var factory = CreateFactory(dbPath);
        await SeedAsync(factory, 10m, -3m, 7m, "A-PREPARED-ZERO", 0m);

        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Internal-Secret", "test-secret");

        var resp = await client.GetAsync("/api/internal/v1/stocks/difference?article=A-PREPARED-ZERO");
        var body = await resp.Content.ReadFromJsonAsync<StocksDifferenceResponse>();

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.Empty(body!.Data);
        Assert.Equal(0, body.Total);
    }

    [Fact]
    public async Task ExplanationEndpoint_ShowsAssemblyNodeAndMaterialRawStock()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"gw-internal-explanation-{Guid.NewGuid():N}.db");
        await using var factory = CreateFactory(dbPath);
        var snapshotDate = new DateTimeOffset(2026, 11, 21, 8, 0, 0, TimeSpan.Zero);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
            db.Database.EnsureCreated();
            db.ProductCompositions.Add(new ProductCompositionEntity
            {
                Warehouse = "WH",
                ProductArticle = "prod1",
                ComponentArticle = "mat1",
                QuantityPerUnit = 2
            });
            db.StockSnapshots.Add(new StockSnapshotEntity
            {
                SnapshotDate = snapshotDate,
                Warehouse = "WH",
                Article = "mat1",
                Barcode = "",
                Name = "Material 1",
                Unit = "шт",
                Type = "Материал",
                Price = 0,
                ActiveOnSite = false,
                OnePackage = false,
                InStock = 5,
                ReservedInWarehouse = 0,
                ReservedForOrder = 0,
                PaidUnsecuredDemand = 0
            });
            await db.SaveChangesAsync();
        }

        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Internal-Secret", "test-secret");

        var resp = await client.GetAsync("/api/internal/v1/stocks/explanation?article=prod1");
        var body = await resp.Content.ReadFromJsonAsync<StockCalculationExplanationResponse>();

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        var item = Assert.Single(body!.Data);
        Assert.Equal("prod1", item.Article);
        Assert.Equal(2m, item.CalculatedStock);
        Assert.False(item.Calculation.HasRawSnapshot);
        Assert.True(item.Calculation.IsAssemblyNode);
        Assert.Equal("AssemblyNode", item.Calculation.NodeKind);
        Assert.Equal(0m, item.Calculation.FromSelf);
        Assert.Equal(2m, item.Calculation.FromComponents);
        Assert.Null(item.ActiveOnSite);
        Assert.Null(item.OnePackage);
        Assert.True(item.IsCalculationRoot);
        Assert.Null(item.ExclusionReason);

        var component = Assert.Single(item.Calculation.Components);
        Assert.Equal("mat1", component.Article);
        Assert.Equal(2m, component.QuantityPerUnit);
        Assert.Equal(5m, component.RawInStock);
        Assert.Equal(5m, component.RawAvailable);
        Assert.True(component.HasRawSnapshot);
        Assert.False(component.IsAssemblyNode);
        Assert.Equal("Material", component.NodeKind);
        Assert.Equal(2m, component.CanBuild);
    }

    [Fact]
    public async Task ExplanationEndpoint_MarksSnapshotWithoutOnePackageAsExcluded()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"gw-internal-excluded-{Guid.NewGuid():N}.db");
        await using var factory = CreateFactory(dbPath);
        var snapshotDate = new DateTimeOffset(2026, 11, 21, 8, 0, 0, TimeSpan.Zero);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
            db.Database.EnsureCreated();
            db.StockSnapshots.Add(new StockSnapshotEntity
            {
                SnapshotDate = snapshotDate,
                Warehouse = "WH",
                Article = "A-EXCLUDED",
                Name = "Not one package",
                Unit = "шт",
                Type = "Товар",
                Price = 0,
                ActiveOnSite = true,
                OnePackage = false,
                InStock = 5,
                ReservedInWarehouse = 0,
                ReservedForOrder = 0,
                PaidUnsecuredDemand = 0
            });
            await db.SaveChangesAsync();
        }

        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Internal-Secret", "test-secret");

        var resp = await client.GetAsync("/api/internal/v1/stocks/explanation?article=A-EXCLUDED");
        var body = await resp.Content.ReadFromJsonAsync<StockCalculationExplanationResponse>();

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        var item = Assert.Single(body!.Data);
        Assert.Equal("A-EXCLUDED", item.Article);
        Assert.Equal(0m, item.CalculatedStock);
        Assert.False(item.IsCalculationRoot);
        Assert.Equal("Не одна упаковка", item.ExclusionReason);
        Assert.Equal(0m, item.Calculation.CanBuild);
    }

    [Fact]
    public async Task DiagnosticsEndpoint_ReturnsRawInputsAndDifference()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"gw-internal-diagnostics-{Guid.NewGuid():N}.db");
        await using var factory = CreateFactory(dbPath);
        await SeedAsync(factory, 10m, -3m);

        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Internal-Secret", "test-secret");

        var resp = await client.GetAsync("/api/internal/v1/diagnostics/stocks?article=A-CALC");
        var body = await resp.Content.ReadFromJsonAsync<StockDiagnosticsResponse>();

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        var item = Assert.Single(body!.Data);
        Assert.Equal("A-CALC", item.Article);
        Assert.Equal(999m, item.PreparedStock);
        Assert.Equal(7m, item.CalculatedStock);
        Assert.Equal(-992m, item.Difference);
        Assert.True(item.IsCalculationRoot);
        Assert.True(Assert.Single(item.Snapshots).ActiveOnSite);
        Assert.Equal(-3m, Assert.Single(item.Movements).InStockDelta);
    }

    [Fact]
    public async Task PreparedEndpoint_ReturnsUnauthorized_WithoutSecret()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"gw-internal-unauthorized-{Guid.NewGuid():N}.db");
        await using var factory = CreateFactory(dbPath);

        var client = factory.CreateClient();
        var resp = await client.GetAsync("/api/internal/v1/stocks/prepared");

        Assert.Equal(HttpStatusCode.Unauthorized, resp.StatusCode);
    }

    [Fact]
    public async Task OneCQueriesEndpoint_ReturnsUnauthorized_WithoutSecret()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"gw-onec-unauthorized-{Guid.NewGuid():N}.db");
        await using var factory = CreateFactory(dbPath);

        var client = factory.CreateClient();
        var resp = await client.GetAsync("/api/internal/v1/diagnostics/1c/queries");

        Assert.Equal(HttpStatusCode.Unauthorized, resp.StatusCode);
    }

    [Fact]
    public async Task OneCQueriesEndpoint_ReturnsNotConfiguredFlag()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"gw-onec-not-configured-{Guid.NewGuid():N}.db");
        await using var factory = CreateFactory(dbPath);

        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Internal-Secret", "test-secret");
        var resp = await client.GetAsync("/api/internal/v1/diagnostics/1c/queries");
        var body = await resp.Content.ReadFromJsonAsync<OneCQueryListResponse>();

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.False(body!.Configured);
        Assert.Empty(body.Data);
    }

    private static async Task SeedAsync(
        WebApplicationFactory<Program> factory,
        decimal inStock,
        decimal? inStockDelta,
        decimal preparedStock = 999m,
        string? preparedOnlyArticle = null,
        decimal preparedOnlyStock = 2m)
    {
        var snapshotDate = new DateTimeOffset(2026, 11, 21, 8, 0, 0, TimeSpan.Zero);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        db.Database.EnsureCreated();
        db.StockSnapshots.RemoveRange(db.StockSnapshots);
        db.StockMovements.RemoveRange(db.StockMovements);
        db.StockSnapshots.Add(new StockSnapshotEntity
        {
            SnapshotDate = snapshotDate,
            Warehouse = "WH",
            Article = "A-CALC",
            Characteristic = "",
            Series = "",
            Barcode = "",
            Name = "Raw",
            Unit = "шт",
            Type = "Товар",
            Price = 0,
            ActiveOnSite = true,
            OnePackage = true,
            InStock = inStock,
            ReservedInWarehouse = 0,
            ReservedForOrder = 0,
            PaidUnsecuredDemand = 0
        });

        if (inStockDelta.HasValue)
        {
            db.StockMovements.Add(new StockMovementEntity
            {
                Period = snapshotDate.AddHours(1),
                Warehouse = "WH",
                Article = "A-CALC",
                Characteristic = "",
                Series = "",
                InStockDelta = inStockDelta.Value,
                ReservedInWarehouseDelta = 0,
                ReservedForOrderDelta = 0,
                PaidUnsecuredDemandDelta = 0
            });
        }

        await db.SaveChangesAsync();

        var preparedItems = new List<StockItem>
        {
            new StockItem
            {
                Series = "",
                Type = "T",
                Article = "A-CALC",
                Name = "Cached",
                Unit = "шт",
                Stock = preparedStock
            }
        };

        if (!string.IsNullOrWhiteSpace(preparedOnlyArticle))
        {
            preparedItems.Add(new StockItem
            {
                Series = "",
                Type = "T",
                Article = preparedOnlyArticle,
                Name = "Prepared only",
                Unit = "шт",
                Stock = preparedOnlyStock
            });
        }

        scope.ServiceProvider.GetRequiredService<StockCacheService>().UpdateStocks(preparedItems);
    }
}
