using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Scolia.Infrastructure.Persistence.Migrations;

[DbContext(typeof(ScoliaDbContext))]
[Migration("20261227130000_CentralBootstrapOutbox")]
public sealed class CentralBootstrapOutbox : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(name: "CentralBootstrapOutbox", columns: table => new
        {
            Sequence = table.Column<long>(type: "INTEGER", nullable: false),
            OperationId = table.Column<Guid>(type: "TEXT", nullable: false),
            SchoolId = table.Column<Guid>(type: "TEXT", nullable: false),
            SubjectId = table.Column<Guid>(type: "TEXT", nullable: false),
            Revision = table.Column<long>(type: "INTEGER", nullable: false),
            Kind = table.Column<int>(type: "INTEGER", nullable: false),
            CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
        }, constraints: table => table.PrimaryKey("PK_CentralBootstrapOutbox", x => x.Sequence));
        migrationBuilder.CreateIndex(name: "IX_CentralBootstrapOutbox_OperationId", table: "CentralBootstrapOutbox", column: "OperationId", unique: true);
        migrationBuilder.CreateIndex(name: "IX_CentralBootstrapOutbox_SchoolId_SubjectId_Revision_Kind", table: "CentralBootstrapOutbox",
            columns: new[] { "SchoolId", "SubjectId", "Revision", "Kind" }, unique: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Retour destructif refusé : restaurer une sauvegarde vérifiée.");
}
