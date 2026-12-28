using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace DoughnutsPublishing.H2DB.EntityFrameworkCore.Infrastructure;

public sealed class H2OptionsExtension : RelationalOptionsExtension
{
    private DbContextOptionsExtensionInfo? _info;

    public H2OptionsExtension() { }
    private H2OptionsExtension(H2OptionsExtension copyFrom) : base(copyFrom) { }

    public override DbContextOptionsExtensionInfo Info => _info ??= new ExtensionInfo(this);
    protected override RelationalOptionsExtension Clone() => new H2OptionsExtension(this);
    public override void ApplyServices(IServiceCollection services) => services.AddEntityFrameworkH2();

    private sealed class ExtensionInfo(IDbContextOptionsExtension extension) : RelationalExtensionInfo(extension)
    {
        public override bool IsDatabaseProvider => true;
        public override void PopulateDebugInfo(IDictionary<string, string> debugInfo) => debugInfo["H2"] = "1";
    }
}
