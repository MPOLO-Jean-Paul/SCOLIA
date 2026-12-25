using System.Collections.ObjectModel;
using System.Globalization;
using System.Net.Http;
using Avalonia.Media;
using Avalonia.Threading;
using Material.Icons;
using Scolia.Bureau.Api;
using Scolia.Bureau.Infrastructure;
using Scolia.Bureau.Ribbon;
using Scolia.Domain.School;

namespace Scolia.Bureau.ViewModels;

/// <summary>Ligne de la liste des apprenants, déjà mise en forme.</summary>
public sealed record StudentRow(Guid Id, string Matricule, string Name, string Gender, string Promotion, string Status, IBrush StatusBrush,
    string Phone, string Balance, string Overdue, IBrush OverdueBrush, string? EnrollmentDate = null, string? PaymentForMonth = null)
{
    public bool HasEnrollmentDate => EnrollmentDate is not null;
    public bool HasPaymentForMonth => PaymentForMonth is not null;
    public bool ShowMissingCode { get; init; }
    public bool HasCodeCaption => ShowMissingCode || !string.IsNullOrWhiteSpace(Matricule);
    public string CodeCaption => string.IsNullOrWhiteSpace(Matricule) ? "Code anonyme : non attribué" : $"Code anonyme : {Matricule}";
}

/// <summary>Liste des apprenants : recherche, filtres par promotion et statut, pagination.</summary>
public sealed class StudentsPage : PageViewModel
{
    private const int PageSize = 50;
    private string search = string.Empty;
    private ChoiceItem? promotion;
    private ChoiceItem? status;
    private StudentRow? selected;
    private int page = 1;
    private int pageCount = 1;
    private int total;
    private int filterRevision;
    private bool effectifUnavailable;
    private bool ready;
    private string subtitle = string.Empty;
    private DispatcherTimer? debounce;
    private CancellationTokenSource? filterLoad;
    private IReadOnlyList<ChoiceItem> promotions = [];

    public StudentsPage(ShellViewModel shell) : base(shell)
    {
        OpenStudentOnPhone = new RelayCommand<StudentRow>(row =>
        {
            if (row is null) return;
            Selected = row;
            _ = Shell.Run(OpenSelectedAsync);
        });
        if (Shell.Can(Perm.StudentsWrite)) Action("Nouvelle inscription", MaterialIconKind.AccountPlus, () => StudentForms.CreateAsync(Shell), primary: true);
        Action("Ouvrir la fiche", MaterialIconKind.Account, OpenSelectedAsync, open: true);
        if (AnonymousCodeActions.CanAssign(Shell)) Action(AnonymousCodeActions.BulkLabel, MaterialIconKind.Incognito, AssignAnonymousCodesAsync);
        if (Shell.Can(Perm.ReportsRead)) Action("Suivi par mois", MaterialIconKind.CalendarCheck, () => Shell.Open(() => new MonthlyPage(Shell)));
        Action("Préparer hors ligne", MaterialIconKind.Download, PrepareOfflineAsync);
        ExportRegistry = new AsyncCommand(ExportRegistryAsync);
        if (Shell.Can(Perm.PaymentsRead))
            PaymentChoices = [.. PaymentChoices.Take(1), new("a_verse", "A versé, même partiellement"), .. PaymentChoices.Skip(1)];
        ActionRefresh();
        MenuAction("Aperçu rapide", MaterialIconKind.Eye, () => WithSelected(id => QuickView.StudentAsync(Shell, id)));
        if (Shell.Can(Perm.PaymentsCreate)) MenuAction("Encaisser", MaterialIconKind.HandCoin, () => WithSelected(id => Shell.Open(() => new CashierPage(Shell, id))));
        if (Shell.Can(Perm.StudentsWrite)) MenuAction("Renommer", MaterialIconKind.Rename, () => WithSelected(async id =>
        {
            if (await StudentForms.RenameAsync(Shell, id)) await RefreshAsync();
        }));
        if (CanDelete(Shell)) MenuAction("Supprimer le dossier", MaterialIconKind.Delete, () => WithSelected(async id =>
        {
            if (await StudentForms.DeleteAsync(Shell, id)) await RefreshAsync();
        }), danger: true);
        ClearFilters = new AsyncCommand(async () =>
        {
            filterRevision++;
            debounce?.Stop();
            search = string.Empty;
            promotion = Promotions.Count > 0 ? Promotions[0] : null;
            sectionChoice = Sections.Count > 0 ? Sections[0] : null;
            status = StatusChoices[0];
            gender = GenderChoices[0];
            payment = PaymentChoices[0];
            month = Months.Count > 0 ? Months[0] : null;
            enrollmentMonth = EnrollmentMonths[0];
            Raise(nameof(EnrollmentMonth));
            page = 1;
            Selected = null;
            Raise(nameof(Search));
            Raise(nameof(Promotion));
            Raise(nameof(SectionChoice));
            Raise(nameof(Status));
            Raise(nameof(Gender));
            Raise(nameof(Payment));
            Raise(nameof(Month));
            Raise(nameof(HasMonthFilter));
            await RefreshAsync();
        });
        PreviousPage = new AsyncCommand(async () => { filterRevision++; page--; await RefreshAsync(); });
        NextPage = new AsyncCommand(async () => { filterRevision++; page++; await RefreshAsync(); });
    }

    private async Task AssignAnonymousCodesAsync()
    {
        if (await AnonymousCodeActions.AssignBulkAsync(Shell)) await RefreshAsync();
    }

    /// <summary>
    /// Consentement explicite avant le téléchargement des fiches nominatives sur l'appareil.
    /// La copie reste isolée dans le cache chiffré du compte, sans exposition publique.
    /// </summary>
    private async Task PrepareOfflineAsync()
    {
        if (!Shell.Api.IsOnline)
        {
            Shell.Notify("Connectez-vous au serveur de l'établissement avant de préparer cet appareil.");
            return;
        }
        if (Shell.Api.Offline?.User is not { Length: > 0 })
        {
            Shell.Notify("Connectez-vous à votre compte avant de préparer les données locales.");
            return;
        }

        var form = new FormViewModel("Préparer cet appareil hors ligne",
            "SCOLIA téléchargera les listes et fiches auxquelles votre compte a accès. Les copies seront chiffrées sur cet appareil.",
            async f =>
            {
                var finance = Shell.Can(Perm.PaymentsRead) && f.Flag("comptes");
                f.Message = "Téléchargement des données autorisées…";
                var result = await OfflinePreparation.RunAsync(Shell.Api, finance, p =>
                {
                    if (p.Completed % 10 == 0 || p.Completed == p.Expected || p.Completed <= 5)
                        f.Message = $"{p.Stage} · {p.Completed}/{p.Expected} éléments traités.";
                });

                var summary = $"{result.Details}/{result.Expected} fiches préparées"
                    + (finance ? $" · {result.Accounts} comptes de paiement" : string.Empty)
                    + (result.Errors > 0 ? $" · {result.Errors} élément(s) indisponible(s)." : ".");
                Shell.Notify(result.Complete ? "Préparation hors ligne terminée : " + summary
                    : "Préparation partielle : " + summary + " Vérifiez la connexion et relancez la préparation.");
                return true;
            })
        {
            SubmitText = "Préparer maintenant",
            Message = "Réalisez cette préparation avant une période sans réseau. Les écritures restent soumises à la synchronisation et à la validation du serveur."
        };
        if (Shell.Can(Perm.PaymentsRead))
            form.AddFlag("comptes", "Inclure les comptes scolaires autorisés (montants et mensualités)", false);
        await Shell.Ask(form);
    }

    public override string Title => Shell.StudentTerms.PluralTitle;
    public override string Subtitle => subtitle;
    public override MaterialIconKind Glyph => MaterialIconKind.AccountGroupOutline;

    public ObservableCollection<StudentRow> Items { get; } = [];
    /// <summary>Chaque fiche Android ouvre directement le dossier, sans sélection invisible ni double-clic.</summary>
    public RelayCommand<StudentRow> OpenStudentOnPhone { get; }
    public IReadOnlyList<ChoiceItem> Promotions { get => promotions; private set => Set(ref promotions, value); }
    public IReadOnlyList<ChoiceItem> StatusChoices { get; } = Labels.Statuses.Prepend(new ChoiceItem(string.Empty, "Tous les statuts")).ToList();

    // ---------- Filtre par section (filière) : toutes les promotions de la section ----------
    private IReadOnlyList<ChoiceItem> sections = [new ChoiceItem(string.Empty, "Toutes les sections")];
    private ChoiceItem? sectionChoice;
    public IReadOnlyList<ChoiceItem> Sections { get => sections; private set { if (Set(ref sections, value)) Raise(nameof(HasSections)); } }
    /// <summary>Le filtre n'apparaît que si l'établissement a créé des sections.</summary>
    public bool HasSections => sections.Count > 1;
    public ChoiceItem? SectionChoice
    {
        get => sectionChoice;
        set { if (Set(ref sectionChoice, value) && ready) ApplyFilter(); }
    }

    public string Search
    {
        get => search;
        set { if (Set(ref search, value)) ScheduleSearch(); }
    }

    public ChoiceItem? Promotion
    {
        get => promotion;
        set { if (Set(ref promotion, value) && ready) ApplyFilter(); }
    }

    public ChoiceItem? Status
    {
        get => status;
        set { if (Set(ref status, value) && ready) ApplyFilter(); }
    }

    // ---------- Tri par sexe, par situation de paiement et par mois ----------
    private ChoiceItem? gender;
    private ChoiceItem? payment;
    private ChoiceItem? month;
    private IReadOnlyList<ChoiceItem> months = [new ChoiceItem(string.Empty, "Toute l'année")];
    public IReadOnlyList<ChoiceItem> GenderChoices { get; } =
        [new(string.Empty, "Tous les sexes"), new("M", "Masculin"), new("F", "Féminin")];
    /// <summary>Les pris en charge ont leur propre choix : jamais comptés « en ordre » ni « en retard ».</summary>
    public IReadOnlyList<ChoiceItem> PaymentChoices { get; } =
    [
        new(string.Empty, "Tous les paiements"), new("en_ordre", "En ordre"), new("en_retard", "En retard"),
        new("jamais_paye", "Jamais payé"), new("pris_en_charge", "Pris en charge")
    ];
    public IReadOnlyList<ChoiceItem> Months { get => months; private set => Set(ref months, value); }
    public ChoiceItem? Gender
    {
        get => gender;
        set { if (Set(ref gender, value) && ready) ApplyFilter(); }
    }
    public ChoiceItem? Payment
    {
        get => payment;
        set
        {
            if (!Set(ref payment, value)) return;
            // Le mois n'a de sens qu'avec une situation de paiement (hors pris en charge).
            if (!HasMonthFilter && month is { Value.Length: > 0 }) { month = Months[0]; Raise(nameof(Month)); }
            Raise(nameof(HasMonthFilter));
            if (ready) ApplyFilter();
        }
    }
    public bool HasMonthFilter => payment is { Value: "a_verse" or "en_ordre" or "en_retard" or "jamais_paye" } && months.Count > 1;
    public ChoiceItem? Month
    {
        get => month;
        set { if (Set(ref month, value) && ready) ApplyFilter(); }
    }

    private ChoiceItem? enrollmentMonth;
    private IReadOnlyList<ChoiceItem> enrollmentMonths = MonthsForRegistry(null);
    public IReadOnlyList<ChoiceItem> EnrollmentMonths
    {
        get => enrollmentMonths;
        private set => Set(ref enrollmentMonths, value);
    }

    public ChoiceItem? EnrollmentMonth
    {
        get => enrollmentMonth;
        set { if (Set(ref enrollmentMonth, value) && ready) ApplyFilter(); }
    }

    private DateOnly? SelectedEnrollmentMonth =>
        DateOnly.TryParseExact(EnrollmentMonth?.Value, "yyyy-MM-dd", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var month) ? month : null;

    private static IReadOnlyList<ChoiceItem> MonthsForRegistry(AcademicYearDto? year)
    {
        var current = DateTime.Today.Year;
        var first = year?.StartDate.Year ?? current - 1;
        var last = Math.Clamp(year?.EndDate.Year ?? current, first, Math.Min(9999, first + 2));
        var french = CultureInfo.GetCultureInfo("fr-FR");
        var choices = new List<ChoiceItem> { new(string.Empty, "Tous les mois") };
        for (var calendar = first; calendar <= last; calendar++)
            for (var month = 1; month <= 12; month++)
            {
                var day = new DateOnly(calendar, month, 1);
                choices.Add(new ChoiceItem(day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    day.ToString("MMMM yyyy", french)));
            }
        return choices;
    }

    public bool CanExportRegistry => Shell.Can(Perm.SettingsWrite);
    public AsyncCommand ExportRegistry { get; }
    private IReadOnlyList<PromotionCount> promotionCounts = [];
    public IReadOnlyList<PromotionCount> PromotionCounts
    {
        get => promotionCounts;
        private set
        {
            if (Set(ref promotionCounts, value)) Raise(nameof(HasPromotionCounts));
        }
    }
    public bool HasPromotionCounts => PromotionCounts.Count > 0;
    public string EffectifText => effectifUnavailable ? "Effectif indisponible hors ligne" : $"Effectif · {total:N0}";
    public string FilterScope => $"{Promotion?.Label ?? "Toutes les promotions"} · {EnrollmentMonth?.Label ?? "Tous les mois"}";
    public string? PaymentScope => Payment is { Value.Length: > 0 } choice
        ? $"{choice.Label} · {(HasMonthFilter ? Month?.Label : null) ?? "Toute l’année"}" : null;
    public bool HasPaymentScope => PaymentScope is not null;

    private Task ExportRegistryAsync()
    {
        if (!CanExportRegistry) return Task.CompletedTask;
        var promotionId = Promotion?.Value;
        var month = SelectedEnrollmentMonth;
        var includePayments = Shell.Can(Perm.PaymentsRead);
        var filtered = !string.IsNullOrEmpty(promotionId) || month is not null;
        var form = new FormViewModel(includePayments ? "Classeur avec paiements" : "Classeur sans paiements",
            "Registre de l’année courante", f =>
                filtered && f.ChoiceValue("scope") == "year"
                    ? Shell.SaveRegistryAsync(includePayments)
                    : Shell.SaveRegistryAsync(includePayments, promotionId, month))
        {
            SubmitText = "Choisir où enregistrer",
            Message = (includePayments
                ? "Le classeur contient les dossiers, les inscriptions et les reçus. "
                : "Le classeur contient les dossiers et les inscriptions. ")
                + "Seuls la promotion et le mois d’inscription limitent l’export. La recherche et les autres filtres sont ignorés. "
                + "Réimportez-le depuis Données → Importation du classeur.",
        };
        if (filtered)
            form.AddChoice("scope", "Dossiers à exporter", new List<ChoiceItem>
            {
                new("selection", FilterScope),
                new("year", "Toute l’année · toutes les promotions"),
            }, "selection", required: true);
        return Shell.Ask(form);
    }

    public StudentRow? Selected { get => selected; set => Set(ref selected, value); }
    public string EmptyTitle { get; private set; } = string.Empty;
    public string EmptyHint { get; private set; } = string.Empty;
    public string ResetFiltersTooltip => $"Affiche à nouveau tous les {Shell.StudentTerms.Plural}, sans filtre";
    public string PageText => $"Page {page} sur {pageCount}";
    public bool CanPrevious => page > 1;
    public bool CanNext => page < pageCount;

    public AsyncCommand PreviousPage { get; }
    public AsyncCommand NextPage { get; }
    public AsyncCommand ClearFilters { get; }

    // Chargement isolé, uniquement après contrôle des droits par l’adaptateur.
    internal int FlutterPage => page;
    internal Task LoadForFlutterAsync(string query, int requestedPage)
    {
        search = query;
        page = requestedPage;
        return LoadAsync();
    }

    public override async Task LoadAsync()
    {
        if (!ready)
        {
            var account = Shell.Session;
            async Task<IReadOnlyList<ChoiceItem>> ReadPromotionsAsync()
            {
                try { return await PromotionChoicesAsync(withAll: true); }
                catch (OfflineException) when (!Shell.Api.IsOnline)
                {
                    return [new ChoiceItem(string.Empty, "Toutes les promotions")];
                }
            }
            async Task<List<T>?> ReadOptionalAsync<T>(string path)
            {
                try { return await Shell.Api.GetAsync<List<T>>(path); }
                catch (Exception ex) when (ex is ApiException or HttpRequestException) { return null; }
            }

            // Ces filtres sont indépendants : trois requêtes s'effectuent ensemble,
            // au lieu d'additionner trois allers-retours réseau avant le registre.
            var promotionsTask = ReadPromotionsAsync();
            var sectionsTask = ReadOptionalAsync<SectionDto>("api/etablissement/sections");
            var yearsTask = ReadOptionalAsync<AcademicYearDto>("api/etablissement/annees");
            await Task.WhenAll(promotionsTask, sectionsTask, yearsTask);
            if (!ReferenceEquals(Shell.Session, account)) return;
            var choices = await promotionsTask;
            Promotions = choices;
            promotion = choices[0];
            if (await sectionsTask is { } list)
                Sections = [new ChoiceItem(string.Empty, "Toutes les sections"), .. list.Where(s => s.IsActive || s.PromotionCount > 0)
                    .Select(s => new ChoiceItem(s.Id.ToString(), $"{s.Code} · {s.Name}"))];
            sectionChoice = Sections[0];
            Raise(nameof(SectionChoice));
            status = StatusChoices[0];
            gender = GenderChoices[0];
            payment = PaymentChoices[0];
            if (await yearsTask is { } years && years.FirstOrDefault(y => y.IsCurrent) is { } current)
            {
                Months = [new ChoiceItem(string.Empty, "Toute l'année"), .. current.Periods.OrderBy(x => x.Order)
                    .Select(x => new ChoiceItem(x.Id.ToString(), x.Name))];
                EnrollmentMonths = MonthsForRegistry(current);
            }
            month = Months[0];
            enrollmentMonth = EnrollmentMonths[0];
            Raise(nameof(EnrollmentMonth));
            Raise(nameof(Promotion));
            Raise(nameof(Status));
            Raise(nameof(Gender));
            Raise(nameof(Payment));
            Raise(nameof(Month));
            Raise(nameof(HasMonthFilter));
            ready = true;
        }

        var revision = filterRevision;
        var enrolledMonth = SelectedEnrollmentMonth;
        var paymentFiltered = Payment is { Value.Length: > 0 };
        var query = ScoliaClient.Query(
            ("q", Search.Trim()), ("inscritMois", enrolledMonth), ("promotionId", Promotion?.Value), ("sectionId", SectionChoice?.Value), ("statut", Status?.Value),
            ("sexe", Gender?.Value), ("paiement", Payment?.Value), ("periodeId", HasMonthFilter ? Month?.Value : null),
            ("page", page), ("taille", PageSize), ("effectifs", "true"));
        OfflineStudentSearch.Result? local = null;
        PagedResult<StudentListItem> result;
        using var request = new CancellationTokenSource();
        filterLoad = request;
        try
        {
            if (!Shell.Api.IsOnline && !paymentFiltered && Gender is { Value.Length: > 0 })
                Shell.Notify("Hors ligne : le tri par sexe reprend dès le retour du serveur.");
            if (!Shell.Api.IsOnline && !paymentFiltered && Shell.Api.Offline is { } store)
            {
                var promotionCode = Promotion?.Value is { Length: > 0 } selectedPromotion
                    ? Promotions.FirstOrDefault(x => x.Value == selectedPromotion)?.Label.Split('·')[0].Trim()
                    : null;
                // La reconstruction d'un index (cache froid) et les recherches
                // sur plusieurs milliers de dossiers ne doivent jamais figer l'UI.
                var localTerm = Search.Trim();
                var localStatus = Status?.Value;
                var localPage = page;
                local = await Task.Run(() => OfflineStudentSearch.Search(
                    store, localTerm, promotionCode, localStatus, localPage, PageSize, enrolledMonth), request.Token);
            }
            result = local?.Page ?? await Shell.Api.GetAsync<PagedResult<StudentListItem>>("api/apprenants" + query, request.Token);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { return; }
        catch (OfflineException) when (paymentFiltered)
        {
            if (revision != filterRevision) return;
            effectifUnavailable = true;
            Items.Clear();
            Selected = null;
            PromotionCounts = [];
            page = pageCount = 1;
            EmptyTitle = "Paiements de ce filtre indisponibles hors ligne";
            EmptyHint = "Reconnectez-vous pour vérifier les versements de l’échéance choisie.";
            subtitle = "Filtre de paiement en attente de connexion";
            RaiseRegistryLabels();
            return;
        }
        finally { if (ReferenceEquals(filterLoad, request)) filterLoad = null; }
        if (revision != filterRevision) return;
        page = result.Page;
        if (local is null && enrolledMonth is { } selectedMonth && result.Items.Any(row =>
            row.EnrolledOn is not { } date || date.Year != selectedMonth.Year || date.Month != selectedMonth.Month))
            throw new ApiException("Le serveur doit être mis à jour pour filtrer par mois d’inscription.", 409);

        effectifUnavailable = false;
        total = result.Total;
        PromotionCounts = result.PromotionCounts ?? [];
        pageCount = Math.Max(1, (int)Math.Ceiling(total / (double)PageSize));
        if (page > pageCount) page = pageCount;

        CollectionSync.Apply(Items, result.Items.Select(s =>
        {
            var late = s.Overdue > 0;
            // Un apprenant pris en charge est signalé comme tel, jamais comme « à jour » parmi les payants.
            var sponsored = s.Sponsorship == "Pris en charge";
            var situation = sponsored ? "Pris en charge"
                : (late ? Money(s.Overdue) : "À jour") + (s.Sponsorship is { Length: > 0 } ? " · PEC partielle" : string.Empty);
            return new StudentRow(
                s.Id, s.Matricule, Format.FullName(s.LastName, s.MiddleName, s.FirstName), Labels.Gender(s.Gender), s.PromotionCode ?? "—",
                Labels.Status(s.Status ?? string.Empty), ThemeBrush.Get(Labels.Tone(s.Status ?? string.Empty) switch { "green" => "ToneGreen", "red" => "ToneRed", "orange" => "ToneOrange", _ => "ToneNeutral" }),
                s.GuardianPhone ?? "—", Money(s.Balance), situation, ThemeBrush.Get(sponsored ? "TonePurple" : late ? "ToneRed" : "ToneGreen"),
                (!Phone || enrolledMonth is not null) && s.EnrolledOn is { } date ? Format.Date(date) : null,
                s.MonthlyPayment is { } monthly ? $"Échéance · Versé {Money(monthly.Paid)} · Reste {Money(monthly.Remaining)}" : null)
            {
                ShowMissingCode = AnonymousCodeActions.CanAssign(Shell)
            };
        }));

        subtitle = Format.Count(total, Shell.StudentTerms.Singular, Shell.StudentTerms.Plural) + (Promotion is { Value.Length: > 0 } ? $" · {Promotion.Label}" : string.Empty)
            + (EnrollmentMonth is { Value.Length: > 0 } ? $" · inscription en {EnrollmentMonth.Label}" : string.Empty)
            + (Gender is { Value.Length: > 0 } ? $" · {Gender.Label}" : string.Empty)
            + (Payment is { Value.Length: > 0 } ? $" · {Payment.Label}" + (HasMonthFilter && Month is { Value.Length: > 0 } ? $" en {Month.Label}" : string.Empty) : string.Empty);
        if (!Shell.Api.IsOnline)
            subtitle += local is { Complete: false }
                ? $" · recherche locale ({local.Loaded}/{local.Registered} dossiers disponibles)"
                : " · copie locale, non actualisée";
        // Liste vide : sans filtre, l'établissement n'a encore aucun apprenant ; avec un filtre, il faut l'élargir.
        var filtered = Search.Trim().Length > 0 || Promotion is { Value.Length: > 0 } || SectionChoice is { Value.Length: > 0 } || Status is { Value.Length: > 0 }
            || Gender is { Value.Length: > 0 } || Payment is { Value.Length: > 0 } || enrolledMonth is not null;
        EmptyTitle = filtered ? $"Aucun {Shell.StudentTerms.Singular} trouvé" : $"Aucun {Shell.StudentTerms.Singular} inscrit";
        EmptyHint = local is { Complete: false }
            ? "Recherche limitée aux dossiers téléchargés sur cet appareil. Reconnectez-vous pour voir le registre complet."
            : filtered ? "Modifiez la recherche, ou choisissez « Toutes les promotions » et « Tous les statuts »."
            : "Inscrivez le premier avec « Nouvelle inscription ».";
        RaiseRegistryLabels();
    }

    private void RaiseRegistryLabels()
    {
        Raise(nameof(EffectifText));
        Raise(nameof(FilterScope));
        Raise(nameof(PaymentScope));
        Raise(nameof(HasPaymentScope));
        Raise(nameof(EmptyTitle));
        Raise(nameof(EmptyHint));
        Raise(nameof(Subtitle));
        Raise(nameof(PageText));
        Raise(nameof(CanPrevious));
        Raise(nameof(CanNext));
    }

    /// <summary>Attend une pause de frappe avant de chercher, pour ne pas envoyer une requête par lettre.</summary>
    private void ScheduleSearch()
    {
        filterRevision++;
        filterLoad?.Cancel();
        debounce?.Stop();
        var scheduled = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(Shell.Api.IsOnline ? 100 : 1) };
        debounce = scheduled;
        scheduled.Tick += async (_, _) =>
        {
            scheduled.Stop();
            if (!ReferenceEquals(debounce, scheduled)) return;
            debounce = null;
            page = 1;
            await RefreshAsync();
        };
        scheduled.Start();
    }

    private void ApplyFilter()
    {
        filterRevision++;
        filterLoad?.Cancel();
        debounce?.Stop();
        debounce = null;
        page = 1;
        _ = RefreshAsync();
    }

    /// <summary>Supprimer un dossier : le secrétariat, qui inscrit les apprenants et gère les sauvegardes.</summary>
    public static bool CanDelete(ShellViewModel shell) => shell.Can(Perm.StudentsWrite) && shell.Can(Perm.BackupManage);

    private Task WithSelected(Func<Guid, Task> work)
    {
        if (Selected is null)
        {
            Shell.Notify($"Sélectionnez un {Shell.StudentTerms.Singular} dans la liste.");
            return Task.CompletedTask;
        }
        return work(Selected.Id);
    }

    /// <summary>Ouvre la fiche de l'apprenant sélectionné : double-clic ou bouton.</summary>
    public async Task OpenSelectedAsync()
    {
        if (Selected is null)
        {
            Shell.Notify($"Sélectionnez un {Shell.StudentTerms.Singular} dans la liste.");
            return;
        }
        var id = Selected.Id;
        await Shell.Open(() => new StudentDetailPage(Shell, id));
    }
}

/// <summary>Ligne d'inscription de la fiche.</summary>
public sealed record EnrollmentRow(string Year, string Promotion, string EnrolledOn, string Status, IBrush StatusBrush, string Exit);

/// <summary>Ligne du compte : une échéance, son montant et ce qui reste à payer.</summary>
public sealed record AccountRow(string Label, string DueDate, string Amount, string Covered, string Paid, string Remaining, string Status, IBrush StatusBrush);

/// <summary>Prise en charge affichée sur la fiche.</summary>
public sealed record SponsorshipRow(Guid Id, string Sponsor, string Reason, string Since, string Covered, string Status, bool Active, string Type = "Historique");

/// <summary>Fiche d'un apprenant : identité, inscriptions, compte, reçus et prises en charge.</summary>
public sealed class StudentDetailPage : PageViewModel
{
    private readonly Guid studentId;
    private string title = string.Empty;
    private string subtitle = string.Empty;
    private StudentDto? student;
    private EnrollmentDto? enrollment;
    private SponsorshipRow? selectedSponsorship;

    public StudentDetailPage(ShellViewModel shell, Guid studentId) : base(shell)
    {
        this.studentId = studentId;
        title = $"Fiche {Shell.StudentTerms.Singular}";
        EndSponsorship = new AsyncCommand(() => Shell.Run(EndSelectedSponsorshipAsync));
        if (Shell.Can(Perm.PaymentsCreate)) Action("Encaisser", MaterialIconKind.HandCoin, () => Shell.Open(() => new CashierPage(Shell, studentId)), primary: true);
        if (Shell.Can(Perm.StudentsWrite)) Action("Modifier", MaterialIconKind.Pencil, EditAsync);
        if (Shell.Can(Perm.StudentsWrite)) Action("Renommer", MaterialIconKind.Rename, RenameAsync);
        if (Shell.Can(Perm.StudentFinanceRead)) Action("Relevé de compte", MaterialIconKind.FileDocument, StatementAsync);
        if (Shell.Can(Perm.StudentsWrite)) Action("Documents officiels", MaterialIconKind.FileDocumentOutline, OfficialDocumentsAsync);
        if (Shell.Can(Perm.UsersManage)) Action("Accès parental", MaterialIconKind.AccountKeyOutline, () => ParentAccessDialog.OpenAsync(Shell, studentId));
        // Les anciens établissements ITM conservent leurs bulletins existants.
        // L'action n'apparaît que pour les nouveaux profils scolaires APRÈS
        // leur activation officielle ; elle n'écrit aucune note.
        var profile = Shell.Session?.InstitutionType;
        var schoolCycles = InstitutionProfiles.IsEnabled(profile) &&
            profile is (InstitutionProfiles.Maternelle or InstitutionProfiles.Primaire
                or InstitutionProfiles.Secondaire or InstitutionProfiles.ComplexeScolaire);
        if (schoolCycles && Shell.Can(Perm.AcademicsRead))
            Action("Carnet / bulletin provisoire", MaterialIconKind.FileDocumentOutline,
                OpenSchoolBulletinAsync);
        CanOpenItmBulletin = !schoolCycles && profile != InstitutionProfiles.SuperieurLmd && Shell.Can(Perm.AcademicsRead);
        if (CanOpenItmBulletin)
            Action("Cotes et bulletin", MaterialIconKind.Certificate, OpenItmBulletinAsync, primary: !Shell.Can(Perm.PaymentsCreate));
        OpenItmBulletinCommand = new AsyncCommand(() => Shell.Run(OpenItmBulletinAsync));
        ManageAnonymousCodeCommand = new AsyncCommand(() => Shell.Run(ManageAnonymousCodeAsync));
        if (Shell.Can(Perm.StudentsWrite)) Action("Changer le statut", MaterialIconKind.AccountSwitch, ChangeStatusAsync);
        if (Shell.Can(Perm.StudentsWrite)) Action("Changer de promotion", MaterialIconKind.SwapHorizontal, ChangePromotionAsync);
        if (Shell.Can(Perm.SponsorshipManage)) Action("Prise en charge", MaterialIconKind.ShieldAccount, NewSponsorshipAsync);
        if (Shell.Can(Perm.PaymentsRead) && Shell.Can(Perm.StudentsWrite)) Action("Préparer une relance WhatsApp", MaterialIconKind.Whatsapp, RemindAsync);
        if (Shell.Can(Perm.StudentsWrite))
        {
            MenuAction("Autoriser les notifications automatiques WhatsApp", MaterialIconKind.Whatsapp, AuthorizeParentWhatsAppAsync);
            MenuAction("Retirer le consentement WhatsApp", MaterialIconKind.Whatsapp, WithdrawParentWhatsAppAsync);
        }
        if (StudentsPage.CanDelete(Shell)) Action("Supprimer le dossier", MaterialIconKind.Delete, DeleteAsync, danger: true);
        ActionRefresh();
    }

    public bool CanOpenItmBulletin { get; }
    public AsyncCommand OpenItmBulletinCommand { get; }
    public AsyncCommand ManageAnonymousCodeCommand { get; }
    private EnrollmentDto? AnonymousEnrollment => student?.Enrollments.FirstOrDefault(e => e.AcademicYear == Shell.Session?.CurrentYear && (e.Status is "Actif" or "Suspendu"));
    public bool CanManageAnonymousCode => AnonymousCodeActions.CanAssign(Shell) && AnonymousEnrollment is not null;
    public string AnnualAnonymousCode => string.IsNullOrWhiteSpace(student?.Matricule) ? "Non attribué" : student!.Matricule;
    public string AnonymousCodeActionLabel => string.IsNullOrWhiteSpace(student?.Matricule) ? "Attribuer le code annuel" : "Gérer le code annuel";

    private async Task ManageAnonymousCodeAsync()
    {
        if (!CanManageAnonymousCode || AnonymousEnrollment is not { } current) return;
        if (await AnonymousCodeActions.ManageAsync(Shell, current.Id, current.PromotionId)) await RefreshAsync();
    }

    private async Task OpenItmBulletinAsync()
    {
        if (enrollment is not { } current)
        {
            Shell.Notify("Aucune inscription disponible pour afficher les cotes.");
            return;
        }
        await Shell.Open(() => new DeliberationPage(Shell, current.PromotionId, current.Id));
    }

    private async Task OpenSchoolBulletinAsync()
    {
        if (enrollment is null)
        {
            Shell.Notify("Aucune inscription disponible pour afficher ce carnet.");
            return;
        }
        await Shell.Open(() => new SchoolBulletinPage(Shell, enrollment.Id));
    }

    private async Task OfficialDocumentsAsync()
    {
        if (!Shell.Can(Perm.StudentsWrite) || student is null || student.Enrollments.Count == 0)
        {
            Shell.Notify("Aucune inscription disponible pour un document officiel.");
            return;
        }
        var choices = student.Enrollments.OrderByDescending(e => e.AcademicYear, StringComparer.Ordinal).ThenByDescending(e => e.EnrolledOn)
            .Select(e => new ChoiceItem(e.Id.ToString(), $"{e.AcademicYear} · {e.PromotionCode} · {Labels.Status(e.Status)}")).ToList();
        var form = new FormViewModel("Documents officiels", "Choisissez l'inscription et le document. Le PDF reprend les données enregistrées et contient un QR de vérification de son émission.", async f =>
        {
            if (!Shell.Can(Perm.StudentsWrite) || !Guid.TryParse(f.ChoiceValue("inscription"), out var id) ||
                !choices.Any(c => c.Value == id.ToString()))
                throw new InvalidOperationException("Choisissez une inscription autorisée.");
            var kind = f.ChoiceValue("type");
            if (kind is not ("attestation" or "certificat")) throw new InvalidOperationException("Choisissez le document.");
            var (data, _) = await Shell.Api.PostDocumentAsync($"api/inscriptions/{id}/documents/{kind}", new { signatory = f.ChoiceValue("signataire"), purpose = f.ChoiceValue("destination") });
            var location = Files.Save(data, kind == "certificat" ? "certificat-scolarite.pdf" : "attestation-inscription.pdf");
            Shell.Notify($"Document enregistré : {location}");
            return true;
        }) { SubmitText = "Générer le PDF" };
        form.AddChoice("inscription", "Inscription", choices, enrollment?.Id.ToString() ?? choices[0].Value, required: true);
        form.AddChoice("type", "Type de document", [
            new ChoiceItem("attestation", "Attestation d'inscription"),
            new ChoiceItem("certificat", "Certificat de scolarité (année courante active)"),
        ], "attestation", required: true);
        form.AddChoice("signataire", "Fonction du signataire (signature à apposer)", SchoolDocumentPresentation.Signatories(Shell.Session?.InstitutionType)
            .Select(x => new ChoiceItem(x.Code, x.Label)).ToList(), "responsable", required: true);
        form.AddChoice("destination", "Destination administrative", SchoolDocumentPresentation.Purposes
            .Select(x => new ChoiceItem(x.Code, x.Label)).ToList(), "general", required: true);
        await Shell.Ask(form);
    }

    private async Task RenameAsync()
    {
        if (await StudentForms.RenameAsync(Shell, studentId)) await RefreshAsync();
    }

    /// <summary>Dossier supprimé : la fiche n'existe plus, on revient à la liste des apprenants.</summary>
    private async Task DeleteAsync()
    {
        if (!await StudentForms.DeleteAsync(Shell, studentId)) return;
        await Shell.LeaveDeletedAsync(this, () => new StudentsPage(Shell));
    }

    private string? whatsAppLink;

    /// <summary>Relance du parent depuis la fiche : le message cite le reste exigible et les mois en retard.</summary>
    private Task RemindAsync()
    {
        if (whatsAppLink is { Length: > 0 }) return Shell.Open(() => new DebtorsPage(Shell));
        else Shell.Notify(student?.GuardianPhone is null && student?.GuardianPhone2 is null
            ? "Aucun contact parent sur la fiche : ajoutez-le avec « Modifier »."
            : "Rien à relancer : aucun mois en retard.");
        return Task.CompletedTask;
    }

    private async Task AuthorizeParentWhatsAppAsync()
    {
        if (enrollment is not { } current || !Shell.Can(Perm.StudentsWrite) ||
            ParentWhatsApp.Digits(string.IsNullOrWhiteSpace(student?.GuardianPhone) ? student?.GuardianPhone2 : student?.GuardianPhone) is not { } digits)
        { Shell.Notify("Ajoutez un contact parent valide."); return; }
        var account = Shell.Session;
        var form = new FormViewModel("Consentement WhatsApp du parent", $"{title} · {current.PromotionCode} · +{digits}", async f =>
        {
            if (!ReferenceEquals(account,Shell.Session) || Shell.IsLocked || enrollment?.Id!=current.Id) return false;
            if (!f.Flag("consentement")) throw new InvalidOperationException("Le parent doit autoriser expressément ces notifications automatiques.");
            var result=await Shell.Api.SendAsync<ParentPreparationResult>(HttpMethod.Post,"api/notifications-parents/consentement-automatique",
                new { enrollmentId=current.Id, expectedParent=digits, purpose=f.ChoiceValue("type"), explicitAutomaticConsent=true });
            Shell.Notify(result.Notice);
            return true;
        })
        { Message = "Le parent a demandé et accepté ce canal, ce numéro et ce type de contenu. Il peut retirer son consentement auprès du secrétariat.", SubmitText = "Enregistrer le consentement" };
        form.AddChoice("type","Notifications autorisées",[new("arrears","Relances de paiement"),new("bulletin","Bulletins PDF après clôture")],required:true);
        form.AddFlag("consentement","Je confirme l’autorisation explicite du parent",false);
        await Shell.Ask(form);
    }

    private async Task WithdrawParentWhatsAppAsync()
    {
        if (enrollment is not { } current || !Shell.Can(Perm.StudentsWrite)) return;
        var account = Shell.Session;
        if (!await Shell.Confirm("Retirer le consentement WhatsApp", $"{title} · {current.PromotionCode}. Annuler toute notification future pour cette inscription ?", "Retirer") || !ReferenceEquals(account,Shell.Session) || Shell.IsLocked || enrollment?.Id != current.Id) return;
        await Shell.Api.SendAsync(HttpMethod.Delete,$"api/notifications-parents/consentement/{current.Id}",new { });
        Shell.Notify("Consentement retiré. Une nouvelle autorisation sera requise.");
    }

    public Guid StudentId => studentId;
    public override string Title => title;
    public override string Subtitle => subtitle;
    public override MaterialIconKind Glyph => MaterialIconKind.AccountOutline;

    public ObservableCollection<InfoLine> Details { get; } = [];
    public ObservableCollection<KpiVm> Totals { get; } = [];
    public ObservableCollection<EnrollmentRow> Enrollments { get; } = [];
    public ObservableCollection<AccountRow> Lines { get; } = [];
    public ObservableCollection<ReceiptLineVm> Receipts { get; } = [];
    public ObservableCollection<SponsorshipRow> Sponsorships { get; } = [];

    public SponsorshipRow? SelectedSponsorship { get => selectedSponsorship; set => Set(ref selectedSponsorship, value); }

    /// <summary>Ferme une prise en charge en gardant son historique.</summary>
    public AsyncCommand EndSponsorship { get; private set; } = null!;
    public bool CanManageSponsorships => Shell.Can(Perm.SponsorshipManage);
    public bool CanReadFinance => Shell.Can(Perm.StudentFinanceRead);

    internal static EnrollmentDto? OperationalEnrollment(IReadOnlyList<EnrollmentDto> entries, string? currentYear)
    {
        var candidates = string.IsNullOrEmpty(currentYear) ? entries : entries.Where(e => e.AcademicYear == currentYear);
        return candidates.OrderByDescending(e => e.Status is "Actif" or "Suspendu")
            .ThenByDescending(e => e.AcademicYear, StringComparer.Ordinal).ThenByDescending(e => e.EnrolledOn).FirstOrDefault();
    }

    public override async Task LoadAsync()
    {
        var priorEnrollment = enrollment?.Id;
        student = await Shell.Api.GetAsync<StudentDto>($"api/apprenants/{studentId}");
        enrollment = OperationalEnrollment(student.Enrollments, Shell.Session?.CurrentYear);
        if (priorEnrollment != enrollment?.Id) { whatsAppLink = null; Totals.Clear(); Lines.Clear(); Receipts.Clear(); Sponsorships.Clear(); SelectedSponsorship = null; }
        Raise(nameof(CanReadFinance));
        Raise(nameof(CanManageAnonymousCode));
        Raise(nameof(AnnualAnonymousCode));
        Raise(nameof(AnonymousCodeActionLabel));
        var nextTitle = Format.FullName(student.LastName, student.MiddleName, student.FirstName);
        var nextSubtitle = Format.Line(Format.CodeLabel(student.Matricule), enrollment?.PromotionCode ?? "sans promotion courante", enrollment?.AcademicYear ?? Shell.Session?.CurrentYear ?? string.Empty, Labels.Status(enrollment?.Status ?? ""));
        if (title != nextTitle)
        {
            title = nextTitle;
            Raise(nameof(Title));
            Raise(nameof(Heading));
        }
        if (subtitle != nextSubtitle)
        {
            subtitle = nextSubtitle;
            Raise(nameof(Subtitle));
        }

        var details = new List<InfoLine>
        {
            new("Matricule", student.Matricule),
            new("Sexe", Labels.Gender(student.Gender)),
            new("Date de naissance", student.BirthDate is { } b ? $"{Format.Date(b)}{(student.BirthPlace is { } p ? $" à {p}" : string.Empty)}" : "—"),
        };
        if (student.PermanentNumber is { Length: > 0 } permanent) details.Add(new InfoLine("N° permanent", permanent));
        details.Add(new InfoLine("Adresse", student.Address ?? "—"));
        details.Add(new InfoLine("Parent ou tuteur", string.IsNullOrWhiteSpace(student.GuardianName) ? "—" : student.GuardianName));
        details.Add(new InfoLine("Contact parent", student.GuardianPhone ?? student.GuardianPhone2 ?? "—"));
        CollectionSync.Apply(Details, details);
        CollectionSync.Apply(Enrollments, student.Enrollments.OrderByDescending(e => e.AcademicYear, StringComparer.Ordinal)
            .ThenByDescending(e => e.EnrolledOn).Select(e => new EnrollmentRow(e.AcademicYear,
            $"{e.PromotionCode} · {e.PromotionName}", Format.Date(e.EnrolledOn), Labels.Status(e.Status),
            Tone(e.Status), e.ExitDate is { } x ? $"{Format.Date(x)}{(e.ExitReason is null ? string.Empty : $" · {e.ExitReason}")}" : "—")));

        if (!CanReadFinance)
        {
            whatsAppLink = null;
            Totals.Clear(); Lines.Clear(); Receipts.Clear(); Sponsorships.Clear(); SelectedSponsorship = null;
            return;
        }
        if (enrollment is null)
        {
            whatsAppLink = null;
            Lines.Clear();
            Receipts.Clear();
            Sponsorships.Clear();
            CollectionSync.Apply(Totals, new[] { new KpiVm("Compte", "Sans inscription courante", "Consultez l’historique ou inscrivez " + Shell.StudentTerms.Elided + " pour l’année en cours.", ThemeBrush.Get("ToneNeutral"), MaterialIconKind.AccountOffOutline) });
            return;
        }

        var accountEnrollment = enrollment.Id;
        var accountTask = Shell.Api.GetAsync<AccountDto>($"api/inscriptions/{accountEnrollment}/compte");
        var sponsorshipsTask = Shell.Api.GetAsync<List<SponsorshipDto>>($"api/inscriptions/{accountEnrollment}/prises-en-charge");
        await Task.WhenAll(accountTask, sponsorshipsTask);
        if (!CanReadFinance || enrollment?.Id != accountEnrollment) { whatsAppLink = null; Totals.Clear(); Lines.Clear(); Receipts.Clear(); Sponsorships.Clear(); SelectedSponsorship = null; return; }
        var account = await accountTask;
        var sponsorships = await sponsorshipsTask;
        whatsAppLink = account.WhatsAppLink;
        CollectionSync.Apply(Totals, new KpiVm[]
        {
            new("Solde à payer", Money(account.Balance), $"Total net de l'année {Money(account.TotalNet)}", ThemeBrush.Get(account.Balance > 0 ? "ToneOrange" : "ToneGreen"), MaterialIconKind.WalletOutline),
            new("Reste exigible", Money(account.Overdue), $"{account.OverdueCount} échéance(s) en retard", ThemeBrush.Get(account.Overdue > 0 ? "ToneRed" : "ToneGreen"), MaterialIconKind.AlertCircleOutline),
            new("Déjà payé", Money(account.TotalPaid), $"Pris en charge : {Money(account.TotalCovered)}", ThemeBrush.Get("ToneGreen"), MaterialIconKind.CheckCircleOutline),
            new("Ancienneté", account.AgingBucket, $"Année {account.AcademicYear}", ThemeBrush.Get("ToneBlue"), MaterialIconKind.ProgressClock),
        });
        CollectionSync.Apply(Lines, account.Lines.Select(l => new AccountRow(l.Label, Format.Date(l.DueDate), Money(l.Amount),
            Money(l.Covered), Money(l.Paid), Money(l.Remaining), Labels.Status(l.Status), Tone(l.Status))));
        CollectionSync.Apply(Receipts, account.Receipts.Select(r => new ReceiptLineVm(r.Id, r.Number, Format.Date(r.Date), Money(r.Amount), Labels.Method(r.Method))));
        CollectionSync.Apply(Sponsorships, sponsorships.Select(s => new SponsorshipRow(s.Id, s.SponsorName, s.Reason,
            Format.Date(s.EffectiveFrom), Money(s.CoveredTotal), s.IsActive ? "Active" : "Terminée", s.IsActive,
            s.Type == "Partielle (reste fixe)" ? $"Partielle · {Money(s.MonthlyAmount)}/mois à payer" : s.Type)));
    }

    public override async Task PrintAsync() => await StatementAsync();

    public async Task EditAsync()
    {
        if (student is null) return;
        var saved = await StudentForms.EditAsync(Shell, student);
        if (saved) await RefreshAsync();
    }

    public async Task StatementAsync()
    {
        if (!CanReadFinance) { Shell.Notify("Ce compte n’a pas accès aux données financières."); return; }
        if (enrollment is null)
        {
            Shell.Notify($"Cet {Shell.StudentTerms.Singular} n'a pas d'inscription : aucun relevé à produire.");
            return;
        }
        await Shell.Download($"api/inscriptions/{enrollment.Id}/releve.pdf", $"releve-{student?.Matricule ?? "apprenant"}.pdf");
    }

    private async Task ChangeStatusAsync()
    {
        if (enrollment is null) return;
        var form = new FormViewModel("Changer le statut", $"Inscription {enrollment.PromotionCode} · {enrollment.AcademicYear}", f =>
        {
            var status = f.ChoiceValue("statut")!;
            var reason = f.OptionalText("motif");
            if (status != "Actif" && reason is null)
            {
                f.Find("motif").Error = $"Le motif est obligatoire pour sortir {Shell.StudentTerms.Elided} de la promotion.";
                return Task.FromResult(false);
            }
            return SaveAsync(HttpMethod.Put, $"api/inscriptions/{enrollment.Id}/statut",
                new { status, date = f.Day("date"), reason }, "Statut mis à jour.");
        });
        form.AddChoice("statut", "Nouveau statut", Labels.Statuses, enrollment.Status, required: true);
        form.AddDay("date", "Date d'effet", DateOnly.FromDateTime(DateTime.Today));
        form.Add("motif", "Motif", hint: $"Obligatoire si {Shell.StudentTerms.Elided} quitte la promotion");
        if (await Shell.Ask(form)) await RefreshAsync();
    }

    private async Task ChangePromotionAsync()
    {
        if (enrollment is null) return;
        var promotions = await PromotionChoicesAsync(withAll: false);
        var form = new FormViewModel("Changer de promotion", $"Actuellement : {enrollment.PromotionCode}", f =>
            SaveAsync(HttpMethod.Put, $"api/inscriptions/{enrollment.Id}/promotion",
                new { promotionId = Guid.Parse(f.ChoiceValue("promotion")!), enrolledOn = f.Day("date") }, "Promotion changée."));
        form.AddChoice("promotion", "Nouvelle promotion", promotions, enrollment.PromotionId.ToString(), required: true);
        form.AddDay("date", "Date d'effet", DateOnly.FromDateTime(DateTime.Today));
        if (await Shell.Ask(form)) await RefreshAsync();
    }

    private async Task NewSponsorshipAsync()
    {
        if (enrollment is null) return;
        var promotion = (await PromotionsAsync()).FirstOrDefault(p => p.Id == enrollment.PromotionId);
        if (promotion is null || promotion.Fees.Count == 0)
        {
            Shell.Notify("Cette promotion n'a pas de frais à prendre en charge.");
            return;
        }
        var months = promotion.Fees.Where(fee =>
                fee.Kind.Equals("Mensualite", StringComparison.OrdinalIgnoreCase))
            .OrderBy(fee => fee.DueDate).ThenBy(fee => fee.Order).ToList();
        var options = new List<ChoiceItem> { new("Complete", "Complète — tous les frais et tous les mois") };
        if (months.Count > 0)
        {
            options.Add(new("PartielleResteMensuel", "Partielle — reste à payer fixe chaque mois"));
            options.Add(new("PartielleMensuelle", "Partielle — montant couvert différent par mois"));
        }

        var form = new FormViewModel("Nouvelle prise en charge",
            "Complète : tous les frais couverts. Partielle à reste fixe : saisissez une seule fois ce que l'apprenant doit payer chaque mois à partir de la date d'effet.", f =>
        {
            var type = f.ChoiceValue("type");
            if (type is not ("Complete" or "PartielleMensuelle" or "PartielleResteMensuel"))
            {
                f.Find("type").Error = "Choisissez le type de prise en charge.";
                return Task.FromResult(false);
            }
            var lines = new List<object>();
            decimal? monthlyAmount = null;
            if (type == "PartielleResteMensuel")
            {
                monthlyAmount = f.Amount("reste-mensuel");
                if (monthlyAmount <= 0m)
                {
                    f.Find("reste-mensuel").Error = "Saisissez un montant strictement positif à payer par mois.";
                    return Task.FromResult(false);
                }
            }
            if (type == "PartielleMensuelle")
            {
                var amounts = months.Select(month =>
                    (Month: month, Amount: f.Amount($"fee-{month.Id}"))).ToList();
                foreach (var (month, amount) in amounts)
                {
                    if (amount < 0 || amount > month.Amount)
                    {
                        f.Find($"fee-{month.Id}").Error =
                            $"Le montant doit être compris entre 0 et {Money(month.Amount)}.";
                        return Task.FromResult(false);
                    }
                }
                var selected = amounts.Where(x => x.Amount > 0).ToList();
                if (selected.Count == 0)
                {
                    f.Find($"fee-{months[0].Id}").Error =
                        "Indiquez le montant pris en charge pour au moins un mois.";
                    return Task.FromResult(false);
                }
                lines.AddRange(selected.Select(x => (object)new { feeItemId = x.Month.Id, amount = x.Amount }));
            }
            return SaveAsync(HttpMethod.Post, $"api/inscriptions/{enrollment.Id}/prises-en-charge",
                new { sponsorName = f.Text("sponsor"), reason = f.Text("motif"),
                    effectiveFrom = f.Day("date"), type, lines, monthlyAmount },
                "Prise en charge enregistrée.");
        });
        form.AddChoice("type", "Type de prise en charge", options, required: false);
        form.Add("sponsor", "Garant ou organisme", required: true);
        form.Add("motif", "Motif", required: true);
        form.AddDay("date", "Date d'effet", DateOnly.FromDateTime(DateTime.Today), required: true);

        // Le forfait ne présente qu'un champ de montant, même si l'année a dix ou douze mois.
        // L'ancien mode détaillé reste disponible pour les exceptions, sans réinterpréter ses montants couverts.
        form.Changed = field =>
        {
            if (field.Key != "type") return;
            var chosen = form.ChoiceValue("type");
            foreach (var extra in form.Fields.Where(f => f.Key.StartsWith("fee-", StringComparison.Ordinal)
                || f.Key is "monthly-header" or "reste-mensuel").ToList())
                form.Fields.Remove(extra);
            if (chosen == "PartielleResteMensuel")
            {
                form.Add("reste-mensuel", "Montant à payer chaque mois", FieldKind.Amount, required: true,
                    hint: "Dans la devise de l'établissement. Automatique sur les mensualités dont l'échéance est à partir de la date choisie. Les autres frais restent au tarif normal ; si une mensualité est inférieure au forfait, seul son montant réel est dû.");
                return;
            }
            if (chosen != "PartielleMensuelle") return;
            form.Add("monthly-header", "Montants par mois",
                FieldKind.Header, hint: "Remplissez seulement les mois pris en charge. Les autres restent à 0.");
            foreach (var month in months)
                form.Add($"fee-{month.Id}", $"{month.Label} — montant pris en charge",
                    FieldKind.Amount, "0", hint: $"Mensualité prévue : {Money(month.Amount)}.");
        };
        if (await Shell.Ask(form)) await RefreshAsync();
    }

    private async Task EndSelectedSponsorshipAsync()
    {
        if (enrollment is null || SelectedSponsorship is null)
        {
            Shell.Notify("Sélectionnez une prise en charge à terminer.");
            return;
        }
        var id = SelectedSponsorship.Id;
        var form = new FormViewModel("Terminer la prise en charge", SelectedSponsorship.Sponsor, f =>
            SaveAsync(HttpMethod.Post, $"api/inscriptions/{enrollment.Id}/prises-en-charge/{id}/fin", new { reason = f.Text("motif") }, "Prise en charge terminée."))
        { SubmitText = "Terminer", Danger = true };
        form.Add("motif", "Motif de fin", required: true);
        if (await Shell.Ask(form)) await RefreshAsync();
    }

    private async Task<bool> SaveAsync(HttpMethod method, string path, object body, string message)
    {
        await Shell.Api.SendAsync(method, path, body);
        Shell.Notify(message);
        return true;
    }

    private static IBrush Tone(string code) => ThemeBrush.Get(Labels.Tone(code) switch { "green" => "ToneGreen", "red" => "ToneRed", "orange" => "ToneOrange", _ => "ToneNeutral" });
}

/// <summary>Formulaires d'inscription et de modification d'un apprenant.</summary>
public static class StudentForms
{
    public static async Task CreateAsync(ShellViewModel shell)
    {
        var promotions = (await shell.Api.GetAsync<List<PromotionDto>>("api/etablissement/promotions")).Where(p => p.IsActive).ToList();
        // Pas encore de promotion : on la crée d'abord, l'apprenant doit en recevoir une à l'inscription.
        if (promotions.Count == 0)
        {
            if (!shell.Can(Perm.SettingsWrite))
            {
                await shell.Confirm("Aucune promotion", "Aucune promotion n'est ouverte. Demandez au secrétariat d'en créer une dans Paramètres, Promotions et frais.", "Fermer");
                return;
            }
            if (!await shell.Confirm("Aucune promotion", $"{shell.StudentTerms.ElidedTitle} doit être inscrit dans une promotion, et aucune n'existe encore. Créer une promotion maintenant ?", "Créer une promotion"))
                return;
            await SettingsPage.NewPromotionAsync(shell);
            promotions = (await shell.Api.GetAsync<List<PromotionDto>>("api/etablissement/promotions")).Where(p => p.IsActive).ToList();
            if (promotions.Count == 0) return;
        }
        var form = BuildEnrollmentForm(shell, promotions);
        if (await shell.Ask(form) && shell.Current is StudentsPage page) await page.RefreshAsync();
    }

    // Flutter et Avalonia partagent le même formulaire, les mêmes validations
    // et la même opération API (y compris la file d'attente hors ligne).
    internal static async Task<FormViewModel?> CreateFlutterEnrollmentAsync(ShellViewModel shell)
    {
        var promotions = (await shell.Api.GetAsync<List<PromotionDto>>("api/etablissement/promotions")).Where(p => p.IsActive).ToList();
        return promotions.Count == 0 ? null : BuildEnrollmentForm(shell, promotions);
    }

    private static FormViewModel BuildEnrollmentForm(ShellViewModel shell, IReadOnlyList<PromotionDto> promotions)
    {
        string? confirmedIdentity = null;
        var form = new FormViewModel("Nouvelle inscription", "Le code anonyme actif sera repris automatiquement dans le champ Matricule après son attribution.", async f =>
        {
            // La confirmation d'un homonyme ne vaut que pour la saisie vérifiée.
            // Changer le nom, la promotion ou les coordonnées impose une nouvelle vérification.
            var identityKey = string.Join("|", f.ChoiceValue("promotion"), f.Text("nom").ToUpperInvariant(),
                f.Text("postNom").ToUpperInvariant(), f.Text("prenom").ToUpperInvariant(),
                f.ChoiceValue("sexe"), f.Day("naissance"), f.Text("lieu"), f.Text("contact1"), f.Day("inscription"));
            List<DuplicateCandidateDto> doubles;
            try
            {
                doubles = await shell.Api.GetAsync<List<DuplicateCandidateDto>>("api/apprenants/doublons" + ScoliaClient.Query(
                    ("nom", f.Text("nom")), ("postNom", f.Text("postNom")), ("prenom", f.Text("prenom"))));
            }
            catch (OfflineException) when (!shell.Api.IsOnline)
            {
                // Le serveur revérifiera les doublons au rejeu. En attendant,
                // vérifier les dossiers effectivement répliqués sur cet appareil.
                doubles = LocalDuplicates(shell.Api.Offline, f.Text("nom"), f.Text("postNom"), f.Text("prenom"));
            }
            if (doubles.Count > 0 && confirmedIdentity != identityKey)
            {
                confirmedIdentity = identityKey;
                f.Fail($"Un dossier possède déjà cette identité : {string.Join(", ", doubles.Select(d => $"{d.FullName} ({d.Matricule})"))}. Vérifiez les informations, puis cliquez à nouveau sur Inscrire uniquement s'il s'agit d'une autre personne.");
                return false;
            }
            if (doubles.Count == 0) confirmedIdentity = null;
            try
            {
                await shell.Api.SendAsync(HttpMethod.Post, "api/apprenants", new
                {
                    identity = Identity(f, null),
                    promotionId = Guid.Parse(f.ChoiceValue("promotion")!),
                    enrolledOn = f.Day("inscription"),
                    confirmDuplicate = doubles.Count > 0 && confirmedIdentity == identityKey,
                });
                f.Message = $"{shell.StudentTerms.SingularTitle} inscrit.";
                shell.Notify(f.Message);
            }
            catch (OfflineQueuedException)
            {
                f.Message = "Inscription enregistrée sur cet appareil. Confirmation automatique au retour du serveur ; le code anonyme sera ensuite repris dans le champ Matricule.";
                shell.Notify(f.Message);
            }
            return true;
        })
        { SubmitText = "Inscrire" };

        // La promotion d'abord, comme dans la version 79 : elle donne le début du matricule.
        form.AddChoice("promotion", "Promotion", promotions.Select(Choices.Promotion).ToList(), null, required: true);
        // Pour une nouvelle inscription, ne pas affecter implicitement la première promotion :
        // l'utilisateur choisit le niveau scolaire. S'il n'en existe qu'une, il n'y a rien à choisir.
        if (promotions.Count > 1) form.Find("promotion").Choice = null;
        AddIdentityFields(shell, form, null);
        form.AddDay("inscription", "Date d'inscription", DateOnly.FromDateTime(DateTime.Today));

        return form;
    }

    private static List<DuplicateCandidateDto> LocalDuplicates(OfflineStore? store,
        string last, string middle, string first)
    {
        if (store is null) return [];
        var result = new Dictionary<Guid, DuplicateCandidateDto>();
        for (var pageNumber = 1; pageNumber <= 20; pageNumber++)
        {
            var page = OfflineStudentSearch.Search(store, last, null, null, pageNumber);
            if (page is null) break;
            foreach (var student in page.Page.Items)
            {
                if (!string.Equals(last, student.LastName, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(middle, student.MiddleName, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(first, student.FirstName, StringComparison.OrdinalIgnoreCase)) continue;
                result[student.Id] = new DuplicateCandidateDto(student.Id, student.Matricule,
                    Format.FullName(student.LastName, student.MiddleName, student.FirstName), student.PromotionCode);
            }
            if (page.Page.Items.Count < page.Page.PageSize) break;
        }
        return result.Values.ToList();
    }

    public static async Task<bool> EditAsync(ShellViewModel shell, StudentDto s)
    {
        var form = new FormViewModel($"Modifier {shell.StudentTerms.Elided}", Format.CodeLabel(s.Matricule) ?? Format.FullName(s.LastName, s.MiddleName, s.FirstName), async f =>
        {
            try
            {
                await shell.Api.SendAsync(HttpMethod.Put, $"api/apprenants/{s.Id}", Identity(f, s));
                shell.Notify("Dossier enregistré.");
            }
            catch (OfflineQueuedException)
            {
                shell.Notify("Dossier modifié localement ; l'envoi au serveur se fera automatiquement.");
            }
            return true;
        });
        AddIdentityFields(shell, form, s);
        // Un seul poste modifie un dossier à la fois : les autres voient qui le fait.
        return await shell.Sync.WithLockAsync($"dossier:{s.Id}", $"Modification du dossier {s.Matricule}", () => shell.Ask(form));
    }

    /// <summary>
    /// Renomme le dossier : nom, post-nom et prénom seulement. Le matricule, les paiements, les notes et
    /// l'historique restent attachés au dossier ; un homonyme demande une seconde confirmation.
    /// </summary>
    public static async Task<bool> RenameAsync(ShellViewModel shell, Guid id)
    {
        var s = await shell.Api.GetAsync<StudentDto>($"api/apprenants/{id}");
        var before = Format.FullName(s.LastName, s.MiddleName, s.FirstName);
        string? confirmedIdentity = null;
        var form = new FormViewModel($"Renommer {shell.StudentTerms.Elided}", $"{before} · matricule {s.Matricule}", async f =>
        {
            var (last, middle, first) = (f.Text("nom"), f.Text("postNom"), f.Text("prenom"));
            var after = Format.FullName(last, middle, first);
            if (string.Equals(after, before, StringComparison.Ordinal))
            {
                shell.Notify("Le nom n'a pas changé.");
                return true;
            }
            var doubles = await shell.Api.GetAsync<List<DuplicateCandidateDto>>("api/apprenants/doublons" + ScoliaClient.Query(
                ("nom", last), ("postNom", middle), ("prenom", first), ("exclure", id)));
            var identityKey = string.Join("|", last.ToUpperInvariant(), middle.ToUpperInvariant(), first.ToUpperInvariant());
            if (doubles.Count > 0 && confirmedIdentity != identityKey)
            {
                confirmedIdentity = identityKey;
                f.Fail($"Un autre dossier possède déjà ce nom : {string.Join(", ", doubles.Select(d => $"{d.FullName} ({d.Matricule})"))}. Vérifiez l'identité et cliquez à nouveau sur Renommer uniquement s'il s'agit d'une autre personne.");
                return false;
            }
            if (doubles.Count == 0) confirmedIdentity = null;
            await shell.Api.SendAsync(HttpMethod.Put, $"api/apprenants/{id}", new
            {
                lastName = last, middleName = middle, firstName = first,
                gender = s.Gender, birthDate = s.BirthDate, birthPlace = s.BirthPlace, nationality = s.Nationality, address = s.Address,
                phone = s.Phone, email = s.Email, guardianName = s.GuardianName, guardianRelation = s.GuardianRelation,
                guardianPhone = s.GuardianPhone, guardianPhone2 = s.GuardianPhone2, notes = s.Notes, version = s.Version,
                permanentNumber = s.PermanentNumber,
            });
            shell.Notify($"Dossier renommé : {after}.", SoundKind.Success);
            return true;
        })
        {
            SubmitText = "Renommer",
            Message = "Le matricule, les reçus, les notes et l'historique restent sur le dossier.",
        };
        form.Add("nom", "Nom", value: s.LastName, required: true);
        form.Add("postNom", "Post-nom", value: s.MiddleName, required: true);
        form.Add("prenom", "Prénom", value: s.FirstName, required: true);
        return await shell.Sync.WithLockAsync($"dossier:{s.Id}", $"Modification du dossier {s.Matricule}", () => shell.Ask(form));
    }

    /// <summary>
    /// Supprime le dossier, même s'il a déjà payé : inscriptions, reçus, notes, présences, discipline et prises
    /// en charge partent avec lui. Le mot de passe du compte connecté confirme ; le serveur fait une sauvegarde
    /// juste avant, d'où le dossier se récupère, et garde la trace au journal.
    /// </summary>
    public static async Task<bool> DeleteAsync(ShellViewModel shell, Guid id)
    {
        var s = await shell.Api.GetAsync<StudentDto>($"api/apprenants/{id}");
        var name = Format.FullName(s.LastName, s.MiddleName, s.FirstName);
        var current = s.Enrollments.FirstOrDefault(e => e.Status == "Actif") ?? (s.Enrollments.Count > 0 ? s.Enrollments[0] : null);
        var paid = string.Empty;
        if (current is not null && shell.Can(Perm.PaymentsRead))
        {
            var account = await shell.Api.GetAsync<AccountDto>($"api/inscriptions/{current.Id}/compte");
            var valid = account.Receipts.Where(r => r.Status == "Valide").ToList();
            if (valid.Count > 0)
                paid = $" Il a déjà payé {Format.Money(valid.Sum(r => r.Amount), shell.Session?.CurrencySymbol ?? string.Empty)} en {Format.Count(valid.Count, "reçu", "reçus")} cette année : ces reçus seront effacés aussi, et la caisse ne les comptera plus.";
        }
        var form = new FormViewModel("Supprimer le dossier", $"{name} · matricule {s.Matricule}", async f =>
        {
            await shell.Api.SendAsync<ErasureSummaryDto>(HttpMethod.Post, "api/effacement/apprenants",
                new { scope = ErasureScope.Selection, studentIds = new[] { id }, password = f.Text("motDePasse") });
            shell.Notify($"Dossier de {name} supprimé. Une sauvegarde a été faite juste avant.", SoundKind.Success);
            return true;
        })
        {
            SubmitText = "Supprimer le dossier",
            Danger = true,
            Message = $"Le dossier, ses inscriptions, ses notes, ses présences et sa discipline seront effacés.{paid} Une sauvegarde est faite juste avant : le dossier se récupère depuis Sauvegardes.",
        };
        form.Add("motDePasse", "Votre mot de passe", FieldKind.Secret, required: true, hint: "Celui du compte connecté, pour confirmer");
        return await shell.Sync.WithLockAsync($"dossier:{s.Id}", $"Suppression du dossier {s.Matricule}", () => shell.Ask(form));
    }

    /// <summary>
    /// Champs de la fiche : identité, naissance, parent, son contact et l'adresse. Un seul numéro est saisi,
    /// celui du parent : c'est lui que visent les relances WhatsApp et SMS.
    /// </summary>
    private static void AddIdentityFields(ShellViewModel shell, FormViewModel form, StudentDto? s)
    {
        form.AddHeader($"Identité de {shell.StudentTerms.Elided}", "Renseignez les noms tels qu'ils apparaissent sur le dossier scolaire.");
        form.Add("nom", "Nom", value: s?.LastName, required: true);
        form.Add("postNom", "Post-nom", value: s?.MiddleName, required: true);
        form.Add("prenom", "Prénom", value: s?.FirstName, required: true);
        form.AddChoice("sexe", "Sexe", Labels.Genders, s?.Gender, required: true);
        if (s is null) form.Find("sexe").Choice = null;
        form.AddDay("naissance", "Date de naissance", s?.BirthDate, required: true);
        form.Add("lieu", "Lieu de naissance", value: s?.BirthPlace, required: true);
        if (InstitutionProfiles.UsesSchoolCycles(shell.Session?.InstitutionType))
            form.Add("perm", "N° permanent (EPST)", value: s?.PermanentNumber,
                hint: "Facultatif : imprimé sur le bulletin officiel et les listes d'examens");
        form.AddHeader("Contact et adresse", "Le contact du parent servira aux communications et aux rappels de paiement.");
        form.Add("tuteur", "Parent ou tuteur", value: s?.GuardianName);
        form.Add("adresse", "Adresse", value: s?.Address, hint: "Quartier, avenue et numéro");
        form.Add("contact1", "Contact parent (relances WhatsApp)", FieldKind.Phone, value: s?.GuardianPhone, required: true,
            hint: "10 chiffres, ex. 0812345678");
    }

    /// <summary>Les données d'un ancien dossier qui ne sont plus saisies, nationalité, téléphones, e-mail, lien et observations, sont gardées telles quelles.</summary>
    private static object Identity(FormViewModel f, StudentDto? s) => new
    {
        lastName = f.Text("nom"),
        middleName = f.Text("postNom"),
        firstName = f.Text("prenom"),
        gender = f.ChoiceValue("sexe") ?? "M",
        birthDate = f.Day("naissance"),
        birthPlace = f.OptionalText("lieu"),
        nationality = s?.Nationality,
        address = f.OptionalText("adresse"),
        phone = s?.Phone,
        email = s?.Email,
        guardianName = f.OptionalText("tuteur"),
        guardianRelation = s?.GuardianRelation,
        guardianPhone = f.OptionalText("contact1"),
        guardianPhone2 = s?.GuardianPhone2,
        notes = s?.Notes,
        version = s?.Version,
        permanentNumber = f.Has("perm") ? f.OptionalText("perm") : s?.PermanentNumber,
    };
}
