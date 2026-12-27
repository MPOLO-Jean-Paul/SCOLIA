using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable
namespace Scolia.Infrastructure.Persistence.Migrations;

[DbContext(typeof(ScoliaDbContext))]
[Migration("20261226130000_ItmProgramClassification")]
public partial class ItmProgramClassification : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Nullable : no historic course, student, payment or identifier is modified.
        migrationBuilder.AddColumn<string>(name: "ItmSectionCode", table: "Promotions", type: "TEXT", maxLength: 12, nullable: true);
        migrationBuilder.AddColumn<string>(name: "ItmApproach", table: "Promotions", type: "TEXT", maxLength: 3, nullable: true);
        migrationBuilder.AddColumn<string>(name: "ItmProgramReference", table: "Promotions", type: "TEXT", maxLength: 640, nullable: true);
        migrationBuilder.AddColumn<string>(name: "ProgramType", table: "Cours", type: "TEXT", maxLength: 120, nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new System.NotSupportedException("Retour destructif refusé : restaurer une sauvegarde vérifiée.");
}
