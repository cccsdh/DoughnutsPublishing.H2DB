using DoughnutsPublishing.H2DB.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace DoughnutsPublishing.H2DB.EntityFrameworkCore;

/// <summary>H2 settings of a DbContext.</summary>
public sealed class H2DbContextOptionsBuilder(DbContextOptionsBuilder optionsBuilder)
    : RelationalDbContextOptionsBuilder<H2DbContextOptionsBuilder, H2OptionsExtension>(optionsBuilder)
{
    /// <summary>Repeats an operation that failed on a deadlock, a lock timeout or a lost connection.</summary>
    public H2DbContextOptionsBuilder EnableRetryOnFailure(int maxRetryCount = 6, TimeSpan? maxRetryDelay = null) =>
        ExecutionStrategy(d => new H2RetryingExecutionStrategy(d, maxRetryCount, maxRetryDelay ?? TimeSpan.FromSeconds(30)));
}
