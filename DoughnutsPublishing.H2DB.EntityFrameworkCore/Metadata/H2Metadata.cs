using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Conventions.Infrastructure;

namespace DoughnutsPublishing.H2DB.EntityFrameworkCore.Metadata;

public sealed class H2LoggingDefinitions : RelationalLoggingDefinitions;

public sealed class H2ConventionSetBuilder(ProviderConventionSetBuilderDependencies dependencies, RelationalConventionSetBuilderDependencies relationalDependencies)
    : RelationalConventionSetBuilder(dependencies, relationalDependencies);

/// <summary>Marks the columns whose values the database numbers.</summary>
public sealed class H2AnnotationProvider(RelationalAnnotationProviderDependencies dependencies) : RelationalAnnotationProvider(dependencies)
{
    public const string Identity = "H2:Identity";

    public override IEnumerable<IAnnotation> For(IColumn column, bool designTime)
    {
        foreach (var annotation in base.For(column, designTime)) yield return annotation;
        if (column is { DefaultValue: null, DefaultValueSql: null, ComputedColumnSql: null } && column.PropertyMappings.Any(m => IsIdentity(m.Property)))
            yield return new Annotation(Identity, true);
    }

    private static bool IsIdentity(IProperty property)
    {
        if (property.ValueGenerated != ValueGenerated.OnAdd || property.IsForeignKey()) return false;
        var type = property.GetTypeMapping().Converter?.ProviderClrType ?? property.ClrType;
        type = Nullable.GetUnderlyingType(type) ?? type;
        return type == typeof(int) || type == typeof(long) || type == typeof(short) || type == typeof(uint) || type == typeof(ushort)
            || type == typeof(byte) || type == typeof(sbyte);
    }
}
