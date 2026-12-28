using System.Data.Common;
using DoughnutsPublishing.H2DB.Data;
using Microsoft.EntityFrameworkCore.Storage;

namespace DoughnutsPublishing.H2DB.EntityFrameworkCore.Storage;

public sealed class H2DatabaseCreator(RelationalDatabaseCreatorDependencies dependencies) : RelationalDatabaseCreator(dependencies)
{
    // The server says "Database not found" with one of these, depending on whether it may create databases
    private const int DatabaseNotFound = 90146, RemoteCreationNotAllowed = 90149;

    private const string CountTables = "SELECT COUNT(*) FROM INFORMATION_SCHEMA.TABLES WHERE TABLE_SCHEMA <> 'INFORMATION_SCHEMA'";

    public override bool Exists() => ExistsAsync().GetAwaiter().GetResult();

    public override async Task<bool> ExistsAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await using var connection = Connect(create: false);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (H2DbException ex) when (ex.Number is DatabaseNotFound or RemoteCreationNotAllowed)
        {
            return false;
        }
    }

    public override void Create() => CreateAsync().GetAwaiter().GetResult();

    public override async Task CreateAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = Connect(create: true);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
    }

    private H2DbConnection Connect(bool create)
    {
        var builder = new H2DbConnectionStringBuilder(Dependencies.Connection.ConnectionString) { Create = create, Pooling = false };
        return new H2DbConnection(builder.ConnectionString);
    }

    public override bool HasTables() => HasTablesAsync().GetAwaiter().GetResult();

    public override Task<bool> HasTablesAsync(CancellationToken cancellationToken = default) =>
        Dependencies.ExecutionStrategy.ExecuteAsync(Dependencies.Connection, async (_, connection, token) =>
        {
            await connection.OpenAsync(token).ConfigureAwait(false);
            try
            {
                var command = connection.DbConnection.CreateCommand();
                await using (command.ConfigureAwait(false))
                {
                    command.CommandText = CountTables;
                    command.Transaction = connection.CurrentTransaction?.GetDbTransaction();
                    return Convert.ToInt64(await command.ExecuteScalarAsync(token).ConfigureAwait(false)) > 0;
                }
            }
            finally
            {
                await connection.CloseAsync().ConfigureAwait(false);
            }
        }, null, cancellationToken);

    public override void Delete() => DeleteAsync().GetAwaiter().GetResult();

    /// <summary>Drops everything in the database. Its files go once the last connection to it closes.</summary>
    public override async Task DeleteAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = Connect(create: false);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "DROP ALL OBJECTS DELETE FILES";
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        if (Dependencies.Connection.DbConnection is H2DbConnection pooled) await H2DbConnection.ClearPoolAsync(pooled).ConfigureAwait(false);
    }
}
