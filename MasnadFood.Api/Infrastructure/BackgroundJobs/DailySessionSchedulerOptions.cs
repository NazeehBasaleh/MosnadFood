using System.ComponentModel.DataAnnotations;

namespace MasnadFood.Api.Infrastructure.BackgroundJobs;

/// <summary>
/// Bounded technical configuration for <see cref="DailySessionScheduler"/>.
/// Business opening/closing hours remain authoritative in <c>SystemSettings</c>
/// and immutable <c>DailySession</c> snapshots, never duplicated here.
/// </summary>
public sealed class DailySessionSchedulerOptions : IValidatableObject
{
    public const string SectionName = "DailySessionScheduler";

    public bool Enabled { get; init; } = true;

    [Range(1, 3600)]
    public int PollingIntervalSeconds { get; init; } = 15;

    [Range(1, 300)]
    public int FailureRetryInitialSeconds { get; init; } = 5;

    [Range(1, 3600)]
    public int FailureRetryMaximumSeconds { get; init; } = 60;

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (FailureRetryInitialSeconds > FailureRetryMaximumSeconds)
        {
            yield return new ValidationResult(
                "FailureRetryInitialSeconds must be less than or equal to FailureRetryMaximumSeconds.",
                [nameof(FailureRetryInitialSeconds), nameof(FailureRetryMaximumSeconds)]);
        }
    }
}
