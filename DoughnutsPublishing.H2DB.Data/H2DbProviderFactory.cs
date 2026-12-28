using System.Data.Common;

namespace DoughnutsPublishing.H2DB.Data;

public sealed class H2DbProviderFactory : DbProviderFactory
{
    public static readonly H2DbProviderFactory Instance = new();
    private H2DbProviderFactory() { }

    public override DbConnection CreateConnection() => new H2DbConnection();
    public override DbCommand CreateCommand() => new H2DbCommand();
    public override DbParameter CreateParameter() => new H2DbParameter();
    public override DbConnectionStringBuilder CreateConnectionStringBuilder() => new H2DbConnectionStringBuilder();
}
