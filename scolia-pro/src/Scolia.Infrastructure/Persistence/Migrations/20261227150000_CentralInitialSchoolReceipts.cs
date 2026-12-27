using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Scolia.Infrastructure.Persistence.Migrations;

[DbContext(typeof(ScoliaDbContext))]
[Migration("20261227150000_CentralInitialSchoolReceipts")]
public sealed class CentralInitialSchoolReceipts : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(name: "CentralInitialSchoolReceipts", columns: table => new
        {
            OperationId = table.Column<Guid>(type: "TEXT", nullable: false),
            SchoolId = table.Column<Guid>(type: "TEXT", nullable: false),
            InstallationId = table.Column<Guid>(type: "TEXT", nullable: false),
            AccountId = table.Column<Guid>(type: "TEXT", nullable: false),
            AcademicYearId = table.Column<Guid>(type: "TEXT", nullable: false),
            Generation = table.Column<long>(type: "INTEGER", nullable: false),
            CredentialRevision = table.Column<long>(type: "INTEGER", nullable: false),
            Digest = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
            AppliedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
        }, constraints: table => table.PrimaryKey("PK_CentralInitialSchoolReceipts", x => x.OperationId));
        migrationBuilder.CreateIndex(name: "IX_CentralInitialSchoolReceipts_SchoolId", table: "CentralInitialSchoolReceipts",
            column: "SchoolId", unique: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Retour destructif refusé : restaurer une sauvegarde vérifiée.");
}
