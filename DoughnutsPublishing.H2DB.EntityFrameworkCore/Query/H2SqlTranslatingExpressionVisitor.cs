using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore.Query;

namespace DoughnutsPublishing.H2DB.EntityFrameworkCore.Query;

public sealed class H2SqlTranslatingExpressionVisitorFactory(RelationalSqlTranslatingExpressionVisitorDependencies dependencies)
    : IRelationalSqlTranslatingExpressionVisitorFactory
{
    public RelationalSqlTranslatingExpressionVisitor Create(QueryCompilationContext context, QueryableMethodTranslatingExpressionVisitor visitor) =>
        new H2SqlTranslatingExpressionVisitor(dependencies, context, visitor);
}

public sealed class H2SqlTranslatingExpressionVisitor(RelationalSqlTranslatingExpressionVisitorDependencies dependencies, QueryCompilationContext context,
    QueryableMethodTranslatingExpressionVisitor visitor) : RelationalSqlTranslatingExpressionVisitor(dependencies, context, visitor)
{
    protected override Expression VisitBinary(BinaryExpression binary)
    {
        // Date arithmetic with operators would be given the type of its left side. Refused rather than wrong: use AddDays and so on.
        if (binary.NodeType is ExpressionType.Add or ExpressionType.Subtract && IsDate(binary.Left.Type)) return QueryCompilationContext.NotTranslatedExpression;
        return base.VisitBinary(binary);
    }

    private static bool IsDate(Type type) => (Nullable.GetUnderlyingType(type) ?? type) is var t
        && (t == typeof(DateTime) || t == typeof(DateTimeOffset) || t == typeof(TimeOnly) || t == typeof(DateOnly));
}
