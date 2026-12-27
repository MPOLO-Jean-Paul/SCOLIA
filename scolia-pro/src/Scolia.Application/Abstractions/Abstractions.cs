using Microsoft.EntityFrameworkCore;
using Scolia.Domain.Academics;
using Scolia.Domain.Deliberation;
using Scolia.Domain.Discipline;
using Scolia.Domain.Finance;
using Scolia.Domain.School;
using Scolia.Domain.Security;
using Scolia.Domain.Staff;
using Scolia.Domain.Students;

namespace Scolia.Application.Abstractions;

public interface IAppDbContext
{
    DbSet<SchoolProfile> Schools { get; }
    DbSet<SchoolCycle> SchoolCycles { get; }
    DbSet<SchoolCycleFeePolicy> SchoolCycleFeePolicies { get; }
    DbSet<SchoolCyclePeriod> SchoolCyclePeriods { get; }
    DbSet<SchoolCycleAssessment> SchoolCycleAssessments { get; }
    DbSet<AcademicYear> AcademicYears { get; }
    DbSet<AcademicPeriod> Periods { get; }
    DbSet<PedagogicalPeriod> PedagogicalPeriods { get; }
    DbSet<AcademicStructureUnit> AcademicStructureUnits { get; }
    DbSet<CurriculumItem> CurriculumItems { get; }
    DbSet<AcademicRegulation> AcademicRegulations { get; }
    DbSet<EpstConductMark> EpstConductMarks { get; }
    DbSet<EpstDeliberation> EpstDeliberations { get; }
    DbSet<EpstDecision> EpstDecisions { get; }
    DbSet<EpstRepechageMark> EpstRepechageMarks { get; }
    DbSet<NationalExamResult> NationalExamResults { get; }
    DbSet<LmdMark> LmdMarks { get; }
    DbSet<LmdDeliberation> LmdDeliberations { get; }
    DbSet<LmdDecision> LmdDecisions { get; }
    DbSet<LmdDebt> LmdDebts { get; }
    DbSet<CurriculumAssignment> CurriculumAssignments { get; }
    DbSet<Section> Sections { get; }
    DbSet<Promotion> Promotions { get; }
    DbSet<FeeItem> FeeItems { get; }
    DbSet<FeeCategory> FeeCategories { get; }
    DbSet<Student> Students { get; }
    DbSet<Enrollment> Enrollments { get; }
    DbSet<Sponsorship> Sponsorships { get; }
    DbSet<SponsorshipLine> SponsorshipLines { get; }
    DbSet<Receipt> Receipts { get; }
    DbSet<ReceiptAllocation> ReceiptAllocations { get; }
    DbSet<Expense> Expenses { get; }
    DbSet<ExpenseBudget> ExpenseBudgets { get; }
    DbSet<StockItem> StockItems { get; }
    DbSet<StockMovement> StockMovements { get; }
    DbSet<CashClosing> CashClosings { get; }
    DbSet<Counter> Counters { get; }
    DbSet<AppUser> Users { get; }
    DbSet<AuditEntry> AuditEntries { get; }
    DbSet<Course> Courses { get; }
    DbSet<CourseAssignment> CourseAssignments { get; }
    DbSet<LessonLog> LessonLogs { get; }
    DbSet<WeeklySlot> WeeklySlots { get; }
    DbSet<TimetableGridPeriod> TimetableGridPeriods { get; }
    DbSet<TeacherDelegation> TeacherDelegations { get; }
    DbSet<TeacherDelegationDecision> TeacherDelegationDecisions { get; }
    DbSet<TeachingDelivery> TeachingDeliveries { get; }
    DbSet<TeachingDeliveryDecision> TeachingDeliveryDecisions { get; }
    DbSet<TeacherDailyValidation> TeacherDailyValidations { get; }
    DbSet<TeacherContractVersion> TeacherContractVersions { get; }
    DbSet<TeacherContractDecision> TeacherContractDecisions { get; }
    DbSet<TeacherPayrollDraft> TeacherPayrollDrafts { get; }
    DbSet<TeacherPayrollDraftDecision> TeacherPayrollDraftDecisions { get; }
    DbSet<CourseDay> CourseDays { get; }
    DbSet<StudentAttendanceOperation> StudentAttendanceOperations { get; }
    DbSet<CardBatch> CardBatches { get; }
    DbSet<Assessment> Assessments { get; }
    DbSet<Grade> Grades { get; }
    DbSet<AttendanceRecord> Attendance { get; }
    DbSet<DisciplineIncident> Incidents { get; }
    DbSet<DisciplineDecision> DisciplineDecisions { get; }
    DbSet<StaffMember> Staff { get; }
    DbSet<PayrollEntry> Payroll { get; }
    DbSet<StaffAttendanceMark> StaffMarks { get; }
    DbSet<StaffDayJustification> StaffJustifications { get; }
    DbSet<AnonymousCode> AnonymousCodes { get; }
    DbSet<CourseMark> CourseMarks { get; }
    DbSet<DeliberationSettings> DeliberationSettings { get; }
    DbSet<DeliberationSession> DeliberationSessions { get; }
    DbSet<JuryDecision> JuryDecisions { get; }
    DbSet<DeliberationResult> DeliberationResults { get; }
    DbSet<MarkSubmission> MarkSubmissions { get; }
    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}

/// <summary>Utilisateur connecté pour la requête courante.</summary>
public interface ICurrentUser
{
    Guid? Id { get; }
    string Name { get; }
    /// <summary>Empreinte de la session authentifiée, lorsqu'elle existe.</summary>
    string? SecurityStamp => null;
    bool HasPermission(string permission);
    string? IpAddress { get; }
    /// <summary>Identifiant stable du poste ou du téléphone qui envoie la requête, s'il se présente.</summary>
    string? DeviceId => null;
    /// <summary>Nom lisible de ce poste : « Téléphone Samsung A15 », « PC-SECRETARIAT ».</summary>
    string? Device => null;
}

/// <summary>Sérialise les opérations d'écriture et les exécute dans une transaction unique.
/// Empêche par exemple deux caisses d'encaisser simultanément au-delà du reste dû.</summary>
public interface IWriteGate
{
    Task<T> RunAsync<T>(Func<Task<T>> operation, CancellationToken cancellationToken = default);
}

public interface IAuditLog
{
    void Record(string action, string entityType, string? entityId, string summary, object? data = null);

    /// <summary>Même enregistrement, attribué à un auteur précis : utile avant l'ouverture de sa session (connexion).</summary>
    void RecordAs(string actor, string action, string entityType, string? entityId, string summary) => Record(action, entityType, entityId, summary);
}

public interface IPasswordService
{
    string Hash(string password);
    bool Verify(string hash, string password, out bool needsRehash);
}

/// <summary>Production des documents imprimables (PDF).</summary>
/// <summary>
/// Documents scolaires EPST et LMD (bulletins, procès-verbaux, relevés). L'ordinateur serveur les produit avec
/// QuestPDF ; un téléphone serveur avec Skia, déjà présent sur Android.
/// </summary>
public interface IAcademicDocumentService
{
    byte[] EpstBulletins(Dtos.EpstBulletinPrintDto document);
    byte[] EpstPalmares(Dtos.EpstPalmaresPrintDto document);
    byte[] LmdTranscripts(Dtos.LmdTranscriptPrintDto document);
    byte[] LmdMinutes(Dtos.LmdTranscriptPrintDto document);
}

public interface IDocumentService
{
    byte[] Receipt(ReceiptDocument document);
    byte[] Statement(StatementDocument document);
    byte[] Table(TableDocument document);
    /// <summary>Rapport à plusieurs parties : chiffres clés, puis un tableau par partie (rapport journalier).</summary>
    byte[] Report(ReportDocument document);
    /// <summary>Plusieurs rapports dans un seul PDF, chacun commençant sur une nouvelle page (bulletins d'une promotion).</summary>
    byte[] Reports(IReadOnlyList<ReportDocument> documents);
    byte[] ReportCard(ReportCardDocument document);
    byte[] StudentCards(CardDocument document);
    byte[] StudentCardsWord(CardDocument document);
}

public interface ISpreadsheetService
{
    byte[] Export(TableDocument document);

    /// <summary>Plusieurs tableaux ordinaires, avec leurs colonnes et leurs totaux, dans un seul classeur.</summary>
    byte[] ExportTables(IReadOnlyList<(string SheetName, TableDocument Document)> tables);

    /// <summary>Un seul classeur Excel avec une feuille par promotion, sans export intermédiaire de données scolaires.</summary>
    byte[] ExportGrids(IReadOnlyList<(string SheetName, TableDocument Document)> grids);
}

public sealed record SchoolHeader(string Name, string? Motto, string? Address, string? Phone, string? Email, byte[]? Logo, string CurrencySymbol, string? ReceiptFooter);

public sealed record ReceiptDocument(
    SchoolHeader School, string Number, DateOnly Date, string StudentName, string Matricule, string Promotion, string AcademicYear,
    decimal Amount, string AmountInWords, string Method, string? Reference, string? PayerName, string Cashier,
    IReadOnlyList<(string Label, decimal Amount)> Allocations, decimal BalanceAfter, string VerificationUrl, bool Cancelled, string? CancellationReason, bool BalanceAtIssue = true);

public sealed record StatementDocument(
    SchoolHeader School, string StudentName, string Matricule, string Promotion, string AcademicYear, DateOnly AsOf,
    IReadOnlyList<Dtos.AccountLineDto> Lines, IReadOnlyList<Dtos.ReceiptSummaryDto> Receipts,
    decimal TotalNet, decimal TotalPaid, decimal Balance, decimal Overdue);

/// <summary>En-tête des cartes d'accès : les mentions officielles de l'établissement.</summary>
public sealed record SchoolCardHeader(
    string Country, string? Ministry, string? Direction, string? Division, string? CityZone,
    string Institute, string? Address, byte[]? Logo,
    string? Phone = null, string? Email = null, string? Website = null, string? Motto = null);

/// <summary>Une carte à imprimer. La couleur est celle de la promotion ; le QR contient l'identité, la classe, l'établissement, la session et l'année.</summary>
public enum StudentCardKind { ExamAccess, PupilIdentity, UniversityIdentity }
public sealed record CardItem(string LastName, string MiddleName, string FirstName, string Classe, string Color, string QrText,
    string Matricule = "", string PermanentNumber = "", byte[]? IdentityPhoto = null);

public sealed record CardDocument(SchoolCardHeader Header, string Session, string AcademicYear, IReadOnlyList<CardItem> Cards,
    StudentCardKind Kind = StudentCardKind.ExamAccess);

/// <summary>Partie d'un rapport : un titre, un tableau, et un texte quand il n'y a rien à montrer.</summary>
public sealed record ReportSection(string Title, IReadOnlyList<string> Columns, IReadOnlyList<IReadOnlyList<string>> Rows,
    IReadOnlyList<string>? Totals = null, string? Empty = null);

/// <summary>Rapport à plusieurs parties : en-tête de l'établissement, chiffres clés en tuiles, puis les parties.</summary>
/// <summary><c>OnePage</c> : le contenu est réduit pour tenir sur une seule page (bulletin), jamais coupé sur deux.</summary>
public sealed record ReportDocument(SchoolHeader School, string Title, string? Subtitle, IReadOnlyList<(string Label, string Value)> Figures,
    IReadOnlyList<ReportSection> Sections, string? Note = null, bool OnePage = false, string? VerificationUrl = null, BulletinIdentification? Bulletin = null);

/// <summary>Identité structurée du bulletin. Les codes ministériels sont repris du dossier,
/// jamais générés à partir du matricule interne ou de l'anonymat de l'élève.</summary>
public sealed record BulletinIdentification(string? Ministry, string? Division, string? Province, string? City,
    string? Commune, string? SchoolCode, string? SchoolIdentifier, string StudentName, string? Sex,
    string? BirthPlace, DateOnly? BirthDate, string? PermanentNumber, string AnonymousCode,
    string Promotion, string AcademicYear, string? Period, bool Provisional, string? Section = null)
{
    public static BulletinIdentification From(SchoolProfile school, Student? student, string studentName,
        string anonymousCode, string promotion, string academicYear, string? period, bool provisional, string? section = null) => new(
            school.CardMinistry, school.CardDivision, school.Province, school.City, school.Commune, school.OfficialCode,
            student?.Matricule, studentName, student?.Gender switch { Gender.M => "M", Gender.F => "F", _ => null },
            student?.BirthPlace, student?.BirthDate, student?.PermanentNumber, anonymousCode,
            promotion, academicYear, period, provisional, section);
}

public enum TableLayout { Standard = 0, WeeklyTimetable = 1 }
public sealed record TableDocument(SchoolHeader School, string Title, string? Subtitle, IReadOnlyList<string> Columns, IReadOnlyList<IReadOnlyList<string>> Rows, IReadOnlyList<string>? Totals = null, bool Landscape = false, TableLayout Layout = TableLayout.Standard);

public sealed record ReportCardDocument(SchoolHeader School, string StudentName, string Matricule, string Promotion, string AcademicYear,
    IReadOnlyList<(string Course, decimal Coefficient, decimal? Average, decimal Max)> Lines, decimal? Average, int? Rank, int ClassSize, string Decision, BulletinIdentification? Bulletin = null);
