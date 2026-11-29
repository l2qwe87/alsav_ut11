using System.Text.Json;
using Alsav.ApiGateway.Configuration;
using Alsav.ApiGateway.Services;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Xunit;

namespace Alsav.ApiGateway.Tests.Services;

public sealed class OneCQueryServiceTests
{
    [Fact]
    public void Constructor_RendersTokensAndListsQueries()
    {
        var dir = Directory.CreateTempSubdirectory("onec-query-service-");
        try
        {
            WriteMetadata(dir.FullName, "SELECT * FROM {{tables.snapshots}} WHERE {{fields.snapshot.article}} = @article");
            var service = CreateService(dir.FullName);

            Assert.True(service.IsConfigured);
            var query = Assert.Single(service.GetQueries());
            Assert.Equal("test_query", query.Name);
            Assert.Equal("article", Assert.Single(query.Parameters));
            Assert.Equal("article", Assert.Single(query.RequiredParameters));
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("UPDATE public.table SET x = 1")]
    [InlineData("SELECT 1; DROP TABLE x")]
    [InlineData("SELECT pg_read_file('x')")]
    [InlineData("VALUES (1)")]
    public void Constructor_RejectsUnsafeSql(string sql)
    {
        var dir = Directory.CreateTempSubdirectory("onec-query-service-");
        try
        {
            WriteMetadata(dir.FullName, sql);

            Assert.Throws<InvalidOperationException>(() => CreateService(dir.FullName));
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public void Constructor_RejectsUnknownToken()
    {
        var dir = Directory.CreateTempSubdirectory("onec-query-service-");
        try
        {
            WriteMetadata(dir.FullName, "SELECT * FROM {{tables.unknown}}");

            Assert.Throws<InvalidOperationException>(() => CreateService(dir.FullName));
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public void Constructor_RejectsUnsafeIdentifier()
    {
        var dir = Directory.CreateTempSubdirectory("onec-query-service-");
        try
        {
            WriteMetadata(dir.FullName, "SELECT * FROM {{tables.snapshots}}", "\"public.table; DROP\"");

            Assert.Throws<InvalidOperationException>(() => CreateService(dir.FullName));
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public void Constructor_WithoutConnectionString_IsNotConfigured()
    {
        var dir = Directory.CreateTempSubdirectory("onec-query-service-");
        try
        {
            WriteMetadata(dir.FullName, "SELECT 1");

            var service = CreateService(dir.FullName, connectionString: string.Empty);

            Assert.False(service.IsConfigured);
            Assert.Empty(service.GetQueries());
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ExecuteAsync_RejectsUndeclaredParameter()
    {
        var dir = Directory.CreateTempSubdirectory("onec-query-service-");
        try
        {
            WriteMetadata(dir.FullName, "SELECT * FROM {{tables.snapshots}} WHERE {{fields.snapshot.article}} = @article");
            var service = CreateService(dir.FullName);

            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => service.ExecuteAsync(
                "test_query",
                new Dictionary<string, string?> { ["unknown"] = "A" },
                10,
                0,
                CancellationToken.None));

            Assert.Contains("Unknown parameter", ex.Message, StringComparison.Ordinal);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ExecuteAsync_RequiresDeclaredParameter()
    {
        var dir = Directory.CreateTempSubdirectory("onec-query-service-");
        try
        {
            WriteMetadata(dir.FullName, "SELECT * FROM {{tables.snapshots}} WHERE {{fields.snapshot.article}} = @article");
            var service = CreateService(dir.FullName);

            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => service.ExecuteAsync(
                "test_query",
                new Dictionary<string, string?>(),
                10,
                0,
                CancellationToken.None));

            Assert.Contains("required", ex.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    private static OneCQueryService CreateService(string contentRoot, string connectionString = "Host=localhost;Database=test")
    {
        var environment = new Mock<IHostEnvironment>();
        environment.SetupGet(x => x.ContentRootPath).Returns(contentRoot);
        var settings = new OneCSettings
        {
            Enabled = true,
            ConnectionString = connectionString,
            MetadataPath = "metadata.json"
        };

        return new OneCQueryService(
            Options.Create(settings),
            environment.Object,
            NullLogger<OneCQueryService>.Instance);
    }

    private static void WriteMetadata(string directory, string sql, string tableName = "public.v_gw_stock_snapshot")
    {
        var metadata = new
        {
            tables = new Dictionary<string, string> { ["snapshots"] = tableName },
            fields = new Dictionary<string, Dictionary<string, string>>
            {
                ["snapshot"] = new() { ["article"] = "article" }
            },
            queries = new Dictionary<string, object>
            {
                ["test_query"] = new
                {
                    description = "Test query",
                    sql,
                    parameters = new[] { "article" },
                    requiredParameters = new[] { "article" }
                }
            }
        };

        File.WriteAllText(
            Path.Combine(directory, "metadata.json"),
            JsonSerializer.Serialize(metadata));
    }
}
