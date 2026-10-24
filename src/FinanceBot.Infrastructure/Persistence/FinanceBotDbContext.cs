using FinanceBot.Domain.CategoryLimits;
using FinanceBot.Domain.Expenses;
using FinanceBot.Domain.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FinanceBot.Infrastructure.Persistence;

public sealed class FinanceBotDbContext : DbContext
{
    public FinanceBotDbContext(DbContextOptions<FinanceBotDbContext> options)
        : base(options)
    {
    }

    public DbSet<Expense> Expenses => Set<Expense>();

    public DbSet<CategoryLimit> CategoryLimits => Set<CategoryLimit>();

    public DbSet<ModelSelection> ModelSelections => Set<ModelSelection>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        ConfigurePurchase(modelBuilder.Entity<Expense>());
        ConfigureCategoryLimit(modelBuilder.Entity<CategoryLimit>());
        ConfigureModelSelection(modelBuilder.Entity<ModelSelection>());
    }

    private static void ConfigureModelSelection(EntityTypeBuilder<ModelSelection> configuration)
    {
        configuration.ToTable("model_selection", table => table.HasCheckConstraint("CK_model_selection_global", "id = 1"));
        configuration.HasKey(selection => selection.Id);
        configuration.Property(selection => selection.Id).HasColumnName("id").ValueGeneratedNever();
        configuration.Property(selection => selection.Model).HasColumnName("model").HasMaxLength(50).IsRequired();
        configuration.HasData(ModelSelection.Create(ModelCatalog.DefaultModel));
    }

    private static void ConfigurePurchase(EntityTypeBuilder<Expense> expenseConfiguration)
    {
        expenseConfiguration.ToTable("compras");
        expenseConfiguration.HasKey(expense => expense.Id);

        expenseConfiguration.Property(expense => expense.Id)
            .HasColumnName("id");

        expenseConfiguration.Property(expense => expense.Amount)
            .HasColumnName("valor")
            .IsRequired();

        expenseConfiguration.Property(expense => expense.Description)
            .HasColumnName("descricao")
            .HasMaxLength(255)
            .IsRequired();

        expenseConfiguration.Property(expense => expense.Category)
            .HasColumnName("categoria")
            .HasConversion<string>()
            .HasMaxLength(50)
            .IsRequired();

        expenseConfiguration.Property(expense => expense.DateUtc)
            .HasColumnName("data")
            .IsRequired();
    }

    private static void ConfigureCategoryLimit(EntityTypeBuilder<CategoryLimit> cfg)
    {
        cfg.ToTable("limite_categorias");
        cfg.HasKey(l => l.Id);

        cfg.Property(l => l.Id)
            .HasColumnName("id");

        cfg.Property(l => l.Category)
            .HasColumnName("categoria")
            .HasConversion<string>()
            .HasMaxLength(50)
            .IsRequired();

        cfg.HasIndex(l => l.Category)
            .IsUnique();

        cfg.Property(l => l.Amount)
            .HasColumnName("valor")
            .IsRequired();
    }
}
