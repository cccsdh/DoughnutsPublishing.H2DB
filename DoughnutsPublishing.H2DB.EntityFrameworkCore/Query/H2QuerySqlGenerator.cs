using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;

namespace DoughnutsPublishing.H2DB.EntityFrameworkCore.Query;

public sealed class H2QuerySqlGeneratorFactory(QuerySqlGeneratorDependencies dependencies) : IQuerySqlGeneratorFactory
{
    public QuerySqlGenerator Create() => new H2QuerySqlGenerator(dependencies);
}

public sealed class H2QuerySqlGenerator(QuerySqlGeneratorDependencies dependencies) : QuerySqlGenerator(dependencies)
{
    protected override string GetOperator(SqlBinaryExpression binary) =>
        binary.OperatorType == ExpressionType.Add && binary.Type == typeof(string) ? " || " : base.GetOperator(binary);

    protected override Expression VisitSqlBinary(SqlBinaryExpression binary)
    {
        var isBool = (Nullable.GetUnderlyingType(binary.Type) ?? binary.Type) == typeof(bool);
        switch (binary.OperatorType)
        {
            // H2 has functions instead of bit operators
            case ExpressionType.And when !isBool: return Call("BITAND");
            case ExpressionType.Or when !isBool: return Call("BITOR");
            case ExpressionType.ExclusiveOr when !isBool: return Call("BITXOR");
            case ExpressionType.And: return Infix(" AND ");
            case ExpressionType.Or: return Infix(" OR ");
            case ExpressionType.ExclusiveOr: return Infix(" <> ");
            // Dividing two NUMERICs can lose decimals, or give more digits than .NET's decimal holds
            case ExpressionType.Divide when (Nullable.GetUnderlyingType(binary.Type) ?? binary.Type) == typeof(decimal):
                Sql.Append("CAST(CAST(");
                Visit(binary.Left);
                Sql.Append(" AS DECFLOAT(28)) / CAST(");
                Visit(binary.Right);
                Sql.Append(" AS DECFLOAT(28)) AS DECFLOAT(28))");
                return binary;
            default: return base.VisitSqlBinary(binary);
        }

        Expression Call(string function)
        {
            Sql.Append(function).Append("(");
            Visit(binary.Left);
            Sql.Append(", ");
            Visit(binary.Right);
            Sql.Append(")");
            return binary;
        }

        Expression Infix(string op)
        {
            Sql.Append("((");
            Visit(binary.Left);
            Sql.Append(")").Append(op).Append("(");
            Visit(binary.Right);
            Sql.Append("))");
            return binary;
        }
    }

    protected override Expression VisitSqlUnary(SqlUnaryExpression unary)
    {
        if (unary.OperatorType is not (ExpressionType.Not or ExpressionType.OnesComplement) || (Nullable.GetUnderlyingType(unary.Type) ?? unary.Type) == typeof(bool))
            return base.VisitSqlUnary(unary);
        Sql.Append("BITNOT(");
        Visit(unary.Operand);
        Sql.Append(")");
        return unary;
    }

    protected override void GenerateLike(LikeExpression like, bool negated)
    {
        base.GenerateLike(like, negated);
        // Unless told otherwise, H2 treats a backslash as the escape character
        if (like.EscapeChar == null) Sql.Append(" ESCAPE ''");
    }

    protected override Expression VisitProjection(ProjectionExpression projection)
    {
        // H2 cannot tell the type of a bare parameter
        if (projection.Expression is not SqlParameterExpression { TypeMapping: { } mapping } parameter) return base.VisitProjection(projection);
        Sql.Append("CAST(");
        Visit(parameter);
        Sql.Append(" AS ").Append(mapping.StoreType).Append(")");
        if (projection.Alias.Length > 0) Sql.Append(AliasSeparator).Append(Dependencies.SqlGenerationHelper.DelimitIdentifier(projection.Alias));
        return projection;
    }

    protected override Expression VisitCrossApply(CrossApplyExpression apply) => throw NoLateral();
    protected override Expression VisitOuterApply(OuterApplyExpression apply) => throw NoLateral();
    private static InvalidOperationException NoLateral() =>
        new("This query needs a lateral join (APPLY), which H2 does not have. Rewrite it, or load the related rows separately.");

    /// <summary>
    /// H2 has no UPDATE ... FROM. With other tables involved, they go into a subquery: once to choose the rows, and once for each
    /// new value that reads them.
    /// </summary>
    protected override Expression VisitUpdate(UpdateExpression update)
    {
        var select = update.SelectExpression;
        if (select.Tables.Count <= 1) return base.VisitUpdate(update);
        if (select is not { Offset: null, Limit: null, Having: null, Orderings.Count: 0, GroupBy.Count: 0, IsDistinct: false })
            throw new InvalidOperationException("This ExecuteUpdate is too complex for H2. Select the keys first, then update by key.");

        Sql.Append("UPDATE ");
        Visit(update.Table);
        Sql.AppendLine().Append("SET ");
        for (var i = 0; i < update.ColumnValueSetters.Count; i++)
        {
            if (i > 0) Sql.Append(",").AppendLine();
            var setter = update.ColumnValueSetters[i];
            Sql.Append(Dependencies.SqlGenerationHelper.DelimitIdentifier(setter.Column.Name)).Append(" = ");
            if (new OtherTableFinder(update.Table.Alias!).Found(setter.Value))
            {
                Sql.Append("(SELECT ");
                Visit(setter.Value);
                Others();
                Sql.Append(")");
            }
            else
            {
                Visit(setter.Value);
            }
        }
        Sql.AppendLine().Append("WHERE EXISTS (SELECT 1");
        Others();
        Sql.Append(")");
        return update;

        // FROM and WHERE over every table but the updated one, which the outer statement supplies
        void Others()
        {
            var predicate = select.Predicate;
            var first = true;
            Sql.AppendLine().Append("FROM ");
            foreach (var table in select.Tables)
            {
                var join = table as JoinExpressionBase;
                if ((join?.Table ?? table).Alias == update.Table.Alias)
                {
                    Lift(table);
                }
                else if (first)
                {
                    if (join is LeftJoinExpression) throw new InvalidOperationException("ExecuteUpdate with an optional relationship is not supported on H2. Select the keys first, then update by key.");
                    Lift(table);
                    Visit(join?.Table ?? table);
                    first = false;
                }
                else
                {
                    Sql.AppendLine();
                    Visit(table);
                }
            }
            if (predicate == null) return;
            Sql.AppendLine().Append("WHERE ");
            Visit(predicate);

            void Lift(TableExpressionBase table)
            {
                if (table is PredicateJoinExpressionBase { JoinPredicate: { } on })
                    predicate = predicate == null ? on : new SqlBinaryExpression(ExpressionType.AndAlso, on, predicate, typeof(bool), on.TypeMapping);
            }
        }
    }

    /// <summary>Whether an expression reads a table other than the given one.</summary>
    private sealed class OtherTableFinder(string alias) : ExpressionVisitor
    {
        private bool _found;

        public bool Found(Expression expression)
        {
            Visit(expression);
            return _found;
        }

        protected override Expression VisitExtension(Expression node)
        {
            if (node is ColumnExpression column) { _found |= column.TableAlias != alias; return node; }
            // A subquery brings its own tables. Treating it as a reader of others is correct either way, only slower.
            if (node is SelectExpression) { _found = true; return node; }
            return base.VisitExtension(node);
        }
    }
}
