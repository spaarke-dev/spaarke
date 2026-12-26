using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;

namespace Spaarke.Dataverse.Ip.Registration;

/// <summary>
/// What the numbering loaders read, app-only: a record by id and a query. The BFF's create path passes <c>IGenericEntityService</c>
/// (the allocator never sees the caller: a caller may not read every row that holds a number); a registry host passes its own app-only
/// reads (<see cref="IpInvariantReads.FromQuery"/>).
/// </summary>
/// <param name="Record">One record by id, app-only.</param>
/// <param name="Query">One query, app-only; it also serves the set loaders (<see cref="IpRegistrySetLoaders"/>).</param>
public sealed record IpNumberReads(
    IpRecordLookup Record,
    Func<QueryExpression, CancellationToken, Task<EntityCollection>> Query);
