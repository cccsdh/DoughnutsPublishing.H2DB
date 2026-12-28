using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;

namespace DoughnutsPublishing.H2DB.EntityFrameworkCore.Query;

public sealed class H2MethodCallTranslatorProvider : RelationalMethodCallTranslatorProvider
{
    public H2MethodCallTranslatorProvider(RelationalMethodCallTranslatorProviderDependencies dependencies) : base(dependencies) =>
        AddTranslators([
            new H2StringMethodTranslator(dependencies.SqlExpressionFactory),
            new H2MathTranslator(dependencies.SqlExpressionFactory),
            new H2DateMethodTranslator(dependencies.SqlExpressionFactory, dependencies.RelationalTypeMappingSource)
        ]);
}

public sealed class H2MemberTranslatorProvider : RelationalMemberTranslatorProvider
{
    public H2MemberTranslatorProvider(RelationalMemberTranslatorProviderDependencies dependencies) : base(dependencies) =>
        AddTranslators([new H2MemberTranslator(dependencies.SqlExpressionFactory)]);
}

internal static class SqlFactoryExtensions
{
    /// <summary>A function that is NULL when any argument is.</summary>
    public static SqlExpression Call(this ISqlExpressionFactory sql, string name, Type type, RelationalTypeMapping? mapping, params SqlExpression[] args) =>
        sql.Function(name, args, nullable: true, argumentsPropagateNullability: args.Select(a => a is not SqlFragmentExpression), type, mapping);
}

internal sealed class H2StringMethodTranslator(ISqlExpressionFactory sql) : IMethodCallTranslator
{
    private static readonly HashSet<Type> PrintedAlike =
        [typeof(sbyte), typeof(byte), typeof(short), typeof(ushort), typeof(int), typeof(uint), typeof(long), typeof(ulong), typeof(decimal), typeof(Guid)];

    public SqlExpression? Translate(SqlExpression? instance, MethodInfo method, IReadOnlyList<SqlExpression> arguments, IDiagnosticsLogger<DbLoggerCategory.Query> logger)
    {
        if (method.Name == nameof(ToString) && arguments.Count == 0 && instance != null && PrintedAlike.Contains(Nullable.GetUnderlyingType(instance.Type) ?? instance.Type))
            return sql.Convert(instance, typeof(string));
        if (method.DeclaringType != typeof(string)) return null;

        if (instance == null)
        {
            return method.Name == nameof(string.IsNullOrWhiteSpace)
                ? sql.OrElse(sql.IsNull(arguments[0]), sql.Equal(sql.Call("TRIM", typeof(string), arguments[0].TypeMapping, arguments[0]), sql.Constant("")))
                : null;
        }

        var mapping = instance.TypeMapping;
        switch (method.Name)
        {
            case nameof(string.ToUpper) or nameof(string.ToUpperInvariant) when arguments.Count == 0: return Same("UPPER");
            case nameof(string.ToLower) or nameof(string.ToLowerInvariant) when arguments.Count == 0: return Same("LOWER");
            case nameof(string.Trim) when arguments.Count == 0: return Same("TRIM");
            case nameof(string.TrimStart) when arguments.Count == 0: return Same("LTRIM");
            case nameof(string.TrimEnd) when arguments.Count == 0: return Same("RTRIM");
            case nameof(string.Substring):
                var start = sql.Add(arguments[0], sql.Constant(1));
                return arguments.Count == 1 ? Same("SUBSTRING", start) : Same("SUBSTRING", start, arguments[1]);
            case nameof(string.Replace) when arguments.Count == 2 && arguments[0].Type == typeof(string):
                return Same("REPLACE", Text(arguments[0]), Text(arguments[1]));
            case nameof(string.IndexOf) when arguments.Count == 1 && arguments[0].Type == typeof(string):
                return sql.Subtract(Locate(Text(arguments[0])), sql.Constant(1));
            case nameof(string.Contains) or nameof(string.StartsWith) or nameof(string.EndsWith) when arguments.Count == 1 && arguments[0].Type == typeof(string):
                return Match(method.Name, Text(arguments[0]));
            default: return null;
        }

        SqlExpression Same(string function, params SqlExpression[] more) => sql.Call(function, typeof(string), mapping, [instance, .. more]);
        SqlExpression Text(SqlExpression e) => sql.ApplyTypeMapping(e, mapping)!;
        SqlExpression Locate(SqlExpression pattern) => sql.Call("LOCATE", typeof(int), null, pattern, instance);

        SqlExpression Match(string kind, SqlExpression pattern)
        {
            // LIKE with a known pattern can use an index for StartsWith
            if (pattern is SqlConstantExpression { Value: string text })
            {
                var escaped = text.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
                var like = sql.Constant((kind == nameof(string.StartsWith) ? "" : "%") + escaped + (kind == nameof(string.EndsWith) ? "" : "%"), mapping);
                return escaped == text ? sql.Like(instance, like) : sql.Like(instance, like, sql.Constant("\\"));
            }
            if (kind == nameof(string.Contains)) return sql.GreaterThan(Locate(pattern), sql.Constant(0));
            var length = sql.Call("CHAR_LENGTH", typeof(int), null, pattern);
            return sql.Equal(Same(kind == nameof(string.StartsWith) ? "LEFT" : "RIGHT", length), pattern);
        }
    }
}

internal sealed class H2MathTranslator(ISqlExpressionFactory sql) : IMethodCallTranslator
{
    private static readonly Dictionary<string, string> Functions = new()
    {
        [nameof(Math.Abs)] = "ABS", [nameof(Math.Ceiling)] = "CEILING", [nameof(Math.Floor)] = "FLOOR", [nameof(Math.Sqrt)] = "SQRT",
        [nameof(Math.Pow)] = "POWER", [nameof(Math.Exp)] = "EXP", [nameof(Math.Log10)] = "LOG10", [nameof(Math.Truncate)] = "TRUNC",
        [nameof(Math.Max)] = "GREATEST", [nameof(Math.Min)] = "LEAST", [nameof(Math.Sign)] = "SIGN"
    };

    public SqlExpression? Translate(SqlExpression? instance, MethodInfo method, IReadOnlyList<SqlExpression> arguments, IDiagnosticsLogger<DbLoggerCategory.Query> logger)
    {
        if (method.DeclaringType != typeof(Math)) return null;
        // Math.Round is left out: .NET rounds halves to even, H2 away from zero
        if (!Functions.TryGetValue(method.Name, out var function)) return null;
        var mapping = ExpressionExtensions.InferTypeMapping(arguments.ToArray());
        var args = arguments.Select(a => sql.ApplyTypeMapping(a, mapping)!).ToArray();
        return sql.Call(function, method.ReturnType, method.ReturnType == args[0].Type ? mapping : null, args);
    }
}

internal sealed class H2DateMethodTranslator(ISqlExpressionFactory sql, IRelationalTypeMappingSource types) : IMethodCallTranslator
{
    private static readonly Dictionary<string, double> Microseconds = new()
    {
        [nameof(DateTime.AddDays)] = 86_400_000_000, [nameof(DateTime.AddHours)] = 3_600_000_000, [nameof(DateTime.AddMinutes)] = 60_000_000,
        [nameof(DateTime.AddSeconds)] = 1_000_000, [nameof(DateTime.AddMilliseconds)] = 1_000
    };

    public SqlExpression? Translate(SqlExpression? instance, MethodInfo method, IReadOnlyList<SqlExpression> arguments, IDiagnosticsLogger<DbLoggerCategory.Query> logger)
    {
        if (instance == null || arguments.Count != 1) return null;
        var type = method.DeclaringType;
        if (type != typeof(DateTime) && type != typeof(DateTimeOffset) && type != typeof(DateOnly)) return null;

        if (method.Name is nameof(DateTime.AddMonths) or nameof(DateTime.AddYears)) return Add(method.Name == nameof(DateTime.AddMonths) ? "MONTH" : "YEAR", arguments[0]);
        if (type == typeof(DateOnly)) return method.Name == nameof(DateOnly.AddDays) ? Add("DAY", arguments[0]) : null;
        if (!Microseconds.TryGetValue(method.Name, out var factor)) return null;

        // The amount is a double, so a fraction of a day must not be lost
        var amount = arguments[0] is SqlConstantExpression { Value: double constant }
            ? sql.Constant((long)Math.Round(constant * factor))
            : sql.Convert(sql.Multiply(arguments[0], sql.Constant(factor)), typeof(long), types.FindMapping(typeof(long)));
        return Add("MICROSECOND", amount);

        SqlExpression Add(string unit, SqlExpression value) =>
            sql.Call("DATEADD", instance.Type, instance.TypeMapping, sql.Fragment(unit), sql.ApplyDefaultTypeMapping(value)!, instance);
    }
}

internal sealed class H2MemberTranslator(ISqlExpressionFactory sql) : IMemberTranslator
{
    private static readonly Dictionary<string, string> Parts = new()
    {
        [nameof(DateTime.Year)] = "YEAR", [nameof(DateTime.Month)] = "MONTH", [nameof(DateTime.Day)] = "DAY_OF_MONTH", [nameof(DateTime.Hour)] = "HOUR",
        [nameof(DateTime.Minute)] = "MINUTE", [nameof(DateTime.Second)] = "SECOND", [nameof(DateTime.DayOfYear)] = "DAY_OF_YEAR"
    };

    // Going through the epoch, because a cast would convert to the session's time zone
    private const string UtcNow = "(TIMESTAMP '1970-01-01 00:00:00' + (CURRENT_TIMESTAMP(6) - TIMESTAMP WITH TIME ZONE '1970-01-01 00:00:00+00'))";

    public SqlExpression? Translate(SqlExpression? instance, MemberInfo member, Type returnType, IDiagnosticsLogger<DbLoggerCategory.Query> logger)
    {
        var type = member.DeclaringType;
        if (type == typeof(string) && member.Name == nameof(string.Length) && instance != null) return sql.Call("CHAR_LENGTH", returnType, null, instance);
        if (type != typeof(DateTime) && type != typeof(DateTimeOffset) && type != typeof(DateOnly) && type != typeof(TimeOnly)) return null;

        if (instance == null)
        {
            return member.Name switch
            {
                nameof(DateTime.UtcNow) => sql.Fragment(type == typeof(DateTime) ? UtcNow : "(CURRENT_TIMESTAMP(6) AT TIME ZONE 'UTC')", returnType),
                nameof(DateTime.Now) => sql.Fragment(type == typeof(DateTime) ? "LOCALTIMESTAMP(6)" : "CURRENT_TIMESTAMP(6)", returnType),
                _ => null
            };
        }
        if (Parts.TryGetValue(member.Name, out var part)) return sql.Call(part, returnType, null, instance);
        return member.Name switch
        {
            nameof(DateTime.DayOfWeek) => sql.Convert(sql.Modulo(sql.Call("ISO_DAY_OF_WEEK", typeof(int), null, instance), sql.Constant(7)), returnType),
            nameof(DateTime.Date) when type == typeof(DateTime) => sql.Call("DATE_TRUNC", returnType, instance.TypeMapping, sql.Fragment("DAY"), instance),
            _ => null
        };
    }
}
