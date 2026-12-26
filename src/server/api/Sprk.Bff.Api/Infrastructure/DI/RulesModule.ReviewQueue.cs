using Sprk.Bff.Api.Services.Rules.Intake.ReviewQueue;

namespace Sprk.Bff.Api.Infrastructure.DI;

// The ReviewQueue area of the docketing rules engine (spaarke-rules-engine-r1 task 501): the queue's reads and the per-source check of fact values. The dispositions, the candidate
// store and the access check are the intake's registrations (RulesModule.Intake.cs, ADR-010).
public static partial class RulesModule
{
    static partial void AddReviewQueue(IServiceCollection services)
    {
        services.AddScoped<ReviewQueueService>();
        services.AddScoped<CandidateFactVisibility>();
    }
}
