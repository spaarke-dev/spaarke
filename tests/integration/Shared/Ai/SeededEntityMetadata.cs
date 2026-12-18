using System.Text.Json;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Dataverse.Models;

/// <summary>
/// An <see cref="IServiceScopeFactory"/> whose scopes resolve the real <see cref="MetadataService"/> over a cache seeded with
/// the given tables' metadata, so a consumer reads column types through the production path (a cache hit). A table that is
/// not seeded misses the cache and fails, because the Dataverse client behind it is a strict mock with no setups.
/// Used by the QueryDataverse node suites (#4179).
/// </summary>
/// <remarks>Global namespace, like <c>TestSessionOwner</c>: referenced from several suites.</remarks>
public static class SeededEntityMetadata
{
    private const string CacheKeyPrefix = "sdap:dv:entitymetadata:v2:";

    private static readonly JsonSerializerOptions CacheJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static IServiceScopeFactory ScopeFactory(params EntityMetadataDto[] tables)
    {
        var cache = new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions()));
        foreach (var table in tables)
            cache.SetString(CacheKeyPrefix + table.LogicalName.ToLowerInvariant(), JsonSerializer.Serialize(table, CacheJson));

        var services = new ServiceCollection();
        services.AddSingleton<IDistributedCache>(cache);
        services.AddScoped(_ => new MetadataService(
            new Mock<IDataverseService>(MockBehavior.Strict).Object, cache, NullLogger<MetadataService>.Instance));
        return services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();
    }

    /// <summary>A table's metadata with the given columns (logical name, attribute type, optional date behaviour).</summary>
    public static EntityMetadataDto Table(string logicalName, params AttributeDto[] columns) =>
        new(logicalName, logicalName + "id", "name", columns);

    public static AttributeDto Column(string logicalName, string attributeType, string? dateTimeBehavior = null, bool optionSet = false) =>
        new(logicalName, attributeType, Format: null, IsPrimaryName: false, IsPrimaryId: false,
            OptionSet: optionSet ? new OptionSetDto([new OptionDto(1, "One", null)]) : null,
            DateTimeBehavior: dateTimeBehavior);
}
