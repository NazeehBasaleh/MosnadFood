namespace MasnadFood.Api.Infrastructure.Health;

public interface IDatabaseReadinessChecker
{
    Task<bool> IsReadyAsync(CancellationToken cancellationToken);
}
