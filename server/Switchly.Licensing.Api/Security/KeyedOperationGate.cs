namespace Switchly.Licensing.Api.Security;

public sealed class KeyedOperationGate<TKey>
    where TKey : notnull
{
    private const int StripeCount = 64;
    private readonly SemaphoreSlim[] _stripes =
        Enumerable.Range(0, StripeCount)
            .Select(_ => new SemaphoreSlim(1, 1))
            .ToArray();

    public async Task<T> RunAsync<T>(
        TKey key,
        Func<Task<T>> operation,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(operation);
        var gate = _stripes[GetStripeIndex(key)];
        await gate.WaitAsync(cancellationToken);
        try
        {
            return await operation();
        }
        finally
        {
            gate.Release();
        }
    }

    private static int GetStripeIndex(TKey key)
    {
        var hash = EqualityComparer<TKey>.Default.GetHashCode(key);
        return (hash & int.MaxValue) % StripeCount;
    }
}
