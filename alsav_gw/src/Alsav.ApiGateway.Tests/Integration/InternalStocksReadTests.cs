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
    public async Task PreparedEndpoint_ReturnsUnauthorized_WithoutSecret()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"gw-internal-unauthorized-{Guid.NewGuid():N}.db");
        await using var factory = CreateFactory(dbPath);

        var client = factory.CreateClient();
        var resp = await client.GetAsync("/api/internal/v1/stocks/prepared");

        Assert.Equal(HttpStatusCode.Unauthorized, resp.StatusCode);
    }

    private static async Task SeedAsync(
        WebApplicationFactory<Program> factory,
        decimal inStock,
        decimal? inStockDelta)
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
        scope.ServiceProvider.GetRequiredService<StockCacheService>().UpdateStocks([
            new StockItem
            {
                Series = "S",
                Type = "T",
                Article = "A-CALC",
                Name = "Cached",
                Unit = "шт",
                Stock = 999
            }
        ]);
    }
}
