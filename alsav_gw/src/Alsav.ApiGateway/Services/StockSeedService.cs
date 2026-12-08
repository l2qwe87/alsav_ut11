using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Alsav.ApiGateway.Models;
using Microsoft.Extensions.Options;

namespace Alsav.ApiGateway.Services;

public sealed class StockSeedOptions
{
    public const string SectionName = "StockSeed";
    public bool Enabled { get; set; } = true;
    public string Url { get; set; } = "https://alsav.ru/csv_alsav/ostatki_alsav_price.json";
    [Range(5, 300)] public int TimeoutSeconds { get; set; } = 60;
    [Range(10, 3600)] public int RefreshIntervalSeconds { get; set; } = 60;
}

public sealed class StockSeedService(
    IHttpClientFactory httpClientFactory,
    StockCacheService stockCache,
    IOptions<StockSeedOptions> options,
    ILogger<StockSeedService> logger) : BackgroundService
{
    public const string HttpClientName = "stock-seed";
    private readonly IHttpClientFactory _httpClientFactory = httpClientFactory;
    private readonly StockCacheService _stockCache = stockCache;
    private readonly StockSeedOptions _options = options.Value;
    private readonly ILogger<StockSeedService> _logger = logger;
    private string? _lastHash;

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled || string.IsNullOrWhiteSpace(_options.Url))
        {
            _logger.LogInformation("Stock seed disabled.");
            return;
        }

        await RefreshAsync(stoppingToken);

        var intervalSeconds = Math.Clamp(_options.RefreshIntervalSeconds, 10, 3600);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(intervalSeconds));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await RefreshAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    internal async Task RefreshAsync(CancellationToken cancellationToken)
    {
        try
        {
            var client = _httpClientFactory.CreateClient(HttpClientName);
            client.Timeout = TimeSpan.FromSeconds(Math.Clamp(_options.TimeoutSeconds, 5, 300));
            var bytes = await client.GetByteArrayAsync(_options.Url, cancellationToken);
            var hash = Convert.ToHexString(SHA256.HashData(bytes));
            if (string.Equals(hash, _lastHash, StringComparison.Ordinal))
            {
                _logger.LogDebug("Stock seed unchanged.");
                return;
            }

            var offset = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
            var items = JsonSerializer.Deserialize<List<SeedItem>>(new ReadOnlySpan<byte>(bytes, offset, bytes.Length - offset), JsonOptions) ?? [];
            var mapped = items
                .Where(x => !string.IsNullOrWhiteSpace(x.Article) && !string.IsNullOrWhiteSpace(x.Name))
                .Select(x => new StockItem
                {
                    Series = x.Series ?? string.Empty,
                    Barcode = x.Barcode ?? string.Empty,
                    Article = x.Article!.Trim(),
                    Unit = x.Unit ?? string.Empty,
                    Name = x.Name!.Trim(),
                    Characteristic = x.Characteristic ?? string.Empty,
                    Price = x.Price,
                    Type = x.Type ?? string.Empty,
                    Stock = x.Stock
                })
                .ToList();

            _stockCache.UpdateStocks(mapped);
            _lastHash = hash;
            _logger.LogInformation("Stock cache seeded from {Url}. Items: {Count}.", _options.Url, mapped.Count);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to seed stock cache from {Url}.", _options.Url);
        }
    }

    private sealed class SeedItem
    {
        [JsonPropertyName("Серия")] public string? Series { get; set; }
        [JsonPropertyName("ВидНоменклатуры")] public string? Type { get; set; }
        [JsonPropertyName("Артикул")] public string? Article { get; set; }
        [JsonPropertyName("Номенклатура")] public string? Name { get; set; }
        [JsonPropertyName("Характеристика")] public string? Characteristic { get; set; }
        [JsonPropertyName("Штрихкод")] public string? Barcode { get; set; }
        [JsonPropertyName("ЕдиницаИзмерения")] public string? Unit { get; set; }
        [JsonPropertyName("Остатки")] public decimal Stock { get; set; }
        [JsonPropertyName("ОтпускнаяЦена")] public decimal Price { get; set; }
    }
}
