/*
Replaces the parts of MS Enterprise Library 6 Transient Fault Handling that this library used (FixedInterval, RetryPolicy and
SqlDatabaseTransientErrorDetectionStrategy). The Enterprise Library strategy recognises System.Data.SqlClient.SqlException only,
so it never detected a transient error from the Microsoft.Data.SqlClient connections used here.
*/

using Microsoft.Data.SqlClient;
using System;
using System.Collections.Frozen;
using System.Threading;
using System.Threading.Tasks;

namespace ChilliSource.Cloud.Core;

/// <summary>
/// A fixed interval retry strategy: retry up to <see cref="RetryCount"/> times, waiting <see cref="RetryInterval"/> between attempts.
/// Create one with <see cref="RetryStrategyFactory.CreateFixed"/>.
/// </summary>
public sealed class RetryStrategy
{
    internal RetryStrategy(int retryCount, TimeSpan retryInterval, bool fastFirstRetry)
    {
        if (retryCount < 0) throw new ArgumentOutOfRangeException(nameof(retryCount), "The retry count cannot be negative.");
        if (retryInterval < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(retryInterval), "The retry interval cannot be negative.");

        RetryCount = retryCount;
        RetryInterval = retryInterval;
        FastFirstRetry = fastFirstRetry;
    }

    /// <summary>
    /// The number of retries after the first attempt.
    /// </summary>
    public int RetryCount { get; }

    /// <summary>
    /// The time to wait before each retry.
    /// </summary>
    public TimeSpan RetryInterval { get; }

    /// <summary>
    /// True to make the first retry immediately. Later retries still wait <see cref="RetryInterval"/>.
    /// </summary>
    public bool FastFirstRetry { get; }

    /// <summary>
    /// The delay before retry number <paramref name="retryNumber"/> (1 for the first retry).
    /// </summary>
    internal TimeSpan GetDelay(int retryNumber) => retryNumber == 1 && FastFirstRetry ? TimeSpan.Zero : RetryInterval;
}

/// <summary>
/// Decides whether an exception is transient, i.e. whether the operation that threw it is worth retrying.
/// </summary>
internal interface ITransientErrorDetectionStrategy
{
    bool IsTransient(Exception ex);
}

/// <summary>
/// Detects transient SQL Server errors from Microsoft.Data.SqlClient, plus <see cref="TimeoutException"/>.
/// </summary>
internal sealed class SqlServerTransientErrorDetectionStrategy : ITransientErrorDetectionStrategy
{
    public static readonly SqlServerTransientErrorDetectionStrategy Instance = new SqlServerTransientErrorDetectionStrategy();

    /// <summary>
    /// The error numbers EF Core's SqlServerTransientExceptionDetector retries on, as of EF Core 10.0.16.
    /// </summary>
    internal static readonly FrozenSet<int> TransientErrorNumbers = new[]
    {
        20, 64, 121, 233, 539, 601, 615, 617, 669, 921, 926, 927, 941, 952, 982, 988, 997, 1203, 1204, 1205, 1215,
        1216, 1221, 1222, 1232, 1404, 1413, 1421, 1438, 1532, 1533, 1534, 1535, 1807, 2021, 2816, 3429, 3635, 3935,
        3941, 3947, 3948, 3950, 3953, 3957, 3960, 3966, 3980, 4060, 4117, 4184, 4221, 5280, 5529, 6292, 7951, 8628,
        8645, 8651, 9020, 9515, 9985, 10053, 10054, 10060, 10922, 10928, 10929, 10930, 10936, 11001, 11539, 14355,
        14817, 14868, 14906, 16528, 16554, 16555, 17065, 17066, 17067, 17197, 17889, 18401, 18858, 19413, 19416,
        19494, 20041, 21503, 22225, 22226, 22335, 22353, 22355, 22358, 22427, 22430, 22491, 22493, 22498, 22754,
        22758, 22759, 22760, 22984, 25003, 25738, 25740, 30080, 30085, 33123, 35216, 35218, 35256, 35293, 37202,
        37327, 39025, 39108, 39110, 39151, 39152, 40106, 40143, 40189, 40197, 40501, 40540, 40613, 40623, 40642,
        40648, 40671, 40675, 40890, 40903, 40918, 40938, 41301, 41302, 41305, 41325, 41339, 41383, 41614, 41619,
        41640, 41700, 41701, 41823, 41839, 41840, 42029, 42108, 42109, 45153, 45156, 45157, 45161, 45179, 45182,
        45319, 45547, 47132, 47137, 47139, 49510, 49802, 49918, 49919, 49920, 49977, 49983
    }.ToFrozenSet();

    public bool IsTransient(Exception ex)
    {
        if (ex is SqlException sqlException)
        {
            foreach (SqlError error in sqlException.Errors)
            {
                if (TransientErrorNumbers.Contains(error.Number)) return true;
            }

            return false;
        }

        return ex is TimeoutException;
    }
}

/// <summary>
/// Runs an operation and retries it, following a <see cref="RetryStrategy"/>, while it throws transient exceptions.
/// When the exception is not transient or the retries are used up, the last exception is rethrown unchanged.
/// </summary>
internal sealed class RetryPolicy
{
    private readonly ITransientErrorDetectionStrategy _detectionStrategy;
    private readonly RetryStrategy _retryStrategy;

    public RetryPolicy(ITransientErrorDetectionStrategy detectionStrategy, RetryStrategy retryStrategy)
    {
        _detectionStrategy = detectionStrategy ?? throw new ArgumentNullException(nameof(detectionStrategy));
        _retryStrategy = retryStrategy ?? throw new ArgumentNullException(nameof(retryStrategy));
    }

    /// <summary>
    /// A fixed interval policy with a fast first retry.
    /// </summary>
    public RetryPolicy(ITransientErrorDetectionStrategy detectionStrategy, int retryCount, TimeSpan retryInterval)
        : this(detectionStrategy, new RetryStrategy(retryCount, retryInterval, fastFirstRetry: true))
    {
    }

    public void ExecuteAction(Action action)
    {
        if (action == null) throw new ArgumentNullException(nameof(action));
        ExecuteAction<object>(() => { action(); return null; });
    }

    public T ExecuteAction<T>(Func<T> func)
    {
        if (func == null) throw new ArgumentNullException(nameof(func));

        for (var retryNumber = 1; ; retryNumber++)
        {
            try
            {
                return func();
            }
            catch (Exception ex) when (ShouldRetry(retryNumber, ex))
            {
                var delay = _retryStrategy.GetDelay(retryNumber);
                if (delay > TimeSpan.Zero) Thread.Sleep(delay);
            }
        }
    }

    public Task ExecuteAsync(Func<Task> taskFunc, CancellationToken cancellationToken = default)
    {
        if (taskFunc == null) throw new ArgumentNullException(nameof(taskFunc));
        return ExecuteAsync<object>(async () => { await taskFunc().ConfigureAwait(false); return null; }, cancellationToken);
    }

    public async Task<T> ExecuteAsync<T>(Func<Task<T>> taskFunc, CancellationToken cancellationToken = default)
    {
        if (taskFunc == null) throw new ArgumentNullException(nameof(taskFunc));

        for (var retryNumber = 1; ; retryNumber++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return await taskFunc().ConfigureAwait(false);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested && ShouldRetry(retryNumber, ex))
            {
                var delay = _retryStrategy.GetDelay(retryNumber);
                if (delay > TimeSpan.Zero) await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private bool ShouldRetry(int retryNumber, Exception ex) => retryNumber <= _retryStrategy.RetryCount && _detectionStrategy.IsTransient(ex);
}
