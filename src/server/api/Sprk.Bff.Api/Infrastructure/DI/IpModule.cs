using Sprk.Bff.Api.Api.Filters;

namespace Sprk.Bff.Api.Infrastructure.DI;

/// <summary>
/// spaarke-ip-module-r1 task 021: the IP module's DI home (ADR-010). It registers only what the IP feature needs: today nothing.
/// The IP rules (<c>Services/Ip/</c>), the normaliser and the key-field change are static, and the IP creates use the shared
/// <c>RecordCreationService</c> and <c>IDataverseUserClient</c>, which are registered unconditionally elsewhere.
/// </summary>
/// <remarks>
/// <para>Later IP tasks (027, 028, 036, 051, 061 to 064) add their registrations here, each with its own justification.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: <c>FinanceModule</c> and the other feature modules, which
/// hold their own features only. Extension: putting IP registrations into another feature's module would tie two features'
/// wiring together. Cost of doing nothing: the IP tasks scheduled in later waves would each pick a different module to edit,
/// and parallel tasks would collide in an unrelated file.</para>
/// </remarks>
public static class IpModule
{
    /// <summary>Registers the IP module's services (none in task 021).</summary>
    public static IServiceCollection AddIpModule(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        // Task 027 (FR-27): the IP role names, read from configuration (section "Ip"); defaults are the owner's names (2026-12-08). No
        // ValidateOnStart: nothing is demanded of a stamp, and a blank administrator role name refuses every caller (fail closed).
        services.AddOptions<IpAdminOptions>().BindConfiguration(IpAdminOptions.SectionName);

        return services;
    }
}
