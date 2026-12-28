using DoughnutsPublishing.H2DB.EntityFrameworkCore.Infrastructure;
using DoughnutsPublishing.H2DB.EntityFrameworkCore.Metadata;
using DoughnutsPublishing.H2DB.EntityFrameworkCore.Query;
using DoughnutsPublishing.H2DB.EntityFrameworkCore.Storage;
using DoughnutsPublishing.H2DB.EntityFrameworkCore.Update;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Conventions.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore.Update;

namespace Microsoft.Extensions.DependencyInjection;

public static class H2ServiceCollectionExtensions
{
    /// <summary>Adds the services of the H2 provider. Only needed with UseInternalServiceProvider.</summary>
    public static IServiceCollection AddEntityFrameworkH2(this IServiceCollection services)
    {
        new EntityFrameworkRelationalServicesBuilder(services)
            .TryAdd<LoggingDefinitions, H2LoggingDefinitions>()
            .TryAdd<IDatabaseProvider, DatabaseProvider<H2OptionsExtension>>()
            .TryAdd<IRelationalTypeMappingSource, H2TypeMappingSource>()
            .TryAdd<ISqlGenerationHelper, RelationalSqlGenerationHelper>()
            .TryAdd<IRelationalAnnotationProvider, H2AnnotationProvider>()
            .TryAdd<IProviderConventionSetBuilder, H2ConventionSetBuilder>()
            .TryAdd<IUpdateSqlGenerator, H2UpdateSqlGenerator>()
            .TryAdd<IModificationCommandBatchFactory, H2ModificationCommandBatchFactory>()
            .TryAdd<IRelationalConnection, H2RelationalConnection>()
            .TryAdd<IRelationalDatabaseCreator, H2DatabaseCreator>()
            .TryAdd<IMigrationsSqlGenerator, H2MigrationsSqlGenerator>()
            .TryAdd<IMethodCallTranslatorProvider, H2MethodCallTranslatorProvider>()
            .TryAdd<IMemberTranslatorProvider, H2MemberTranslatorProvider>()
            .TryAdd<IQuerySqlGeneratorFactory, H2QuerySqlGeneratorFactory>()
            .TryAdd<IRelationalSqlTranslatingExpressionVisitorFactory, H2SqlTranslatingExpressionVisitorFactory>()
            .TryAddCoreServices();
        return services;
    }
}
