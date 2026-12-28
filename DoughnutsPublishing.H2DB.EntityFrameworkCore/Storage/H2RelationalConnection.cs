using System.Data.Common;
using DoughnutsPublishing.H2DB.Data;
using Microsoft.EntityFrameworkCore.Storage;

namespace DoughnutsPublishing.H2DB.EntityFrameworkCore.Storage;

public sealed class H2RelationalConnection(RelationalConnectionDependencies dependencies) : RelationalConnection(dependencies)
{
    protected override DbConnection CreateDbConnection() => new H2DbConnection(GetValidatedConnectionString());
}
