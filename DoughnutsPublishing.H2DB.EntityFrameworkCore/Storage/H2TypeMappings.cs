using System.Data;
using Microsoft.EntityFrameworkCore.Storage;

namespace DoughnutsPublishing.H2DB.EntityFrameworkCore.Storage;

// Mappings whose SQL literals differ from EF's defaults

internal sealed class H2BoolTypeMapping : BoolTypeMapping
{
    public H2BoolTypeMapping(string storeType) : base(storeType, System.Data.DbType.Boolean) { }
    private H2BoolTypeMapping(RelationalTypeMappingParameters parameters) : base(parameters) { }
    protected override RelationalTypeMapping Clone(RelationalTypeMappingParameters parameters) => new H2BoolTypeMapping(parameters);
    protected override string GenerateNonNullSqlLiteral(object value) => (bool)value ? "TRUE" : "FALSE";
}

internal sealed class H2GuidTypeMapping : GuidTypeMapping
{
    public H2GuidTypeMapping(string storeType) : base(storeType, System.Data.DbType.Guid) { }
    private H2GuidTypeMapping(RelationalTypeMappingParameters parameters) : base(parameters) { }
    protected override RelationalTypeMapping Clone(RelationalTypeMappingParameters parameters) => new H2GuidTypeMapping(parameters);
    protected override string SqlLiteralFormatString => "UUID '{0}'";
}

internal sealed class H2DateTimeTypeMapping : DateTimeTypeMapping
{
    public H2DateTimeTypeMapping(string storeType) : base(storeType, System.Data.DbType.DateTime2) { }
    private H2DateTimeTypeMapping(RelationalTypeMappingParameters parameters) : base(parameters) { }
    protected override RelationalTypeMapping Clone(RelationalTypeMappingParameters parameters) => new H2DateTimeTypeMapping(parameters);
    protected override string SqlLiteralFormatString => "TIMESTAMP '{0:yyyy-MM-dd HH:mm:ss.fffffff}'";
}

internal sealed class H2DateTimeOffsetTypeMapping : DateTimeOffsetTypeMapping
{
    public H2DateTimeOffsetTypeMapping(string storeType) : base(storeType, System.Data.DbType.DateTimeOffset) { }
    private H2DateTimeOffsetTypeMapping(RelationalTypeMappingParameters parameters) : base(parameters) { }
    protected override RelationalTypeMapping Clone(RelationalTypeMappingParameters parameters) => new H2DateTimeOffsetTypeMapping(parameters);
    protected override string SqlLiteralFormatString => "TIMESTAMP WITH TIME ZONE '{0:yyyy-MM-dd HH:mm:ss.fffffffzzz}'";
}

internal sealed class H2TimeSpanTypeMapping : TimeSpanTypeMapping
{
    // No DbType: DbType.Time is a time of day
    public H2TimeSpanTypeMapping(string storeType) : base(storeType) { }
    private H2TimeSpanTypeMapping(RelationalTypeMappingParameters parameters) : base(parameters) { }
    protected override RelationalTypeMapping Clone(RelationalTypeMappingParameters parameters) => new H2TimeSpanTypeMapping(parameters);
    protected override string GenerateNonNullSqlLiteral(object value) => H2Interval.FromTimeSpan((TimeSpan)value).ToString();
}
