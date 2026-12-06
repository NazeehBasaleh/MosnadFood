using MasnadFood.Core.Contracts.Payments;

namespace MosnadFood.Web.Services.Api;

/// <summary>
/// Tracks stable client-generated <c>OperationId</c> values per pending idempotent financial command
/// (excess collection / payment reversal). Retrying the exact same logical command reuses the same
/// <c>OperationId</c>; resetting or starting another target record issues a brand new GUID.
/// </summary>
public sealed class IdempotentOperationTracker
{
    private readonly Dictionary<string, Guid> _pendingOperations = new(StringComparer.Ordinal);

    public Guid GetOrCreateOperationId(string operationKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationKey);

        if (_pendingOperations.TryGetValue(operationKey, out var existing))
        {
            return existing;
        }

        var created = Guid.NewGuid();
        _pendingOperations[operationKey] = created;
        return created;
    }

    public void CompleteOrReset(string operationKey)
    {
        if (string.IsNullOrWhiteSpace(operationKey))
        {
            return;
        }

        _pendingOperations.Remove(operationKey);
    }

    public CollectOrderExcessRequestDto BuildCollectRequest(
        int orderId,
        int expectedOrderRevision,
        string orderRowVersion,
        string? note)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(orderId, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(expectedOrderRevision, 1);
        ArgumentException.ThrowIfNullOrWhiteSpace(orderRowVersion);

        var key = BuildCollectKey(orderId, expectedOrderRevision);
        return new CollectOrderExcessRequestDto(
            OperationId: GetOrCreateOperationId(key),
            ExpectedOrderRevision: expectedOrderRevision,
            OrderRowVersion: orderRowVersion,
            Note: string.IsNullOrWhiteSpace(note) ? null : note.Trim());
    }

    public void CompleteCollect(int orderId, int expectedOrderRevision) =>
        CompleteOrReset(BuildCollectKey(orderId, expectedOrderRevision));

    public ReverseOrderPaymentRequestDto BuildReverseRequest(int paymentId, string reason)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(paymentId, 1);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);

        var key = BuildReverseKey(paymentId);
        return new ReverseOrderPaymentRequestDto(
            OperationId: GetOrCreateOperationId(key),
            Reason: reason.Trim());
    }

    public void CompleteReverse(int paymentId) =>
        CompleteOrReset(BuildReverseKey(paymentId));

    private static string BuildCollectKey(int orderId, int expectedOrderRevision) =>
        $"collect:{orderId}:{expectedOrderRevision}";

    private static string BuildReverseKey(int paymentId) =>
        $"reverse:{paymentId}";
}

/// <summary>
/// Non-reentrant Blazor UI submission guard to prevent duplicate mutations on rapid double-clicks.
/// </summary>
public sealed class AsyncSubmitGuard
{
    private int _isSubmitting;

    public bool IsSubmitting => Volatile.Read(ref _isSubmitting) == 1;

    public async Task<bool> TryExecuteAsync(Func<Task> action)
    {
        ArgumentNullException.ThrowIfNull(action);

        if (Interlocked.CompareExchange(ref _isSubmitting, 1, 0) != 0)
        {
            return false;
        }

        try
        {
            await action();
            return true;
        }
        finally
        {
            Volatile.Write(ref _isSubmitting, 0);
        }
    }
}
