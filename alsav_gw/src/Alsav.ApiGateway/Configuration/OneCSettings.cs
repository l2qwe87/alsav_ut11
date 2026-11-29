using System.ComponentModel.DataAnnotations;

namespace Alsav.ApiGateway.Configuration;

public sealed class OneCSettings
{
    public const string SectionName = "OneC";

    public bool Enabled { get; set; }
    public string ConnectionString { get; set; } = string.Empty;
    public string MetadataPath { get; set; } = "onec-metadata.json";
    [Range(1, 300)] public int CommandTimeoutSeconds { get; set; } = 30;
    [Range(1, 5000)] public int MaxRows { get; set; } = 500;
}

public sealed class OneCMetadata
{
    public Dictionary<string, string> Tables { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, Dictionary<string, string>> Fields { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, OneCQuery> Queries { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class OneCQuery
{
    public string Description { get; set; } = string.Empty;
    public string Sql { get; set; } = string.Empty;
    public string[] Parameters { get; set; } = [];
    public string[] RequiredParameters { get; set; } = [];
}
