using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Registry.QualityRules;
using Sprk.Onboarding.Job.Stages.Rows;
using Sprk.Onboarding.Job.Stages.Rows.Facts;
using Sprk.Onboarding.Job.Stages.Validate;
using Sprk.Onboarding.Job.Stages.Validate.Checks;
using Sprk.Onboarding.Job.Stages.Validate.Dedupe;
using Sprk.Onboarding.Job.Stages.Validate.EnvironmentChecks;

namespace Sprk.Onboarding.Job.Stages.Map;

/// <summary>
/// Registers the stages between the extract and the load (ADR-010: one feature-module extension, called once from
/// <see cref="OnboardingJobModule.AddOnboardingJob"/>). Nothing here is built for another stage.
/// </summary>
public static class ValidationServiceCollectionExtensions
{
    public static IServiceCollection AddOnboardingValidation(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOnboardingStage<MapStage>(StageNames.Map);
        services.AddOnboardingStage<ValidateStage>(StageNames.Validate);

        services.AddSingleton<IValidateOptions<ValidationOptions>, ValidationOptionsValidator>();
        services.AddOptions<ValidationOptions>().Bind(configuration.GetSection(ValidationOptions.SectionName)).ValidateOnStart();
        services.AddSingleton<MappedRowReader>();
        services.AddSingleton<DecisionLists>();
        services.AddSingleton<AcceptedRows>();
        services.AddSingleton<ValidationReportWriter>();
        services.AddSingleton<MappingSummaryReader>();
        services.AddSingleton<PolicyStep>();
        services.AddSingleton<OwnerStep>();
        services.AddSingleton<KeyIndexes>();
        services.AddSingleton<DedupeDecisions>();
        services.AddSingleton<ParentRecords>();
        services.AddSingleton<ParentCascade>();
        services.AddSingleton<MatchSides>();
        services.AddSingleton<MatchConfirmations>();
        services.AddSingleton<OwnerAnswers>();
        services.AddSingleton<IValidateOptions<ReservedUnitOptions>, ReservedUnitOptionsValidator>();
        services.AddOptions<ReservedUnitOptions>().Bind(configuration.GetSection(ReservedUnitOptions.SectionName)); // checked on first use: the other stages need no unit
        services.AddSingleton<RecordRuleRegistries>();
        services.AddSingleton<FieldMappingOfRun>();
        services.AddSingleton<IValidationCheck, SchemaCheck>();
        services.AddSingleton<IValidationCheck, VolumeCheck>();
        services.AddSingleton<IValidationCheck, ReferentialCheck>();
        services.AddSingleton<IValidationCheck, SourceKeyCheck>();
        services.AddSingleton<IValidationCheck, DedupeCheck>();
        services.AddSingleton<IValidationCheck, PlausibilityCheck>();
        services.AddSingleton<IValidationCheck, OwnerPreviewCheck>();
        services.AddSingleton<IValidationCheck, PeopleCheck>();
        services.AddSingleton<IValidationCheck, InvariantCheck>();
        services.AddSingleton<IValidationCheck, FieldMappingCheck>();
        services.AddSingleton<IValidationCheck, RoleCheck>();
        services.AddSingleton<IValidationCheck, AutomationCheck>();
        services.AddSingleton<IQualityRule, RequiredRule>();
        services.AddSingleton<IQualityRule, RangeRule>();
        services.AddSingleton<IQualityRule, OneOfRule>();
        services.AddSingleton<IQualityRule, DateOrderRule>();

        return services;
    }
}
