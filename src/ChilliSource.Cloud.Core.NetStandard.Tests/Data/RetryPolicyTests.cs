using Microsoft.Data.SqlClient;
using System;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace ChilliSource.Cloud.Core.Tests;

public class RetryPolicyTests
{
    /// <summary>
    /// SqlException has no public constructor, so build one through Microsoft.Data.SqlClient's internal factory.
    /// </summary>
    internal static SqlException CreateSqlException(params int[] numbers)
    {
        var errorCtor = typeof(SqlError).GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance)
            .OrderByDescending(c => c.GetParameters().Length)
            .First();
        var errors = (SqlErrorCollection)Activator.CreateInstance(typeof(SqlErrorCollection), nonPublic: true);
        var add = typeof(SqlErrorCollection).GetMethod("Add", BindingFlags.NonPublic | BindingFlags.Instance);

        foreach (var number in numbers)
        {
            var args = errorCtor.GetParameters().Select((p, i) =>
                i == 0 ? number
                : p.ParameterType == typeof(string) ? "test"
                : p.ParameterType == typeof(Exception) ? null
                : p.ParameterType.IsValueType ? Activator.CreateInstance(p.ParameterType)
                : null).ToArray();
            add.Invoke(errors, new[] { errorCtor.Invoke(args) });
        }

        var create = typeof(SqlException).GetMethods(BindingFlags.NonPublic | BindingFlags.Static)
            .Where(m => m.Name == "CreateException")
            .OrderBy(m => m.GetParameters().Length)
            .First();
        var createArgs = create.GetParameters().Select((p, i) =>
            i == 0 ? errors
            : p.ParameterType == typeof(string) ? "16.0.0"
            : p.ParameterType.IsValueType ? Activator.CreateInstance(p.ParameterType)
            : null).ToArray();
        return (SqlException)create.Invoke(null, createArgs);
    }

    private class FailingOperation
    {
        private readonly Func<Exception> _exception;
        private readonly int _failures;

        public FailingOperation(int failures, Func<Exception> exception)
        {
            _failures = failures;
            _exception = exception;
        }

        public int Calls { get; private set; }

        public int Run()
        {
            Calls++;
            if (Calls <= _failures) throw _exception();
            return Calls;
        }
    }

    private static RetryPolicy SqlPolicy(int retryCount) =>
        new RetryPolicy(SqlServerTransientErrorDetectionStrategy.Instance, new RetryStrategy(retryCount, TimeSpan.Zero, fastFirstRetry: true));

    [Theory]
    [InlineData(40613)] // Azure SQL database not currently available
    [InlineData(1205)]  // deadlock victim
    [InlineData(49918)]
    [InlineData(10928)]
    [InlineData(4060)]
    public void Detection_TransientNumber_IsTransient(int number)
    {
        Assert.True(SqlServerTransientErrorDetectionStrategy.Instance.IsTransient(CreateSqlException(number)));
    }

    [Theory]
    [InlineData(50000)] // RAISERROR default
    [InlineData(2627)]  // unique constraint
    [InlineData(547)]   // foreign key
    [InlineData(208)]   // invalid object name
    public void Detection_NonTransientNumber_IsNotTransient(int number)
    {
        Assert.False(SqlServerTransientErrorDetectionStrategy.Instance.IsTransient(CreateSqlException(number)));
    }

    [Fact]
    public void Detection_AnyTransientErrorInTheException_IsTransient()
    {
        Assert.True(SqlServerTransientErrorDetectionStrategy.Instance.IsTransient(CreateSqlException(50000, 1205)));
    }

    [Fact]
    public void Detection_OtherExceptions()
    {
        Assert.True(SqlServerTransientErrorDetectionStrategy.Instance.IsTransient(new TimeoutException()));
        Assert.False(SqlServerTransientErrorDetectionStrategy.Instance.IsTransient(new InvalidOperationException()));
        Assert.False(SqlServerTransientErrorDetectionStrategy.Instance.IsTransient(null));
    }

    [Fact]
    public void ExecuteAction_TransientFailures_RetriesUntilSuccess()
    {
        var operation = new FailingOperation(2, () => CreateSqlException(1205));

        var result = SqlPolicy(3).ExecuteAction(operation.Run);

        Assert.Equal(3, result);
        Assert.Equal(3, operation.Calls);
    }

    [Fact]
    public void ExecuteAction_RetriesNTimesThenRethrows()
    {
        var operation = new FailingOperation(int.MaxValue, () => CreateSqlException(1205));

        var ex = Assert.Throws<SqlException>(() => SqlPolicy(2).ExecuteAction(operation.Run));

        Assert.Equal(1205, ex.Number);
        Assert.Equal(3, operation.Calls); //the first attempt plus 2 retries
    }

    [Fact]
    public void ExecuteAction_NonTransientFailure_IsNotRetried()
    {
        var operation = new FailingOperation(int.MaxValue, () => CreateSqlException(2627));

        Assert.Throws<SqlException>(() => SqlPolicy(5).ExecuteAction(operation.Run));

        Assert.Equal(1, operation.Calls);
    }

    [Fact]
    public void ExecuteAction_ZeroRetries_RunsOnce()
    {
        var operation = new FailingOperation(int.MaxValue, () => new TimeoutException());

        Assert.Throws<TimeoutException>(() => SqlPolicy(0).ExecuteAction(operation.Run));

        Assert.Equal(1, operation.Calls);
    }

    [Fact]
    public void ExecuteAction_Action_IsRetried()
    {
        var operation = new FailingOperation(1, () => new TimeoutException());

        SqlPolicy(1).ExecuteAction(() => { operation.Run(); });

        Assert.Equal(2, operation.Calls);
    }

    [Fact]
    public async Task ExecuteAsync_RetriesNTimesThenRethrows()
    {
        var operation = new FailingOperation(int.MaxValue, () => CreateSqlException(40613));

        var ex = await Assert.ThrowsAsync<SqlException>(() => SqlPolicy(2).ExecuteAsync(async () => { await Task.Yield(); return operation.Run(); }));

        Assert.Equal(40613, ex.Number);
        Assert.Equal(3, operation.Calls);
    }

    [Fact]
    public async Task ExecuteAsync_TransientFailures_RetriesUntilSuccess()
    {
        var operation = new FailingOperation(1, () => new TimeoutException());

        await SqlPolicy(1).ExecuteAsync(async () => { await Task.Yield(); operation.Run(); });

        Assert.Equal(2, operation.Calls);
    }

    [Fact]
    public async Task ExecuteAsync_Cancelled_StopsRetrying()
    {
        using var cts = new CancellationTokenSource();
        var calls = 0;

        await Assert.ThrowsAsync<TimeoutException>(() => SqlPolicy(5).ExecuteAsync<int>(() =>
        {
            calls++;
            cts.Cancel();
            throw new TimeoutException();
        }, cts.Token));

        Assert.Equal(1, calls);
    }

    [Fact]
    public void ExecuteAction_WaitsTheIntervalAfterAFastFirstRetry()
    {
        var policy = new RetryPolicy(SqlServerTransientErrorDetectionStrategy.Instance, new RetryStrategy(2, TimeSpan.FromMilliseconds(200), fastFirstRetry: true));
        var operation = new FailingOperation(2, () => new TimeoutException());
        var watch = System.Diagnostics.Stopwatch.StartNew();

        policy.ExecuteAction(operation.Run);

        Assert.Equal(3, operation.Calls);
        Assert.InRange(watch.ElapsedMilliseconds, 190, 5000); //no wait before the first retry, one interval before the second
    }

    [Fact]
    public void RetryStrategyFactory_CreateFixed_KeepsSettings()
    {
        var strategy = RetryStrategyFactory.Get().CreateFixed(3, TimeSpan.FromSeconds(5), firstFastRetry: false);

        Assert.Equal(3, strategy.RetryCount);
        Assert.Equal(TimeSpan.FromSeconds(5), strategy.RetryInterval);
        Assert.False(strategy.FastFirstRetry);
        Assert.Equal(TimeSpan.FromSeconds(5), strategy.GetDelay(1));
    }

    [Fact]
    public void RetryStrategy_RejectsNegativeValues()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => RetryStrategyFactory.Get().CreateFixed(-1, TimeSpan.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(() => RetryStrategyFactory.Get().CreateFixed(1, TimeSpan.FromSeconds(-1)));
    }
}
