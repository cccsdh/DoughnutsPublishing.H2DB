using System.Data.Common;
using DoughnutsPublishing.H2DB.EntityFrameworkCore;
using DoughnutsPublishing.H2DB.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Infrastructure;

// The namespace users of UseSqlServer and the like already have in scope
namespace Microsoft.EntityFrameworkCore;

public static class H2DbContextOptionsExtensions
{
    /// <summary>Uses an H2 server, e.g. <c>Server=localhost;Port=9092;Database=app;User=sa;Password=...</c>.</summary>
    public static DbContextOptionsBuilder UseH2(this DbContextOptionsBuilder options, string connectionString, Action<H2DbContextOptionsBuilder>? configure = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        return Apply(options, (H2OptionsExtension)Current(options).WithConnectionString(connectionString), configure);
    }

    /// <summary>Uses an existing connection, which the caller disposes.</summary>
    public static DbContextOptionsBuilder UseH2(this DbContextOptionsBuilder options, DbConnection connection, Action<H2DbContextOptionsBuilder>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return Apply(options, (H2OptionsExtension)Current(options).WithConnection(connection), configure);
    }

    public static DbContextOptionsBuilder<TContext> UseH2<TContext>(this DbContextOptionsBuilder<TContext> options, string connectionString,
        Action<H2DbContextOptionsBuilder>? configure = null) where TContext : DbContext =>
        (DbContextOptionsBuilder<TContext>)UseH2((DbContextOptionsBuilder)options, connectionString, configure);

    public static DbContextOptionsBuilder<TContext> UseH2<TContext>(this DbContextOptionsBuilder<TContext> options, DbConnection connection,
        Action<H2DbContextOptionsBuilder>? configure = null) where TContext : DbContext =>
        (DbContextOptionsBuilder<TContext>)UseH2((DbContextOptionsBuilder)options, connection, configure);

    private static H2OptionsExtension Current(DbContextOptionsBuilder options) => options.Options.FindExtension<H2OptionsExtension>() ?? new H2OptionsExtension();

    private static DbContextOptionsBuilder Apply(DbContextOptionsBuilder options, H2OptionsExtension extension, Action<H2DbContextOptionsBuilder>? configure)
    {
        ((IDbContextOptionsBuilderInfrastructure)options).AddOrUpdateExtension(extension);
        configure?.Invoke(new H2DbContextOptionsBuilder(options));
        return options;
    }
}
