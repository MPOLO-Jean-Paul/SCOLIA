using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Scolia.Infrastructure.Persistence.Migrations;

[DbContext(typeof(ScoliaDbContext))]
[Migration("20261227113000_LeadershipTeachingRecords")]
public sealed class LeadershipTeachingRecords : Migration
{
    protected override void Up(MigrationBuilder m)
    {
        m.CreateTable("DelegationsEnseignants", table => new
        {
            Id = table.Column<Guid>(type: "TEXT", nullable: false),
            AcademicYearId = table.Column<Guid>(type: "TEXT", nullable: false),
            SessionId = table.Column<Guid>(type: "TEXT", nullable: false),
            Date = table.Column<DateOnly>(type: "TEXT", nullable: false),
            OriginalTeacherId = table.Column<Guid>(type: "TEXT", nullable: false),
            DelegateTeacherId = table.Column<Guid>(type: "TEXT", nullable: false),
            RequestedByUserId = table.Column<Guid>(type: "TEXT", nullable: false),
            Reason = table.Column<string>(type: "TEXT", nullable: false),
            CreatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
            CreatedBy = table.Column<string>(type: "TEXT", nullable: true),
            UpdatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
            UpdatedBy = table.Column<string>(type: "TEXT", nullable: true),
            Version = table.Column<long>(type: "INTEGER", nullable: false),
        }, constraints: table =>
        {
            table.PrimaryKey("PK_DelegationsEnseignants", x => x.Id);
        });
        m.CreateIndex("IX_DelegationsEnseignants_SessionId", "DelegationsEnseignants", "SessionId");
        m.CreateTable("DecisionsDelegations", table => new
        {
            Id = table.Column<Guid>(type: "TEXT", nullable: false),
            DelegationId = table.Column<Guid>(type: "TEXT", nullable: false),
            Outcome = table.Column<int>(type: "INTEGER", nullable: false),
            ActorUserId = table.Column<Guid>(type: "TEXT", nullable: false),
            Reason = table.Column<string>(type: "TEXT", nullable: false),
            CreatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
            CreatedBy = table.Column<string>(type: "TEXT", nullable: true),
            UpdatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
            UpdatedBy = table.Column<string>(type: "TEXT", nullable: true),
            Version = table.Column<long>(type: "INTEGER", nullable: false),
        }, constraints: table =>
        {
            table.PrimaryKey("PK_DecisionsDelegations", x => x.Id);
            table.ForeignKey("FK_DecisionsDelegations_DelegationsEnseignants_DelegationId", x => x.DelegationId, "DelegationsEnseignants", "Id", onDelete: ReferentialAction.Restrict);
        });
        m.CreateIndex("IX_DecisionsDelegations_DelegationId", "DecisionsDelegations", "DelegationId", unique: true);
        m.CreateTable("PrestationsEnseignants", table => new
        {
            Id = table.Column<Guid>(type: "TEXT", nullable: false),
            AcademicYearId = table.Column<Guid>(type: "TEXT", nullable: false),
            SessionId = table.Column<Guid>(type: "TEXT", nullable: false),
            TeacherId = table.Column<Guid>(type: "TEXT", nullable: false),
            DelegationId = table.Column<Guid>(type: "TEXT", nullable: true),
            Date = table.Column<DateOnly>(type: "TEXT", nullable: false),
            Minutes = table.Column<int>(type: "INTEGER", nullable: false),
            Topic = table.Column<string>(type: "TEXT", nullable: false),
            DeclaredByUserId = table.Column<Guid>(type: "TEXT", nullable: false),
            CreatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
            CreatedBy = table.Column<string>(type: "TEXT", nullable: true),
            UpdatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
            UpdatedBy = table.Column<string>(type: "TEXT", nullable: true),
            Version = table.Column<long>(type: "INTEGER", nullable: false),
        }, constraints: table =>
        {
            table.PrimaryKey("PK_PrestationsEnseignants", x => x.Id);
        });
        m.CreateIndex("IX_PrestationsEnseignants_SessionId", "PrestationsEnseignants", "SessionId");
        m.CreateIndex("IX_PrestationsEnseignants_TeacherId_Date", "PrestationsEnseignants", new[] { "TeacherId", "Date" });
        m.CreateTable("DecisionsPrestations", table => new
        {
            Id = table.Column<Guid>(type: "TEXT", nullable: false),
            DeliveryId = table.Column<Guid>(type: "TEXT", nullable: false),
            Outcome = table.Column<int>(type: "INTEGER", nullable: false),
            ActorUserId = table.Column<Guid>(type: "TEXT", nullable: false),
            Reason = table.Column<string>(type: "TEXT", nullable: false),
            CreatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
            CreatedBy = table.Column<string>(type: "TEXT", nullable: true),
            UpdatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
            UpdatedBy = table.Column<string>(type: "TEXT", nullable: true),
            Version = table.Column<long>(type: "INTEGER", nullable: false),
        }, constraints: table =>
        {
            table.PrimaryKey("PK_DecisionsPrestations", x => x.Id);
            table.ForeignKey("FK_DecisionsPrestations_PrestationsEnseignants_DeliveryId", x => x.DeliveryId, "PrestationsEnseignants", "Id", onDelete: ReferentialAction.Restrict);
        });
        m.CreateIndex("IX_DecisionsPrestations_DeliveryId", "DecisionsPrestations", "DeliveryId", unique: true);
        m.CreateTable("ValidationsJournalieresEnseignants", table => new
        {
            Id = table.Column<Guid>(type: "TEXT", nullable: false),
            AcademicYearId = table.Column<Guid>(type: "TEXT", nullable: false),
            TeacherId = table.Column<Guid>(type: "TEXT", nullable: false),
            Date = table.Column<DateOnly>(type: "TEXT", nullable: false),
            Outcome = table.Column<int>(type: "INTEGER", nullable: false),
            EntryMarkId = table.Column<Guid>(type: "TEXT", nullable: true),
            ExitMarkId = table.Column<Guid>(type: "TEXT", nullable: true),
            DelegationId = table.Column<Guid>(type: "TEXT", nullable: true),
            ActorUserId = table.Column<Guid>(type: "TEXT", nullable: false),
            Reason = table.Column<string>(type: "TEXT", nullable: false),
            CreatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
            CreatedBy = table.Column<string>(type: "TEXT", nullable: true),
            UpdatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
            UpdatedBy = table.Column<string>(type: "TEXT", nullable: true),
            Version = table.Column<long>(type: "INTEGER", nullable: false),
        }, constraints: table =>
        {
            table.PrimaryKey("PK_ValidationsJournalieresEnseignants", x => x.Id);
        });
        m.CreateIndex("IX_ValidationsJournalieresEnseignants_AcademicYearId_TeacherId_Date", "ValidationsJournalieresEnseignants", new[] { "AcademicYearId", "TeacherId", "Date" }, unique: true);
        m.CreateTable("VersionsContratsEnseignants", table => new
        {
            Id = table.Column<Guid>(type: "TEXT", nullable: false),
            TeacherId = table.Column<Guid>(type: "TEXT", nullable: false),
            Revision = table.Column<int>(type: "INTEGER", nullable: false),
            SupersedesId = table.Column<Guid>(type: "TEXT", nullable: true),
            EffectiveFrom = table.Column<DateOnly>(type: "TEXT", nullable: false),
            EffectiveTo = table.Column<DateOnly>(type: "TEXT", nullable: true),
            Kind = table.Column<int>(type: "INTEGER", nullable: false),
            Currency = table.Column<string>(type: "TEXT", nullable: false),
            RateUnit = table.Column<int>(type: "INTEGER", nullable: false),
            Amount = table.Column<long>(type: "INTEGER", nullable: false),
            ProposedByUserId = table.Column<Guid>(type: "TEXT", nullable: false),
            CreatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
            CreatedBy = table.Column<string>(type: "TEXT", nullable: true),
            UpdatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
            UpdatedBy = table.Column<string>(type: "TEXT", nullable: true),
            Version = table.Column<long>(type: "INTEGER", nullable: false),
        }, constraints: table =>
        {
            table.PrimaryKey("PK_VersionsContratsEnseignants", x => x.Id);
        });
        m.CreateIndex("IX_VersionsContratsEnseignants_TeacherId_Revision", "VersionsContratsEnseignants", new[] { "TeacherId", "Revision" }, unique: true);
        m.CreateTable("DecisionsContratsEnseignants", table => new
        {
            Id = table.Column<Guid>(type: "TEXT", nullable: false),
            ContractId = table.Column<Guid>(type: "TEXT", nullable: false),
            Outcome = table.Column<int>(type: "INTEGER", nullable: false),
            ActorUserId = table.Column<Guid>(type: "TEXT", nullable: false),
            Reason = table.Column<string>(type: "TEXT", nullable: false),
            CreatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
            CreatedBy = table.Column<string>(type: "TEXT", nullable: true),
            UpdatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
            UpdatedBy = table.Column<string>(type: "TEXT", nullable: true),
            Version = table.Column<long>(type: "INTEGER", nullable: false),
        }, constraints: table =>
        {
            table.PrimaryKey("PK_DecisionsContratsEnseignants", x => x.Id);
            table.ForeignKey("FK_DecisionsContratsEnseignants_VersionsContratsEnseignants_ContractId", x => x.ContractId, "VersionsContratsEnseignants", "Id", onDelete: ReferentialAction.Restrict);
        });
        m.CreateIndex("IX_DecisionsContratsEnseignants_ContractId", "DecisionsContratsEnseignants", "ContractId", unique: true);
        m.CreateTable("BrouillonsPaieEnseignants", table => new
        {
            Id = table.Column<Guid>(type: "TEXT", nullable: false),
            TeacherId = table.Column<Guid>(type: "TEXT", nullable: false),
            Month = table.Column<DateOnly>(type: "TEXT", nullable: false),
            Currency = table.Column<string>(type: "TEXT", nullable: false),
            CalculationSnapshot = table.Column<string>(type: "TEXT", nullable: false),
            BaseAmount = table.Column<long>(type: "INTEGER", nullable: false),
            Adjustment = table.Column<long>(type: "INTEGER", nullable: false),
            Total = table.Column<long>(type: "INTEGER", nullable: false),
            Reason = table.Column<string>(type: "TEXT", nullable: false),
            ProposedByUserId = table.Column<Guid>(type: "TEXT", nullable: false),
            CreatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
            CreatedBy = table.Column<string>(type: "TEXT", nullable: true),
            UpdatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
            UpdatedBy = table.Column<string>(type: "TEXT", nullable: true),
            Version = table.Column<long>(type: "INTEGER", nullable: false),
        }, constraints: table =>
        {
            table.PrimaryKey("PK_BrouillonsPaieEnseignants", x => x.Id);
        });
        m.CreateIndex("IX_BrouillonsPaieEnseignants_TeacherId_Month", "BrouillonsPaieEnseignants", new[] { "TeacherId", "Month" });
        m.CreateTable("DecisionsBrouillonsPaie", table => new
        {
            Id = table.Column<Guid>(type: "TEXT", nullable: false),
            DraftId = table.Column<Guid>(type: "TEXT", nullable: false),
            Outcome = table.Column<int>(type: "INTEGER", nullable: false),
            ActorUserId = table.Column<Guid>(type: "TEXT", nullable: false),
            Reason = table.Column<string>(type: "TEXT", nullable: false),
            CreatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
            CreatedBy = table.Column<string>(type: "TEXT", nullable: true),
            UpdatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
            UpdatedBy = table.Column<string>(type: "TEXT", nullable: true),
            Version = table.Column<long>(type: "INTEGER", nullable: false),
        }, constraints: table =>
        {
            table.PrimaryKey("PK_DecisionsBrouillonsPaie", x => x.Id);
            table.ForeignKey("FK_DecisionsBrouillonsPaie_BrouillonsPaieEnseignants_DraftId", x => x.DraftId, "BrouillonsPaieEnseignants", "Id", onDelete: ReferentialAction.Restrict);
        });
        m.CreateIndex("IX_DecisionsBrouillonsPaie_DraftId", "DecisionsBrouillonsPaie", "DraftId", unique: true);
        m.AddColumn<Guid>("TeachingDraftId","Paie",nullable:true);
        m.CreateIndex("IX_Paie_TeachingDraftId","Paie","TeachingDraftId",unique:true);
    }

    protected override void Down(MigrationBuilder m)
    {
        m.DropIndex("IX_Paie_TeachingDraftId","Paie");
        m.DropColumn("TeachingDraftId","Paie");
        m.DropTable("DecisionsBrouillonsPaie");
        m.DropTable("BrouillonsPaieEnseignants");
        m.DropTable("DecisionsContratsEnseignants");
        m.DropTable("VersionsContratsEnseignants");
        m.DropTable("ValidationsJournalieresEnseignants");
        m.DropTable("DecisionsPrestations");
        m.DropTable("PrestationsEnseignants");
        m.DropTable("DecisionsDelegations");
        m.DropTable("DelegationsEnseignants");
    }
}
