using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Scolia.Infrastructure.Persistence.Migrations;

/// <summary>Ajoute seulement les paramètres du catalogue : chaque catégorie existante reste à une échéance.</summary>
[DbContext(typeof(ScoliaDbContext))]
[Migration("20261222070000_FeeCategorySchedules")]
public sealed class FeeCategorySchedules : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>("Frequency", "CategoriesFrais", "INTEGER", nullable: false, defaultValue: 0);
        migrationBuilder.AddColumn<int>("InstallmentCount", "CategoriesFrais", "INTEGER", nullable: false, defaultValue: 1);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn("InstallmentCount", "CategoriesFrais");
        migrationBuilder.DropColumn("Frequency", "CategoriesFrais");
    }
}
