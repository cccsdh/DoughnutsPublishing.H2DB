using DoughnutsPublishing.H2DB.Data;
using Microsoft.EntityFrameworkCore.Storage;

namespace DoughnutsPublishing.H2DB.EntityFrameworkCore;

/// <summary>Repeats an operation after an error that <see cref="H2DbException.IsTransient"/> marks as temporary.</summary>
public class H2RetryingExecutionStrategy(ExecutionStrategyDependencies dependencies, int maxRetryCount, TimeSpan maxRetryDelay)
    : ExecutionStrategy(dependencies, maxRetryCount, maxRetryDelay)
{
    protected override bool ShouldRetryOn(Exception exception) => exception is H2DbException { IsTransient: true };
}
