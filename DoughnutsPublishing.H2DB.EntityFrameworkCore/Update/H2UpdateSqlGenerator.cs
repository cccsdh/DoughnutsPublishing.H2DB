using System.Text;
using Microsoft.EntityFrameworkCore.Update;

namespace DoughnutsPublishing.H2DB.EntityFrameworkCore.Update;

/// <summary>
/// INSERT, UPDATE and DELETE for SaveChanges. H2 has no RETURNING; it selects from the change instead:
/// <c>SELECT ... FROM FINAL TABLE (INSERT ...)</c>.
/// </summary>
public sealed class H2UpdateSqlGenerator(UpdateSqlGeneratorDependencies dependencies) : UpdateSqlGenerator(dependencies)
{
    public override ResultSetMapping AppendInsertOperation(StringBuilder sql, IReadOnlyModificationCommand command, int commandPosition, out bool requiresTransaction)
    {
        requiresTransaction = false;
        var writes = command.ColumnModifications.Where(c => c.IsWrite).ToList();
        var reads = command.ColumnModifications.Where(c => c.IsRead).ToList();
        if (reads.Count > 0) AppendSelect(sql, reads, "FINAL");
        AppendInsertCommandHeader(sql, command.TableName, command.Schema, writes);
        AppendValuesHeader(sql, writes);
        AppendValues(sql, command.TableName, command.Schema, writes);
        return End(sql, reads.Count > 0 ? ResultSetMapping.LastInResultSet : ResultSetMapping.NoResults);
    }

    public override ResultSetMapping AppendUpdateOperation(StringBuilder sql, IReadOnlyModificationCommand command, int commandPosition, out bool requiresTransaction)
    {
        requiresTransaction = false;
        var reads = command.ColumnModifications.Where(c => c.IsRead).ToList();
        AppendSelect(sql, reads, "FINAL");
        AppendUpdateCommandHeader(sql, command.TableName, command.Schema, command.ColumnModifications.Where(c => c.IsWrite).ToList());
        AppendWhereClause(sql, command.ColumnModifications.Where(c => c.IsCondition).ToList());
        return End(sql, reads.Count > 0 ? ResultSetMapping.LastInResultSet : ResultSetMapping.LastInResultSet | ResultSetMapping.ResultSetWithRowsAffectedOnly);
    }

    public override ResultSetMapping AppendDeleteOperation(StringBuilder sql, IReadOnlyModificationCommand command, int commandPosition, out bool requiresTransaction)
    {
        requiresTransaction = false;
        AppendSelect(sql, [], "OLD");
        AppendDeleteCommandHeader(sql, command.TableName, command.Schema);
        AppendWhereClause(sql, command.ColumnModifications.Where(c => c.IsCondition).ToList());
        return End(sql, ResultSetMapping.LastInResultSet | ResultSetMapping.ResultSetWithRowsAffectedOnly);
    }

    // Without columns to read, the number of changed rows
    private void AppendSelect(StringBuilder sql, IReadOnlyList<IColumnModification> reads, string rows) =>
        sql.Append("SELECT ")
            .Append(reads.Count == 0 ? "COUNT(*)" : string.Join(", ", reads.Select(r => SqlGenerationHelper.DelimitIdentifier(r.ColumnName))))
            .Append(" FROM ").Append(rows).Append(" TABLE (");

    // A result set means that the statement was wrapped
    private static ResultSetMapping End(StringBuilder sql, ResultSetMapping mapping)
    {
        if (mapping != ResultSetMapping.NoResults) sql.Append(')');
        sql.AppendLine(";");
        return mapping;
    }
}

/// <summary>One command per round trip, because the driver runs one statement at a time.</summary>
public sealed class H2ModificationCommandBatchFactory(ModificationCommandBatchFactoryDependencies dependencies) : IModificationCommandBatchFactory
{
    public ModificationCommandBatch Create() => new SingularModificationCommandBatch(dependencies);
}
