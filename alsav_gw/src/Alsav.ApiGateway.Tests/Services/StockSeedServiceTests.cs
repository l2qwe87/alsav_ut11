using System.Net;
using Alsav.ApiGateway.Models;
using Alsav.ApiGateway.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;

namespace Alsav.ApiGateway.Tests.Services;

public sealed class StockSeedServiceTests
{
    [Fact]
    public async Task RefreshAsync_LoadsJsonWithUtf8Bom()
    {
        const string json = "\uFEFF[{\"Серия\":\"S\",\"ВидНоменклатуры\":\"T\",\"Артикул\":\"A1\",\"Номенклатура\":\"Name\",\"Характеристика\":\"C\",\"Штрихкод\":\"123\",\"ЕдиницаИзмерения\":\"шт\",\"Остатки\":5,\"ОтпускнаяЦена\":10.5}]";
        var handler = new StubHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json")
        }));
        var client = new HttpClient(handler);
        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(x => x.CreateClient(StockSeedService.HttpClientName)).Returns(client);
        var cache = new StockCacheService();
        var options = Options.Create(new StockSeedOptions { Enabled = true, Url = "https://example.test/stocks.json" });
        var service = new StockSeedService(factory.Object, cache, options, NullLogger<StockSeedService>.Instance);

        await service.RefreshAsync(CancellationToken.None);

        var item = Assert.Single(cache.GetAll());
        Assert.Equal("A1", item.Article);
        Assert.Equal("Name", item.Name);
        Assert.Equal("S", item.Series);
        Assert.Equal("T", item.Type);
        Assert.Equal("C", item.Characteristic);
        Assert.Equal("123", item.Barcode);
        Assert.Equal("шт", item.Unit);
        Assert.Equal(5m, item.Stock);
        Assert.Equal(10.5m, item.Price);
    }
}
