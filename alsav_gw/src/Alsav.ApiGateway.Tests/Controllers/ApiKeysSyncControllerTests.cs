using Alsav.ApiGateway.Configuration;
using Alsav.ApiGateway.Controllers.Internal;
using Alsav.ApiGateway.Data;
using Alsav.ApiGateway.Models;
using Alsav.ApiGateway.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Alsav.ApiGateway.Tests.Controllers;

public sealed class ApiKeysSyncControllerTests : IDisposable
{
    private readonly ServiceProvider _provider;
    private readonly ApiKeyCacheService _cache;
    private readonly string _dbPath;

    public ApiKeysSyncControllerTests()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"alsav-gw-apikey-ctrl-{Guid.NewGuid():N}.db");
        var services = new ServiceCollection();
        services.AddDbContext<GatewayDbContext>(o => o.UseSqlite($"Data Source={_dbPath}"));
        _provider = services.BuildServiceProvider();
        using (var scope = _provider.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<GatewayDbContext>().Database.EnsureCreated();
        }

        _cache = new ApiKeyCacheService(_provider.GetRequiredService<IServiceScopeFactory>(), NullLogger<ApiKeyCacheService>.Instance);
    }

    [Fact]
    public async Task Delete_MissingKey_ReturnsOkIdempotent()
    {
        await _cache.StartAsync(CancellationToken.None);
        var controller = CreateController("secret");

        var result = await controller.Delete(new ApiKeyDeleteRequest("missing"), CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        var response = Assert.IsType<SyncRawDataResponse>(ok.Value);
        Assert.True(response.Success);
        Assert.Equal(0, response.Count);
    }

    [Fact]
    public async Task Delete_ExistingKey_ReturnsOk()
    {
        await _cache.StartAsync(CancellationToken.None);
        await _cache.UpsertAsync([new Alsav.ApiGateway.Data.Entities.ApiKeyEntity { Key = "k1", ClientId = "c1", CreatedAt = DateTimeOffset.UtcNow }]);
        var controller = CreateController("secret");

        var result = await controller.Delete(new ApiKeyDeleteRequest("k1"), CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        var response = Assert.IsType<SyncRawDataResponse>(ok.Value);
        Assert.True(response.Success);
        Assert.Equal(1, response.Count);
    }

    private ApiKeysSyncController CreateController(string secret)
    {
        var controller = new ApiKeysSyncController(
            _cache,
            Options.Create(new InternalApiSettings { SecretKey = "secret" }),
            NullLogger<ApiKeysSyncController>.Instance)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext()
            }
        };
        controller.Request.Headers[ApiKeysSyncController.SecretHeaderName] = secret;
        return controller;
    }

    public void Dispose()
    {
        _provider.Dispose();
        try
        {
            if (File.Exists(_dbPath)) File.Delete(_dbPath);
            if (File.Exists(_dbPath + "-wal")) File.Delete(_dbPath + "-wal");
            if (File.Exists(_dbPath + "-shm")) File.Delete(_dbPath + "-shm");
        }
        catch { }
    }
}
