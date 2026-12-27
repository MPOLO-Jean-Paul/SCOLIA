using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Scolia.Infrastructure.Persistence.Migrations;

[DbContext(typeof(ScoliaDbContext))]
[Migration("20261227140000_CentralAppliedAccounts")]
public sealed class CentralAppliedAccounts : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(name: "CentralAppliedAccounts", columns: table => new
        {
            OperationId = table.Column<Guid>(type: "TEXT", nullable: false),
            SchoolId = table.Column<Guid>(type: "TEXT", nullable: false),
            InstallationId = table.Column<Guid>(type: "TEXT", nullable: false),
            AccountId = table.Column<Guid>(type: "TEXT", nullable: false),
            Generation = table.Column<long>(type: "INTEGER", nullable: false),
            Revision = table.Column<long>(type: "INTEGER", nullable: false),
            Digest = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
            AppliedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
        }, constraints: table => table.PrimaryKey("PK_CentralAppliedAccounts", x => x.OperationId));
        migrationBuilder.CreateIndex(name: "IX_CentralAppliedAccounts_SchoolId_AccountId_Revision", table: "CentralAppliedAccounts",
            columns: new[] { "SchoolId", "AccountId", "Revision" }, unique: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Retour destructif refusé : restaurer une sauvegarde vérifiée.");
}
