using System.Text.Json;
using System.Text.RegularExpressions;
using Alsav.ApiGateway.Configuration;
using Alsav.ApiGateway.Models;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Alsav.ApiGateway.Services;

public sealed class OneCQueryService
{
    private static readonly Regex TokenRegex = new(@"\{\{\s*([^{}]+?)\s*\}\}", RegexOptions.Compiled);
    private static readonly Regex IdentifierRegex = new(@"^[\p{L}_][\p{L}\p{N}_]*(\.[\p{L}_][\p{L}\p{N}_]*)?$", RegexOptions.Compiled);
    private static readonly Regex ParameterRegex = new(@"^[\p{L}_][\p{L}\p{N}_]*$", RegexOptions.Compiled);
    private static readonly Regex LeadingSelectRegex = new(@"^\s*(SELECT|WITH)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly string[] ForbiddenKeywords =
    [
        "INSERT", "UPDATE", "DELETE", "DROP", "ALTER", "CREATE", "TRUNCATE", "MERGE",
        "GRANT", "REVOKE", "COPY", "CALL", "EXECUTE", "VACUUM", "DBLINK", "PG_READ_FILE", "PG_WRITE_FILE"
    ];

    private readonly OneCSettings _settings;
    private readonly IReadOnlyDictionary<string, RenderedQuery> _queries;

    public OneCQueryService(
        IOptions<OneCSettings> settings,
        IHostEnvironment environment,
        ILogger<OneCQueryService> logger)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(logger);

        _settings = settings.Value;
        _queries = new Dictionary<string, RenderedQuery>(StringComparer.OrdinalIgnoreCase);

        if (!_settings.Enabled || string.IsNullOrWhiteSpace(_settings.ConnectionString)) return;

        var metadataPath = Path.IsPathRooted(_settings.MetadataPath)
            ? _settings.MetadataPath
            : Path.Combine(environment.ContentRootPath, _settings.MetadataPath);

        if (!File.Exists(metadataPath))
        {
            logger.LogWarning("1C metadata file not found: {MetadataPath}", metadataPath);
            return;
        }

        var metadata = JsonSerializer.Deserialize<OneCMetadata>(
            File.ReadAllText(metadataPath),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new OneCMetadata();
        metadata.Tables ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        metadata.Fields ??= new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        metadata.Queries ??= new Dictionary<string, OneCQuery>(StringComparer.OrdinalIgnoreCase);

        var queries = new Dictionary<string, RenderedQuery>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, query) in metadata.Queries)
        {
            if (string.IsNullOrWhiteSpace(name)) throw new InvalidOperationException("1C query name is required.");
            if (query.Parameters.Any(p => !ParameterRegex.IsMatch(p) || p.StartsWith("__", StringComparison.Ordinal)))
            {
                throw new InvalidOperationException($"Invalid parameter name in 1C query {name}.");
            }
            if (query.Parameters.Length != query.Parameters.Distinct(StringComparer.OrdinalIgnoreCase).Count())
            {
                throw new InvalidOperationException($"Duplicate parameter names in 1C query {name}.");
            }
            if (query.RequiredParameters.Any(p => !query.Parameters.Contains(p, StringComparer.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException($"Required parameter is not declared in 1C query {name}.");
            }

            queries[name] = new RenderedQuery(
                name,
                query.Description,
                RenderSql(query.Sql, metadata),
                query.Parameters,
                query.RequiredParameters);
        }

        _queries = queries;
    }

    public bool IsConfigured => _settings.Enabled
        && !string.IsNullOrWhiteSpace(_settings.ConnectionString)
        && _queries.Count > 0;

    public IReadOnlyList<OneCQueryDescriptor> GetQueries()
    {
        return _queries.Values
            .OrderBy(x => x.Name, StringComparer.Ordinal)
            .Select(x => new OneCQueryDescriptor(x.Name, x.Description, x.Parameters, x.RequiredParameters))
            .ToArray();
    }

    public async Task<OneCQueryResponse> ExecuteAsync(
        string queryName,
        IReadOnlyDictionary<string, string?> parameters,
        int limit,
        int offset,
        CancellationToken ct)
    {
        if (!_queries.TryGetValue(queryName, out var query))
        {
            throw new InvalidOperationException($"Unknown 1C query: {queryName}.");
        }

        var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in parameters)
        {
            var declared = query.Parameters.FirstOrDefault(p => p.Equals(key, StringComparison.OrdinalIgnoreCase));
            if (declared is null) throw new InvalidOperationException($"Unknown parameter {key} for 1C query {query.Name}.");
            values[declared] = value;
        }

        foreach (var required in query.RequiredParameters)
        {
            if (!values.TryGetValue(required, out var value) || string.IsNullOrWhiteSpace(value))
            {
                throw new InvalidOperationException($"Parameter {required} is required for 1C query {query.Name}.");
            }
        }

        var effectiveLimit = Math.Clamp(limit, 1, _settings.MaxRows);
        var effectiveOffset = Math.Max(0, offset);
        var sql = $"SELECT * FROM ({query.Sql}) AS q LIMIT @__limit OFFSET @__offset";

        await using var connection = new NpgsqlConnection(_settings.ConnectionString);
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = _settings.CommandTimeoutSeconds;

        foreach (var (name, value) in values)
        {
            command.Parameters.AddWithValue(name, value ?? (object)DBNull.Value);
        }
        command.Parameters.AddWithValue("__limit", effectiveLimit);
        command.Parameters.AddWithValue("__offset", effectiveOffset);

        var rows = new List<Dictionary<string, object?>>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var row = new Dictionary<string, object?>(StringComparer.Ordinal);
            for (var i = 0; i < reader.FieldCount; i++)
            {
                row[reader.GetName(i)] = reader.IsDBNull(i) ? null : reader.GetValue(i);
            }
            rows.Add(row);
        }

        return new OneCQueryResponse(query.Name, rows, rows.Count, effectiveLimit, effectiveOffset);
    }

    private static string RenderSql(string sql, OneCMetadata metadata)
    {
        var rendered = TokenRegex.Replace(sql, match => ResolveToken(match.Groups[1].Value.Trim(), metadata)).Trim();
        if (rendered.EndsWith(';')) rendered = rendered[..^1].TrimEnd();
        ValidateReadOnly(rendered);
        return rendered;
    }

    private static string ResolveToken(string token, OneCMetadata metadata)
    {
        var parts = token.Split('.');
        if (parts.Length == 2 && parts[0].Equals("tables", StringComparison.OrdinalIgnoreCase))
        {
            return ResolveValue(metadata.Tables, parts[1], token);
        }
        if (parts.Length == 3 && parts[0].Equals("fields", StringComparison.OrdinalIgnoreCase))
        {
            var fields = Lookup(metadata.Fields, parts[1]);
            return ResolveValue(fields, parts[2], token);
        }
        throw new InvalidOperationException($"Invalid 1C metadata token: {token}.");
    }

    private static T Lookup<T>(IReadOnlyDictionary<string, T> values, string key)
    {
        foreach (var (candidate, value) in values)
        {
            if (candidate.Equals(key, StringComparison.OrdinalIgnoreCase)) return value;
        }
        throw new InvalidOperationException($"1C metadata key not found: {key}.");
    }

    private static string ResolveValue(IReadOnlyDictionary<string, string> values, string key, string token)
    {
        var value = Lookup(values, key);
        if (!IdentifierRegex.IsMatch(value))
        {
            throw new InvalidOperationException($"Invalid SQL identifier for 1C metadata token {token}: {value}.");
        }
        return value;
    }

    private static void ValidateReadOnly(string sql)
    {
        if (sql.Contains(';'))
        {
            throw new InvalidOperationException("1C query must contain a single SELECT statement.");
        }

        var normalized = Regex.Replace(sql, @"'(?:''|[^'])*'", "''", RegexOptions.Compiled);
        normalized = Regex.Replace(normalized, @"/\*.*?\*/|--[^\r\n]*", string.Empty, RegexOptions.Singleline | RegexOptions.Compiled);

        if (!LeadingSelectRegex.IsMatch(normalized))
        {
            throw new InvalidOperationException("1C query must start with SELECT or WITH.");
        }

        foreach (var keyword in ForbiddenKeywords)
        {
            if (Regex.IsMatch(normalized, $@"\b{keyword}\b", RegexOptions.IgnoreCase | RegexOptions.Compiled))
            {
                throw new InvalidOperationException($"1C query contains forbidden keyword: {keyword}.");
            }
        }
    }

    private sealed record RenderedQuery(
        string Name,
        string Description,
        string Sql,
        IReadOnlyList<string> Parameters,
        IReadOnlyList<string> RequiredParameters);
}
