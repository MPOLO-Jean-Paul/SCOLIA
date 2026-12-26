using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Scolia.Infrastructure.Persistence.Migrations;

[DbContext(typeof(ScoliaDbContext))]
[Migration("20261223212000_Inventory")]
public sealed class Inventory : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable("ArticlesStock", table => new
        {
            Id = table.Column<Guid>(type: "TEXT", nullable: false),
            Code = table.Column<string>(type: "TEXT", nullable: false),
            Name = table.Column<string>(type: "TEXT", nullable: false),
            Unit = table.Column<string>(type: "TEXT", nullable: false),
            Balance = table.Column<int>(type: "INTEGER", nullable: false),
            CreatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
            CreatedBy = table.Column<string>(type: "TEXT", nullable: true),
            UpdatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
            UpdatedBy = table.Column<string>(type: "TEXT", nullable: true),
            Version = table.Column<long>(type: "INTEGER", nullable: false),
        }, constraints: table => table.PrimaryKey("PK_ArticlesStock", x => x.Id));
        migrationBuilder.CreateIndex("IX_ArticlesStock_Code", "ArticlesStock", "Code", unique: true);
        migrationBuilder.CreateTable("MouvementsStock", table => new
        {
            Id = table.Column<Guid>(type: "TEXT", nullable: false),
            StockItemId = table.Column<Guid>(type: "TEXT", nullable: false),
            Date = table.Column<DateOnly>(type: "TEXT", nullable: false),
            Kind = table.Column<string>(type: "TEXT", nullable: false),
            Delta = table.Column<int>(type: "INTEGER", nullable: false),
            BalanceAfter = table.Column<int>(type: "INTEGER", nullable: false),
            Reason = table.Column<string>(type: "TEXT", nullable: false),
            CreatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
            CreatedBy = table.Column<string>(type: "TEXT", nullable: true),
            UpdatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
            UpdatedBy = table.Column<string>(type: "TEXT", nullable: true),
            Version = table.Column<long>(type: "INTEGER", nullable: false),
        }, constraints: table => table.PrimaryKey("PK_MouvementsStock", x => x.Id));
        migrationBuilder.CreateIndex("IX_MouvementsStock_StockItemId_Date", "MouvementsStock", new[] { "StockItemId", "Date" });
    }
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable("MouvementsStock");
        migrationBuilder.DropTable("ArticlesStock");
    }
}
