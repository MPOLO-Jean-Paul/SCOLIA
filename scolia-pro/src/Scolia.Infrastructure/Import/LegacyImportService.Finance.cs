using System.Globalization;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using Scolia.Application.Services;
using Scolia.Domain.Common;
using Scolia.Domain.Finance;
using Scolia.Domain.School;
using Scolia.Domain.Security;
using Scolia.Domain.Students;

namespace Scolia.Infrastructure.Import;

public sealed partial class LegacyImportService
{
    private static readonly string[] RegistrySheets =
        ["PROMOTIONS", "APPRENANTS", "CATEGORIES", "FRAIS", "PAIEMENTS", "AFFECTATIONS"];

    private static bool CheckRegistryCounts(XLWorkbook book, IXLWorksheet notice, string source, List<string> errors)
    {
        // Earlier version 2 workbooks have no inventory.
        if (notice.Range("A10:B16").IsEmpty()) return true;
        var valid = true;
        for (var i = 0; i < RegistrySheets.Length; i++)
        {
            var name = RegistrySheets[i];
            if (Text(notice.Cell(11 + i, 1)) == name &&
                int.TryParse(Text(notice.Cell(11 + i, 2)), NumberStyles.None, Invariant, out var count) &&
                book.TryGetWorksheet(name, out var sheet) && sheet.RowsUsed().Count(row => row.RowNumber() >= 5) == count)
                continue;
            errors.Add($"{source} : le nombre de lignes de {name} ne correspond pas à l’export. Récupérez le classeur original.");
            valid = false;
        }
        return valid;
    }

    private static readonly string[] CategoryHeaders = ["Catégorie", "Montant proposé", "Échéance proposée", "Active", "Ordre"];
    private static readonly string[] CategoryScheduleHeaders = [.. CategoryHeaders, "Fréquence", "Nombre d’échéances"];
    private static readonly string[] FeeHeaders = ["Clé frais", "Promotion", "Type", "Mois", "Catégorie", "Libellé", "Montant dû", "Échéance", "Ordre"];
    private static readonly string[] ReceiptHeaders = ["Clé reçu", "N° reçu", "Code de vérification", "Matricule", "Date", "Montant payé",
        "Mode", "Référence", "Payeur", "Téléphone du payeur", "Observation", "Caissier", "Statut", "Annulé le (UTC)", "Annulé par", "Motif"];
    private static readonly string[] AllocationHeaders = ["Clé reçu", "Clé frais", "Montant affecté"];

    private sealed record RegistryCategory(string Name, decimal Amount, DateOnly? DueDate, bool Active, int Order, FeeFrequency Frequency, int InstallmentCount);
    private sealed record RegistryFee(string Key, string Promotion, FeeKind Kind, string? Month, string? Category,
        string Label, decimal Amount, DateOnly DueDate, int Order);
    private sealed record RegistryReceipt(string Matricule, Receipt Receipt);
    private sealed record RegistryAllocation(Guid ReceiptId, string FeeKey, decimal Amount);
    private sealed record FinanceWorkbook(List<RegistryCategory> Categories, List<RegistryFee> Fees,
        List<RegistryReceipt> Receipts, List<RegistryAllocation> Allocations)
    {
        public Guid[] PromotionIds { get; init; } = [];
    }

    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    private async Task<FinanceWorkbook> ReadFinanceSnapshotAsync(AcademicYear year, IQueryable<Enrollment> enrollments,
        Guid? promotionId, CancellationToken ct)
    {
        var receipts = await (from receipt in db.Receipts.AsNoTracking().Include(r => r.Allocations)
                              join enrollment in enrollments on receipt.EnrollmentId equals enrollment.Id
                              join student in db.Students.AsNoTracking() on enrollment.StudentId equals student.Id
                              where receipt.AcademicYearId == year.Id
                              orderby receipt.Date, receipt.Number
                              select new RegistryReceipt(student.Matricule, receipt)).ToListAsync(ct);
        // Keep the source fee after a transfer, even when the enrollment now belongs to another promotion.
        var allocatedFees = from allocation in db.ReceiptAllocations
                            join receipt in db.Receipts on allocation.ReceiptId equals receipt.Id
                            join enrollment in enrollments on receipt.EnrollmentId equals enrollment.Id
                            where receipt.AcademicYearId == year.Id
                            select allocation.FeeItemId;
        var fees = await (from fee in db.FeeItems.AsNoTracking()
                          join promotion in db.Promotions.AsNoTracking() on fee.PromotionId equals promotion.Id
                          where promotion.AcademicYearId == year.Id &&
                              (promotionId == null || promotion.Id == promotionId || allocatedFees.Contains(fee.Id))
                          orderby promotion.Code, fee.Order, fee.Label, fee.Id
                          select new { Fee = fee, promotion.Code }).ToListAsync(ct);
        var categoryIds = fees.Where(f => f.Fee.CategoryId.HasValue).Select(f => f.Fee.CategoryId!.Value).Distinct().ToArray();
        var categories = await db.FeeCategories.AsNoTracking().Where(c => categoryIds.Contains(c.Id))
            .OrderBy(c => c.Order).ThenBy(c => c.Name).ToListAsync(ct);
        var categoryNames = categories.ToDictionary(c => c.Id, c => c.Name);
        var months = year.Periods.ToDictionary(p => p.Id, MonthOf);
        return new FinanceWorkbook(
            categories.Select(c => new RegistryCategory(c.Name, c.Amount, c.DueDate, c.IsActive, c.Order, c.Frequency, c.InstallmentCount)).ToList(),
            fees.Select(x => new RegistryFee(x.Fee.Id.ToString(), x.Code, x.Fee.Kind,
                x.Fee.PeriodId is { } periodId ? months.GetValueOrDefault(periodId) : null,
                x.Fee.CategoryId is { } categoryId ? categoryNames.GetValueOrDefault(categoryId) : null,
                x.Fee.Label, x.Fee.Amount, x.Fee.DueDate, x.Fee.Order)).ToList(),
            receipts,
            receipts.SelectMany(x => x.Receipt.Allocations.OrderBy(a => a.FeeItemId).ThenBy(a => a.Id)
                .Select(a => new RegistryAllocation(x.Receipt.Id, a.FeeItemId.ToString(), a.Amount))).ToList())
        {
            PromotionIds = fees.Select(x => x.Fee.PromotionId).Distinct().ToArray(),
        };
    }

    private static string MonthOf(AcademicPeriod period) => new DateOnly(period.CalendarYear, period.Month, 1).ToString("yyyy-MM", Invariant);

    private static void WriteFinanceSheets(XLWorkbook book, IXLWorksheet notice, SchoolProfile school, FinanceWorkbook data)
    {
        var feeKeys = data.Fees.Select(f => f.Key).ToHashSet(StringComparer.Ordinal);
        var allocations = data.Allocations.ToLookup(a => a.ReceiptId);
        if (data.Allocations.Any(a => !feeKeys.Contains(a.FeeKey)) ||
            data.Receipts.Any(r => !allocations.Contains(r.Receipt.Id) ||
                allocations[r.Receipt.Id].Sum(a => a.Amount) != r.Receipt.Amount))
            throw new DomainException("registre", "Export interrompu : vérifiez les frais et les affectations de chaque reçu.");

        static string? Day(DateOnly? date) => date?.ToString("yyyy-MM-dd", Invariant);
        static string Amount(decimal amount) => amount.ToString("0.##", Invariant);

        notice.Cell("A7").Value = "Devise";
        notice.Cell("B7").Value = school.CurrencyCode;
        notice.Cell("A8").Value = "Importez les onglets ensemble. Les reçus annulés sont conservés dans l’historique, hors des totaux encaissés.";
        notice.Row(8).Height = 32;
        WriteRegistrySheet(book.AddWorksheet("CATEGORIES"), CategoryScheduleHeaders, data.Categories.Select(c => new string?[]
        {
            c.Name, Amount(c.Amount), Day(c.DueDate), c.Active ? "Oui" : "Non", c.Order.ToString(Invariant), c.Frequency.ToString(), c.InstallmentCount.ToString(Invariant),
        }));
        WriteRegistrySheet(book.AddWorksheet("FRAIS"), FeeHeaders, data.Fees.Select(f => new string?[]
        {
            f.Key, f.Promotion, f.Kind.ToString(), f.Month, f.Category, f.Label, Amount(f.Amount), Day(f.DueDate), f.Order.ToString(Invariant),
        }));
        WriteRegistrySheet(book.AddWorksheet("PAIEMENTS"), ReceiptHeaders, data.Receipts.Select(x =>
        {
            var r = x.Receipt;
            return new string?[]
            {
                r.Id.ToString(), r.Number, r.VerificationCode, x.Matricule, Day(r.Date), Amount(r.Amount), r.Method.ToString(),
                r.Reference, r.PayerName, r.PayerPhone, r.Note, r.CashierName, r.Status.ToString(),
                r.CancelledAtUtc is { } cancelled ? DateTime.SpecifyKind(cancelled, DateTimeKind.Utc).ToString("O", Invariant) : null,
                r.CancelledBy, r.CancellationReason,
            };
        }));
        WriteRegistrySheet(book.AddWorksheet("AFFECTATIONS"), AllocationHeaders, data.Allocations.Select(a => new string?[]
        {
            a.ReceiptId.ToString(), a.FeeKey, Amount(a.Amount),
        }));
    }

    private static FinanceWorkbook ReadFinanceWorkbook(XLWorkbook book, SchoolProfile school, string source, List<string> errors)
    {
        if (Text(book.Worksheet("NOTICE").Cell("B7")) != school.CurrencyCode)
            errors.Add($"{source} : la devise du classeur doit correspondre à celle de l’établissement ({school.CurrencyCode}).");

        List<T> Read<T>(string name, string[] headers, Func<string[], T?> parse) where T : class
        {
            var result = new List<T>();
            if (!book.TryGetWorksheet(name, out var sheet) ||
                headers.Where((header, i) => header != Text(sheet.Cell(4, i + 1))).Any())
            {
                errors.Add($"{source} : la feuille {name} ou ses colonnes sont manquantes.");
                return result;
            }
            foreach (var row in DataRows(sheet))
            {
                var values = headers.Select((_, i) => Cell(row, i + 1)).ToArray();
                if (parse(values) is { } entry) result.Add(entry);
                else errors.Add($"{source} {name} ligne {row.RowNumber()} : valeur manquante ou invalide.");
            }
            return result;
        }

        bool Amount(string text, out decimal amount, bool zeroAllowed = false)
        {
            if (!decimal.TryParse(text, NumberStyles.AllowDecimalPoint, Invariant, out amount)) return false;
            if (amount == 0 && zeroAllowed) return true;
            try { Money.EnsureValid(amount, school.WholeAmountsOnly); return true; }
            catch (DomainException) { return false; }
        }

        var hasSchedule = book.TryGetWorksheet("CATEGORIES", out var categorySheet) &&
            !categorySheet.Range("F4:G4").IsEmpty();
        var categories = Read<RegistryCategory>("CATEGORIES", hasSchedule ? CategoryScheduleHeaders : CategoryHeaders, c =>
        {
            var frequency = FeeFrequency.Fixed;
            var count = 1;
            if (hasSchedule && (!NamedEnum<FeeFrequency>(c[5], out frequency) ||
                !int.TryParse(c[6], NumberStyles.None, Invariant, out count) || count is < 1 or > FeeCategory.MaxInstallments ||
                frequency == FeeFrequency.Monthly && (count != 1 || c[2].Length != 0)))
                return null;
            return c[0].Length is > 0 and <= FeeCategory.MaxNameLength &&
                TextKey.Normalize(c[0]).Length > 0 && Amount(c[1], out var amount, zeroAllowed: true) &&
                TryDay(c[2], out var due) && c[3] is "Oui" or "Non" &&
                int.TryParse(c[4], NumberStyles.None, Invariant, out var order)
                    ? new RegistryCategory(c[0], amount, due, c[3] == "Oui", order, frequency, count) : null;
        });
        var fees = Read<RegistryFee>("FRAIS", FeeHeaders, f =>
            f[0].Length is > 0 and <= 80 && f[1].Length is > 0 and <= 4 &&
            NamedEnum(f[2], out FeeKind kind) && (kind == FeeKind.Mensualite ? f[3].Length == 7 && f[4].Length == 0 : f[3].Length == 0) &&
            f[5].Length is > 0 and <= 180 && Amount(f[6], out var amount, zeroAllowed: true) &&
            TryDay(f[7], out var due) && due.HasValue && int.TryParse(f[8], NumberStyles.None, Invariant, out var order)
                ? new RegistryFee(f[0], Promotion.NormalizeCode(f[1]), kind, NullIfEmpty(f[3]), NullIfEmpty(f[4]), f[5], amount, due.Value, order)
                : null);
        var receipts = Read<RegistryReceipt>("PAIEMENTS", ReceiptHeaders, r =>
        {
            if (!Guid.TryParseExact(r[0], "D", out var id) || id == Guid.Empty || r[1].Length is 0 or > 80 ||
                r[2].Length is 0 or > 80 || r[3].Length == 0 || !TryDay(r[4], out var date) || date is null ||
                !Amount(r[5], out var amount) || !NamedEnum(r[6], out PaymentMethod method) ||
                method != PaymentMethod.Especes && r[7].Length == 0 ||
                r.Skip(7).Take(5).Any(value => value.Length > 500) || !NamedEnum(r[12], out OperationStatus status))
                return null;

            DateTime? cancelled = null;
            if (status == OperationStatus.Annule)
            {
                if (!DateTimeOffset.TryParseExact(r[13], ["O", "yyyy-MM-dd'T'HH:mm:ss.fff'Z'"], Invariant,
                        DateTimeStyles.AssumeUniversal, out var cancelledAt) ||
                    r[14].Length is 0 or > 500 || r[15].Length is 0 or > 500) return null;
                cancelled = cancelledAt.UtcDateTime;
            }
            else if (r[13].Length + r[14].Length + r[15].Length != 0) return null;
            return new RegistryReceipt(r[3], new Receipt
            {
                Id = id, Number = r[1], VerificationCode = r[2], Date = date.Value, Amount = amount, Method = method,
                Reference = NullIfEmpty(r[7]), PayerName = NullIfEmpty(r[8]), PayerPhone = NullIfEmpty(r[9]), Note = NullIfEmpty(r[10]),
                CashierName = r[11], Status = status, CancelledAtUtc = cancelled, CancelledBy = NullIfEmpty(r[14]), CancellationReason = NullIfEmpty(r[15]),
            });
        });
        var allocations = Read<RegistryAllocation>("AFFECTATIONS", AllocationHeaders, a =>
            Guid.TryParseExact(a[0], "D", out var receipt) && a[1].Length is > 0 and <= 80 && Amount(a[2], out var amount)
                ? new RegistryAllocation(receipt, a[1], amount) : null);
        if (!Unique(categories.Select(c => TextKey.Normalize(c.Name))) || !Unique(fees.Select(f => f.Key)) ||
            !Unique(receipts.Select(r => r.Receipt.Id)) || !Unique(receipts.Select(r => r.Receipt.Number)) ||
            !Unique(receipts.Select(r => r.Receipt.VerificationCode)))
            errors.Add($"{source} : le classeur contient des identifiants financiers en double.");
        return new FinanceWorkbook(categories, fees, receipts, allocations);
    }

    private static bool TryDay(string value, out DateOnly? day)
    {
        var valid = DateOnly.TryParseExact(value, "yyyy-MM-dd", Invariant, DateTimeStyles.None, out var date);
        day = valid ? date : null;
        return value.Length == 0 || valid;
    }

    private static bool NamedEnum<T>(string value, out T result) where T : struct, Enum =>
        Enum.TryParse(value, out result) && Enum.GetName(result) == value;

    private static bool Unique<T>(IEnumerable<T> values) => values.All(new HashSet<T>().Add);

    private static bool MatchesRegistryIdentity(Student student, LegacyStudent row) =>
        TextKey.Normalize(student.LastName) == TextKey.Normalize(row.Last) &&
        TextKey.Normalize(student.MiddleName) == TextKey.Normalize(row.Middle) &&
        TextKey.Normalize(student.FirstName) == TextKey.Normalize(row.First) &&
        student.Gender.ToString() == row.Gender && student.BirthDate == row.Birth;

    private async Task<(int Receipts, int Allocations, long Sequence)> RestoreFinanceAsync(FinanceWorkbook data,
        AcademicYear year, PromotionCodes codes, Dictionary<string, Promotion> promotions,
        Dictionary<string, (Student Student, Enrollment Enrollment, Promotion Promotion)> enrollments,
        long sequence, bool apply, List<string> errors, CancellationToken ct)
    {
        if (data.Receipts.Count > 0)
        {
            await EffectivePermissions.RequireAsync(db, user, Permissions.PaymentsRead, ct);
            await EffectivePermissions.RequireAsync(db, user, Permissions.PaymentsCreate, ct);
            if (data.Receipts.Any(r => r.Receipt.Status == OperationStatus.Annule))
                await EffectivePermissions.RequireAsync(db, user, Permissions.PaymentsCancel, ct);
        }

        var feeMap = await RestoreFeesAsync(data, year, codes, promotions, apply, errors, ct);
        var receiptIds = data.Receipts.Select(x => x.Receipt.Id).ToHashSet();
        if (data.Allocations.Any(a => !receiptIds.Contains(a.ReceiptId) || !feeMap.ContainsKey(a.FeeKey)))
            errors.Add("Une affectation indique un reçu ou des frais absents du classeur.");
        if (errors.Count > 0 || data.Receipts.Count == 0) return (0, 0, sequence);

        var numbers = data.Receipts.Select(x => x.Receipt.Number).ToArray();
        var codesOfReceipts = data.Receipts.Select(x => x.Receipt.VerificationCode).ToArray();
        var stored = await db.Receipts.AsNoTracking().Include(r => r.Allocations)
            .Where(r => receiptIds.Contains(r.Id) || numbers.Contains(r.Number) || codesOfReceipts.Contains(r.VerificationCode))
            .ToListAsync(ct);
        var byId = stored.ToDictionary(r => r.Id);
        var usedNumbers = stored.Select(r => r.Number).ToHashSet(StringComparer.Ordinal);
        var usedCodes = stored.Select(r => r.VerificationCode).ToHashSet(StringComparer.Ordinal);
        var allocations = data.Allocations.ToLookup(a => a.ReceiptId);
        var lastClosing = await CashLock.LastAsync(db, ct);
        var enrollmentIds = enrollments.Values.Select(x => x.Enrollment.Id).ToArray();
        var postedRows = await (from a in db.ReceiptAllocations.AsNoTracking()
                                join r in db.Receipts.AsNoTracking() on a.ReceiptId equals r.Id
                                where r.Status == OperationStatus.Valide && r.AcademicYearId == year.Id && enrollmentIds.Contains(r.EnrollmentId)
                                select new { r.EnrollmentId, a.FeeItemId, a.Amount }).ToListAsync(ct);
        var balanceByFee = postedRows.GroupBy(a => (a.EnrollmentId, a.FeeItemId)).ToDictionary(g => g.Key, g => g.Sum(a => a.Amount));
        var prefix = $"RC-{year.FirstCalendarYear}-";
        var newReceipts = new List<Receipt>();

        foreach (var (matricule, receipt) in data.Receipts)
        {
            ct.ThrowIfCancellationRequested();
            if (!enrollments.TryGetValue(matricule, out var target))
            {
                errors.Add($"Reçu {receipt.Number} : le dossier et l’inscription doivent figurer dans le registre.");
                continue;
            }
            receipt.StudentId = target.Student.Id;
            receipt.EnrollmentId = target.Enrollment.Id;
            receipt.AcademicYearId = year.Id;
            foreach (var allocation in allocations[receipt.Id])
                receipt.Allocations.Add(new ReceiptAllocation { ReceiptId = receipt.Id, FeeItemId = feeMap[allocation.FeeKey].Id, Amount = allocation.Amount });

            if (receipt.Allocations.Count == 0 || receipt.Allocations.Sum(a => a.Amount) != receipt.Amount)
            {
                errors.Add($"Reçu {receipt.Number} : le total des affectations doit correspondre au montant du reçu.");
                continue;
            }
            if (byId.TryGetValue(receipt.Id, out var existing))
            {
                if (!SameReceipt(existing, receipt))
                    errors.Add($"Reçu {receipt.Number} : l’identifiant correspond à un reçu différent dans SCOLIA.");
                continue;
            }
            if (usedNumbers.Contains(receipt.Number) || usedCodes.Contains(receipt.VerificationCode))
            {
                errors.Add($"Reçu {receipt.Number} : son numéro ou son code de vérification est déjà utilisé.");
                continue;
            }
            if (year.Status == AcademicYearStatus.Closed || receipt.Date > clock.Today || CashLock.RefusesNew(lastClosing, receipt.Date, clock.Today))
            {
                errors.Add($"Reçu {receipt.Number} : la date du paiement, la clôture de l’année ou un arrêté de caisse empêche l’import.");
                continue;
            }
            if (receipt.Status == OperationStatus.Valide)
            {
                foreach (var group in allocations[receipt.Id].GroupBy(a => feeMap[a.FeeKey]))
                {
                    var key = (receipt.EnrollmentId, group.Key.Id);
                    var paid = balanceByFee.GetValueOrDefault(key) + group.Sum(a => a.Amount);
                    if (paid > group.Key.Amount)
                        errors.Add($"Reçu {receipt.Number} : le cumul des versements dépasse le montant de « {group.Key.Label} ».");
                    balanceByFee[key] = paid;
                }
            }
            if (receipt.Number.StartsWith(prefix, StringComparison.Ordinal) &&
                long.TryParse(receipt.Number.AsSpan(prefix.Length), NumberStyles.None, Invariant, out var serial) &&
                serial < long.MaxValue)
                sequence = Math.Max(sequence, serial);
            newReceipts.Add(receipt);
        }
        if (apply && errors.Count == 0) db.Receipts.AddRange(newReceipts);
        return (newReceipts.Count, newReceipts.Sum(r => r.Allocations.Count), sequence);
    }

    private async Task<Dictionary<string, FeeItem>> RestoreFeesAsync(FinanceWorkbook data, AcademicYear year,
        PromotionCodes codes, Dictionary<string, Promotion> promotions, bool apply, List<string> errors, CancellationToken ct)
    {
        var categories = await db.FeeCategories.ToDictionaryAsync(c => c.NameKey, ct);
        foreach (var row in data.Categories)
        {
            var key = TextKey.Normalize(row.Name);
            if (categories.TryGetValue(key, out var stored))
            {
                if (stored.Amount != row.Amount || stored.DueDate != row.DueDate || stored.IsActive != row.Active ||
                    stored.Frequency != row.Frequency || stored.InstallmentCount != row.InstallmentCount)
                    errors.Add($"Catégorie « {row.Name} » : les paramètres des frais diffèrent dans SCOLIA.");
                continue;
            }
            var category = new FeeCategory { Name = row.Name, NameKey = key, Amount = row.Amount, DueDate = row.DueDate,
                IsActive = row.Active, Order = row.Order, Frequency = row.Frequency, InstallmentCount = row.InstallmentCount };
            categories.Add(key, category);
            if (apply) db.FeeCategories.Add(category);
        }

        var periods = year.Periods.ToDictionary(MonthOf, StringComparer.Ordinal);
        var feeMap = new Dictionary<string, FeeItem>(StringComparer.Ordinal);
        var mappedFees = new HashSet<Guid>();
        foreach (var row in data.Fees)
        {
            var period = row.Month is null ? null : periods.GetValueOrDefault(row.Month);
            var category = row.Category is null ? null : categories.GetValueOrDefault(TextKey.Normalize(row.Category));
            if (!promotions.TryGetValue(codes.For(row.Promotion), out var promotion) ||
                row.Kind == FeeKind.Mensualite && period is null || row.Category is not null && category is null)
            {
                errors.Add($"Frais « {row.Label} » : promotion, période ou catégorie introuvable.");
                continue;
            }

            var matches = promotion.Fees.Where(f => f.Kind == row.Kind &&
                (period is not null ? f.PeriodId == period.Id :
                    category is not null ? f.CategoryId == category.Id &&
                        (!FeeCategoryService.IsRepeated(category) || f.Label == row.Label) :
                    f.CategoryId is null && TextKey.Normalize(f.Label) == TextKey.Normalize(row.Label))).ToList();
            var fee = matches.FirstOrDefault(f => f.Id.ToString() == row.Key) ?? (matches.Count == 1 ? matches[0] : null);
            if (matches.Count > 0 && (fee is null || fee.Amount != row.Amount || fee.DueDate != row.DueDate || fee.Label != row.Label))
            {
                errors.Add($"Frais « {row.Label} » de {row.Promotion} : le tarif ou l’échéance diffère dans SCOLIA.");
                continue;
            }
            if (fee is null)
            {
                fee = new FeeItem { PromotionId = promotion.Id, Kind = row.Kind, PeriodId = period?.Id, CategoryId = category?.Id,
                    Label = row.Label, Amount = row.Amount, DueDate = row.DueDate, Order = row.Order };
                promotion.Fees.Add(fee);
                if (apply) db.FeeItems.Add(fee);
            }
            if (!mappedFees.Add(fee.Id))
                errors.Add($"Frais « {row.Label} » de {row.Promotion} : rubrique en double.");
            feeMap.Add(row.Key, fee);
        }
        return feeMap;
    }

    private static bool SameReceipt(Receipt a, Receipt b) =>
        a.Number == b.Number && a.VerificationCode == b.VerificationCode && a.StudentId == b.StudentId &&
        a.EnrollmentId == b.EnrollmentId && a.AcademicYearId == b.AcademicYearId && a.Date == b.Date &&
        a.Amount == b.Amount && a.Method == b.Method && a.Reference == b.Reference && a.PayerName == b.PayerName &&
        a.PayerPhone == b.PayerPhone && a.Note == b.Note && a.CashierName == b.CashierName && a.Status == b.Status &&
        a.CancelledAtUtc == b.CancelledAtUtc && a.CancelledBy == b.CancelledBy && a.CancellationReason == b.CancellationReason &&
        a.Allocations.Select(x => (x.FeeItemId, x.Amount)).Order().SequenceEqual(
            b.Allocations.Select(x => (x.FeeItemId, x.Amount)).Order());
}
