using FinanceBot.Domain.Categories;
using FinanceBot.Domain.CategoryLimits;
using FinanceBot.Domain.Expenses;
using FinanceBot.Infrastructure.Migrations;
using FinanceBot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Xunit;

namespace FinanceBot.IntegrationTests.Infrastructure;

public sealed class PersistenceCompatibilityTests
{
    [Fact]
    public void GlobalModelSelection_OnlyAddsConfigurationAndMatchesMigrationAndSnapshot()
    {
        using var context = CreateContext();
        IModel currentModel = context.GetService<IDesignTimeModel>().Model;
        var initializer = context.GetService<IModelRuntimeInitializer>();
        var differ = context.GetService<IMigrationsModelDiffer>();
        IModel[] previousModels =
        {
            new AddGlobalModelSelection().TargetModel,
            context.GetService<IMigrationsAssembly>().ModelSnapshot!.Model
        };

        foreach (IModel previousModel in previousModels)
        {
            IModel initializedModel = initializer.Initialize(previousModel, designTime: true);
            Assert.Empty(differ.GetDifferences(
                initializedModel.GetRelationalModel(), currentModel.GetRelationalModel()));
        }

        IModel legacyModel = initializer.Initialize(new AddLimiteCategoria().TargetModel, designTime: true);
        var additions = differ.GetDifferences(legacyModel.GetRelationalModel(), currentModel.GetRelationalModel());
        Assert.Equal(2, additions.Count);
        CreateTableOperation table = Assert.IsType<CreateTableOperation>(additions[0]);
        Assert.Equal("model_selection", table.Name);
        Assert.Equal(new[] { "id", "model" }, table.Columns.Select(column => column.Name));
        Assert.Equal("id = 1", Assert.Single(table.CheckConstraints).Sql);
        InsertDataOperation seed = Assert.IsType<InsertDataOperation>(additions[1]);
        Assert.Equal("model_selection", seed.Table);
        Assert.Equal(new[] { "id", "model" }, seed.Columns);
        Assert.Equal(1, seed.Values[0, 0]);
        Assert.Equal("gemini-3.8-flash", seed.Values[0, 1]);
    }

    [Fact]
    public void ModelSelectionMigration_GeneratesOnlyConfigurationSqlWithoutConnecting()
    {
        using var context = CreateContext();
        var migrator = context.GetService<IMigrator>();
        string sql = migrator.GenerateScript("20260418231323_AddLimiteCategoria", "20261024000000_AddGlobalModelSelection");
        Assert.Contains("CREATE TABLE model_selection", sql);
        Assert.Contains("CHECK (id = 1)", sql);
        Assert.Contains("INSERT INTO model_selection", sql);
        Assert.Contains("gemini-3.8-flash", sql);
        Assert.DoesNotContain("compras", sql);
        Assert.DoesNotContain("limite_categorias", sql);

        string rollback = migrator.GenerateScript("20261024000000_AddGlobalModelSelection", "20260418231323_AddLimiteCategoria");
        Assert.Contains("DROP TABLE model_selection", rollback);
        Assert.DoesNotContain("compras", rollback);
        Assert.DoesNotContain("limite_categorias", rollback);
    }

    [Theory]
    [InlineData(Category.Educacao, "Educacao")]
    [InlineData(Category.Lazer, "Lazer")]
    [InlineData(Category.Lanches, "Lanches")]
    [InlineData(Category.Uber, "Uber")]
    [InlineData(Category.Mercado, "Mercado")]
    [InlineData(Category.Moto, "Moto")]
    [InlineData(Category.Compras, "Compras")]
    [InlineData(Category.Outros, "Outros")]
    [InlineData(Category.Estetica, "Estetica")]
    [InlineData(Category.Limpeza, "Limpeza")]
    [InlineData(Category.Saude, "Saude")]
    public void CategoryConversion_ReadsAndWritesExistingPortugueseValues(Category category, string storedValue)
    {
        using var context = CreateContext();

        foreach (Type entityType in new[] { typeof(Expense), typeof(CategoryLimit) })
        {
            var converter = context.Model.FindEntityType(entityType)!
                .FindProperty(nameof(Expense.Category))!.GetTypeMapping().Converter!;

            Assert.Equal(storedValue, converter.ConvertToProvider(category));
            Assert.Equal(category, converter.ConvertFromProvider(storedValue));
        }
    }

    private static FinanceBotDbContext CreateContext() => new(
        new DbContextOptionsBuilder<FinanceBotDbContext>()
            .UseNpgsql("Host=localhost;Database=unused;Username=unused;Password=unused")
            .Options);
}
