using System.Collections.ObjectModel;
using System.Globalization;
using System.Net.Http;
using Avalonia.Media;
using Material.Icons;
using Scolia.Bureau.Api;
using Scolia.Bureau.Infrastructure;
using Scolia.Bureau.Ribbon;
using Scolia.Domain.School;

namespace Scolia.Bureau.ViewModels;

/// <summary>Membre du personnel, mis en forme pour la liste.</summary>
public sealed record StaffRowVm(Guid Id, string Number, string Name, string Function, string Phone, string Hired, string Salary, string Status, IBrush StatusBrush, StaffDto Source);

/// <summary>Bulletin de paie d'un membre pour une période.</summary>
public sealed record PayrollRowVm(Guid Id, string Number, string Name, string Function, string Base, string Allowances, string Deductions, string Advances, string Net, string Status, IBrush StatusBrush, string PaidOn, PayrollDto Source);

/// <summary>Personnel et paie : dossiers des membres, bulletins mensuels et paiement des salaires.</summary>
public sealed class StaffPage : PageViewModel
{
    private string period = DateTime.Today.ToString("yyyy-MM");
    private ChoiceItem? periodChoice;
    private bool showPayroll;
    private StaffRowVm? selectedStaff;
    private PayrollRowVm? selectedPayroll;
    private string subtitle = string.Empty;

    public StaffPage(ShellViewModel shell) : base(shell)
    {
        showPayroll = CanManagePayroll && !CanManageStaff;
        if (CanManageStaff)
        {
            Action("Nouveau membre", MaterialIconKind.AccountPlus, () => NewMemberAsync(Shell), primary: true);
            Action("Modifier le membre", MaterialIconKind.AccountEdit, EditMemberAsync, open: true);
        }
        if (CanManagePayroll)
        {
            Action("Préparer la paie", MaterialIconKind.CalendarPlus, PreparePayrollAsync, primary: !CanManageStaff);
            Action("Modifier le bulletin", MaterialIconKind.Pencil, EditPayslipAsync, row: true);
            Action("Payer le salaire", MaterialIconKind.CashCheck, PayAsync, row: true);
            if (!CanManageStaff) Action("Salaire de base", MaterialIconKind.CashEdit, ChangeSalaryAsync, row: true);
        }
        if(CanManagePayroll && Shell.Session?.InstitutionType is InstitutionProfiles.ItmIm or InstitutionProfiles.ItmIem)
        {
            Action("Contrats enseignants",MaterialIconKind.FileDocumentOutline,()=>Shell.Open(()=>new LeadershipReviewPage(Shell,"contrats")));
            Action("Brouillons de rémunération",MaterialIconKind.FileDocumentOutline,()=>Shell.Open(()=>new LeadershipReviewPage(Shell,"remunerations")));
        }
        Action("Pointage et bilan", MaterialIconKind.ClockCheck, () => Shell.Open(() => new StaffAttendancePage(Shell)));
        periodChoice = Periods.FirstOrDefault(p => p.Value == period);
        ActionRefresh();
    }

    public override string Title => CanManagePayroll ? "Personnel et paie" : "Personnel";
    public bool CanManageStaff => Shell.Can(Perm.StaffManage);
    public bool CanManagePayroll => Shell.Can(Perm.PayrollManage);
    public string StaffEmptyHint => CanManageStaff ? "Ajoutez le premier avec « Nouveau membre »." : "Le secrétariat crée les fiches du personnel avant la préparation de la paie.";
    public override string Subtitle => subtitle;
    public override MaterialIconKind Glyph => MaterialIconKind.BriefcaseOutline;

    public ObservableCollection<StaffRowVm> Staff { get; } = [];
    public ObservableCollection<PayrollRowVm> Payroll { get; } = [];

    /// <summary>Vrai pour afficher la paie, faux pour les dossiers du personnel.</summary>
    public bool ShowPayroll
    {
        get => showPayroll;
        set
        {
            if (value && !CanManagePayroll) return;
            if (!Set(ref showPayroll, value)) return;
            RaiseEmptyStates();
            _ = Shell.Run(RefreshAsync);
        }
    }

    /// <summary>Mois de paie au format aaaa-mm.</summary>
    public string Period
    {
        get => period;
        set
        {
            if (!Set(ref period, value.Trim())) return;
            periodChoice = Periods.FirstOrDefault(p => p.Value == period);
            Raise(nameof(PeriodChoice));
            if (ShowPayroll) _ = Shell.Run(RefreshAsync);
        }
    }

    /// <summary>Mois de paie choisi dans la liste : les douze derniers mois et le mois suivant.</summary>
    public IReadOnlyList<ChoiceItem> Periods { get; } = PayrollMonths();

    public ChoiceItem? PeriodChoice
    {
        get => periodChoice;
        set { if (value is not null) Period = value.Value; }
    }

    public bool StaffEmpty => !ShowPayroll && Staff.Count == 0;
    public bool PayrollEmpty => ShowPayroll && Payroll.Count == 0;

    private void RaiseEmptyStates()
    {
        Raise(nameof(StaffEmpty));
        Raise(nameof(PayrollEmpty));
    }

    private static IReadOnlyList<ChoiceItem> PayrollMonths()
    {
        var first = DateOnly.FromDateTime(DateTime.Today).AddMonths(-11);
        var list = new List<ChoiceItem>();
        for (var i = 0; i < 13; i++)
        {
            var month = first.AddMonths(i);
            list.Add(new ChoiceItem(month.ToString("yyyy-MM", CultureInfo.InvariantCulture), MonthLabel(month.ToString("yyyy-MM", CultureInfo.InvariantCulture))));
        }
        return list;
    }

    /// <summary>« 2026-10 » devient « octobre 2026 ».</summary>
    public static string MonthLabel(string key)
    {
        var date = DateOnly.ParseExact(key + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture);
        var name = CultureInfo.GetCultureInfo("fr-FR").DateTimeFormat.GetMonthName(date.Month);
        return $"{char.ToUpperInvariant(name[0])}{name[1..]} {date.Year}";
    }

    public StaffRowVm? SelectedStaff { get => selectedStaff; set => Set(ref selectedStaff, value); }
    public PayrollRowVm? SelectedPayroll { get => selectedPayroll; set => Set(ref selectedPayroll, value); }

    public override async Task LoadAsync()
    {
        if (ShowPayroll)
        {
            if (!TryPeriod(out var key))
            {
                Shell.Notify("Le mois doit être écrit ainsi : 2026-10.");
                return;
            }
            var rows = await Shell.Api.GetAsync<List<PayrollDto>>($"api/personnel/paie/{key}");
            Payroll.Clear();
            foreach (var p in rows)
                Payroll.Add(new PayrollRowVm(p.Id, p.Number, p.FullName, p.Function, Money(p.BaseSalary), Money(p.Allowances), Money(p.Deductions),
                    Money(p.Advances), Money(p.Net), Labels.Status(p.Status), ThemeBrush.Get(p.Status == "Paye" ? "ToneGreen" : "ToneOrange"),
                    p.PaidOn is { } d ? Format.Date(d) : "—", p));
            var month = MonthLabel(key).ToLowerInvariant();
            // « Paie d'avril », « Paie d'août », « Paie d'octobre », mais « Paie de novembre ».
            var of = month.Length > 0 && "aeiouyéèâàô".Contains(month[0]) ? "d'" : "de ";
            subtitle = $"Paie {of}{month} · {Format.Count(rows.Count, "bulletin", "bulletins")} · net {Money(rows.Sum(r => r.Net))}";
        }
        else
        {
            var rows = await Shell.Api.GetAsync<List<StaffDto>>("api/personnel");
            Staff.Clear();
            foreach (var s in rows)
                Staff.Add(new StaffRowVm(s.Id, s.Number, Format.FullName(s.LastName, s.MiddleName, s.FirstName), s.Function, s.Phone ?? "—",
                    Format.Date(s.HireDate), CanManagePayroll ? Money(s.BaseSalary) : string.Empty, s.IsActive ? "Actif" : "Inactif", ThemeBrush.Get(s.IsActive ? "ToneGreen" : "ToneNeutral"), s));
            subtitle = $"{Format.Count(rows.Count(r => r.IsActive), "membre actif", "membres actifs")} sur {rows.Count}";
        }
        RaiseEmptyStates();
        Raise(nameof(Subtitle));
    }

    internal async Task LoadForFlutterAsync(bool payroll, string? month)
    {
        var requested = string.IsNullOrEmpty(month) ? period : month;
        periodChoice = Periods.FirstOrDefault(p => p.Value == requested)
            ?? throw new ArgumentException("Mois de paie invalide.");
        period = requested;
        showPayroll = payroll;
        await LoadAsync();
    }

    private bool TryPeriod(out string key)
    {
        key = Period;
        return DateOnly.TryParseExact(Period + "-01", "yyyy-MM-dd", out _);
    }

    /// <summary>Formulaire d'un nouveau membre du personnel.</summary>
    public static async Task NewMemberAsync(ShellViewModel shell)
    {
        var form = new FormViewModel("Nouveau membre", "Le numéro de dossier est attribué automatiquement.", async f =>
        {
            await shell.Api.SendAsync(HttpMethod.Post, "api/personnel", StaffBody(f, shell.Can(Perm.PayrollManage)));
            shell.Notify("Membre ajouté au personnel.");
            return true;
        });
        AddStaffFields(form, null, shell.Can(Perm.PayrollManage));
        if (await shell.Ask(form) && shell.Current is StaffPage page) await page.RefreshAsync();
    }

    private async Task EditMemberAsync()
    {
        if (SelectedStaff is null)
        {
            Shell.Notify("Sélectionnez un membre du personnel.");
            return;
        }
        var s = SelectedStaff.Source;
        var form = new FormViewModel("Modifier le membre", $"Dossier {s.Number}", async f =>
        {
            await Shell.Api.SendAsync(HttpMethod.Put, $"api/personnel/{s.Id}", StaffBody(f, CanManagePayroll));
            Shell.Notify("Dossier enregistré.");
            return true;
        });
        AddStaffFields(form, s, CanManagePayroll);
        if (await Shell.Ask(form)) await RefreshAsync();
    }

    private async Task PreparePayrollAsync()
    {
        if (!TryPeriod(out var key))
        {
            Shell.Notify("Le mois doit être écrit ainsi : 2026-10.");
            return;
        }
        var result = await Shell.Api.SendAsync<Dictionary<string, int>>(HttpMethod.Post, $"api/personnel/paie/{key}/preparation");
        Shell.Notify($"{result.GetValueOrDefault("crees")} bulletin(s) préparé(s) pour {key}.");
        await RefreshAsync();
    }

    private async Task EditPayslipAsync()
    {
        if (SelectedPayroll is null)
        {
            Shell.Notify("Sélectionnez un bulletin.");
            return;
        }
        var p = SelectedPayroll.Source;
        if (p.Status == "Paye")
        {
            Shell.Notify("Un bulletin payé ne se modifie plus.");
            return;
        }
        var form = new FormViewModel("Modifier le bulletin", $"{p.FullName} · salaire de base {Money(p.BaseSalary)}", async f =>
        {
            await Shell.Api.SendAsync(HttpMethod.Put, $"api/personnel/paie/bulletins/{p.Id}", new
            {
                allowances = f.Amount("primes"),
                deductions = f.Amount("retenues"),
                advances = f.Amount("avances"),
                note = f.OptionalText("note"),
            });
            Shell.Notify("Bulletin mis à jour.");
            return true;
        });
        form.Add("primes", "Primes et indemnités", FieldKind.Amount, p.Allowances.ToString("0.##", CultureInfo.InvariantCulture));
        form.Add("retenues", "Retenues", FieldKind.Amount, p.Deductions.ToString("0.##", CultureInfo.InvariantCulture));
        form.Add("avances", "Avances déjà versées", FieldKind.Amount, p.Advances.ToString("0.##", CultureInfo.InvariantCulture));
        form.Add("note", "Observation", FieldKind.Multiline, p.Note);
        if (await Shell.Ask(form)) await RefreshAsync();
    }

    private async Task PayAsync()
    {
        if (SelectedPayroll is null)
        {
            Shell.Notify("Sélectionnez un bulletin à payer.");
            return;
        }
        var p = SelectedPayroll.Source;
        if (p.Status == "Paye")
        {
            Shell.Notify("Ce salaire est déjà payé.");
            return;
        }
        var form = new FormViewModel("Payer le salaire", $"{p.FullName} · net à payer {Money(p.Net)}", async f =>
        {
            await Shell.Api.SendAsync(HttpMethod.Post, $"api/personnel/paie/bulletins/{p.Id}/paiement" + ScoliaClient.Query(("mode", f.ChoiceValue("mode"))));
            Shell.Notify($"Salaire de {p.FullName} payé.");
            return true;
        })
        { SubmitText = "Payer" };
        form.AddChoice("mode", "Mode de paiement", Labels.PayrollModes, "Especes", required: true);
        if (await Shell.Ask(form)) await RefreshAsync();
    }

    private async Task ChangeSalaryAsync()
    {
        var id = ShowPayroll ? SelectedPayroll?.Source.StaffMemberId : SelectedStaff?.Id;
        if (id is null) { Shell.Notify("Choisissez un membre ou un bulletin de paie."); return; }
        var member = (await Shell.Api.GetAsync<List<StaffDto>>("api/personnel")).FirstOrDefault(s => s.Id == id)
            ?? throw new InvalidOperationException("Le membre n'est plus disponible. Actualisez la liste.");
        var form = new FormViewModel("Salaire de base", $"{Format.FullName(member.LastName, member.MiddleName, member.FirstName)} · Les bulletins déjà préparés sont conservés.", async f =>
        {
            await Shell.Api.SendAsync(HttpMethod.Put, $"api/personnel/{member.Id}/salaire", new { baseSalary = f.Amount("salaire") });
            return true;
        });
        form.Add("salaire", "Salaire de base", FieldKind.Amount, member.BaseSalary.ToString("0.##", CultureInfo.InvariantCulture), required: true);
        if (await Shell.Ask(form)) await RefreshAsync();
    }

    private static void AddStaffFields(FormViewModel form, StaffDto? s, bool managesPayroll)
    {
        form.Add("nom", "Nom", value: s?.LastName, required: true);
        form.Add("postNom", "Post-nom", value: s?.MiddleName);
        form.Add("prenom", "Prénom", value: s?.FirstName, required: true);
        form.AddChoice("sexe", "Sexe", Labels.Genders, s?.Gender ?? "M", required: true);
        form.Add("fonction", "Fonction", value: s?.Function, required: true);
        form.Add("telephone", "Téléphone", FieldKind.Phone, value: s?.Phone, hint: "10 chiffres, ex. 0812345678");
        form.Add("email", "E-mail", value: s?.Email);
        form.AddDay("embauche", "Date d'embauche", s?.HireDate ?? DateOnly.FromDateTime(DateTime.Today), required: true);
        form.AddDay("sortie", "Fin d'activité (facultatif)", s?.ExitDate);
        if (managesPayroll)
            form.Add("salaire", "Salaire de base", FieldKind.Amount, s is null ? string.Empty : s.BaseSalary.ToString("0.##", CultureInfo.InvariantCulture), required: true);
        form.AddFlag("actif", "Membre actif", s?.IsActive ?? true);
    }

    private static object StaffBody(FormViewModel f, bool managesPayroll) => new
    {
        lastName = f.Text("nom"),
        middleName = f.Text("postNom"),
        firstName = f.Text("prenom"),
        gender = f.ChoiceValue("sexe") ?? "M",
        function = f.Text("fonction"),
        phone = f.OptionalText("telephone"),
        email = f.OptionalText("email"),
        hireDate = f.Day("embauche"),
        exitDate = f.Day("sortie"),
        baseSalary = managesPayroll ? f.Amount("salaire") : 0,
        isActive = f.Flag("actif"),
    };
}

/// <summary>Année scolaire dans la liste des paramètres.</summary>
public sealed record YearRowVm(Guid Id, string Label, string Period, string Status, bool IsCurrent, string Months,
    IBrush StatusBrush, string Deadline, AcademicYearDto Source);

/// <summary>Section d'enseignement dans la liste des paramètres.</summary>
public sealed record SectionRowVm(Guid Id, string Code, string Name, string Active, SectionDto Source, string Promotions = "", string Students = "")
{
    public string StatusLabel => Source.IsActive ? "Active" : "Inactive";
    public IBrush StatusBrush => ThemeBrush.Get(Source.IsActive ? "ToneGreen" : "ToneOrange");
}

/// <summary>Catégorie de frais du catalogue : nom, montant, échéance proposée et promotions qui l'appliquent.</summary>
public sealed record FeeCategoryRowVm(Guid Id, string Name, string Amount, string DueDate, string Promotions, string Active, FeeCategoryDto Source);

/// <summary>Promotion dans la liste des paramètres, avec ses frais.</summary>
public sealed record PromotionRowVm(Guid Id, string Code, string Name, string Section, string Level, string Students, string Monthly, string Annual, string Active, PromotionDto Source, string FeeLabel = "Mensualité");

/// <summary>Paramètres de l'établissement : identité, années scolaires, sections et promotions.</summary>
/// <summary>Pastille d'une couleur d'accent : un clic l'applique, une coche marque la couleur choisie.</summary>
public sealed class AccentSwatchVm(string key, string label, IBrush brush, RelayCommand choose, Func<bool> isSelected) : Observable
{
    public string Key { get; } = key;
    public string Label { get; } = label;
    public IBrush Brush { get; } = brush;
    public RelayCommand Choose { get; } = choose;
    public bool IsSelected => isSelected();
    public void Refresh() => Raise(nameof(IsSelected));
}

public class SettingsPage : PageViewModel
{
    private BackstageItemVm? section;
    private YearRowVm? selectedYear;
    private SectionRowVm? selectedSection;
    private PromotionRowVm? selectedPromotion;
    private FeeCategoryRowVm? selectedCategory;
    private string subtitle = string.Empty;
    private FormViewModel? schoolForm;
    private bool mobileDetailsShown;

    /// <summary>Android : une première liste de rubriques, puis une page de réglages.</summary>
    public bool MobileCategoriesVisible => Phone && !mobileDetailsShown;
    public bool SettingsDetailVisible => !Phone || mobileDetailsShown;
    public RelayCommand<BackstageItemVm> OpenMobileSection { get; }
    public RelayCommand BackToMobileSections { get; }
    /// <summary>Actions directes, accessibles sans le menu « … » sur Android.</summary>
    public AsyncCommand ConfigureBackupSchedule { get; }
    public AsyncCommand OpenAttendanceAdministration { get; }
    public NativeAttendanceViewModel AttendanceConfiguration { get; }
    private bool attendanceOpened;
    public AsyncCommand BrowseBackups { get; }
    public AsyncCommand CreateSection { get; }
    public RelayCommand<SectionRowVm> EditSectionOnPhone { get; }
    public AsyncCommand CreatePromotion { get; }
    public RelayCommand<PromotionRowVm> EditPromotionOnPhone { get; }

    /// <summary>Le bouton retour système Android revient d'abord aux familles de réglages.</summary>
    public bool TryBackToMobileSections()
    {
        if (!Phone || !mobileDetailsShown) return false;
        if (IsAttendanceAdministration) AttendanceConfiguration.Cancel();
        mobileDetailsShown = false;
        subtitle = string.Empty;
        Raise(nameof(Subtitle));
        RefreshMobileSectionVisibility();
        return true;
    }

    private void RefreshMobileSectionVisibility()
    {
        Raise(nameof(MobileCategoriesVisible));
        Raise(nameof(SettingsDetailVisible));
    }

    private readonly bool schoolOnly;
    private readonly bool deviceOnly;
    // Même classe ne veut pas dire même destination : Configuration concerne
    // uniquement cet appareil, Configuration de l'établissement l'école.
    // Sur téléphone leur entrée principale montre les rubriques, pas le détail
    // laissé ouvert par un raccourci (GPS, promotion, calendrier, thème).
    internal bool MatchesMenuRoot(Type pageType) =>
        (pageType == typeof(SettingsPage) ? deviceOnly : pageType == typeof(SchoolSettingsPage) && schoolOnly)
        && (!Phone || MobileCategoriesVisible);

    public SettingsPage(ShellViewModel shell, string? open = null, bool schoolOnly = false, bool deviceOnly = false) : base(shell)
    {
        // Rubriques avec leur icône, comme la liste des Réglages de macOS : l'établissement pour le secrétariat,
        // puis les réglages de ce poste, ouverts à tous les comptes.
        this.schoolOnly = schoolOnly;
        this.deviceOnly = deviceOnly;
        SchoolSections = !deviceOnly && Shell.Can(Perm.SettingsWrite)
            ?
            [
                new BackstageItemVm("etablissement", "Établissement", MaterialIconKind.OfficeBuilding, "ToneNeutral"),
                new BackstageItemVm("annees", "Années scolaires", MaterialIconKind.Calendar, "ToneRed"),
                new BackstageItemVm("sections", "Sections", MaterialIconKind.ViewGrid, "ToneIndigo"),
                new BackstageItemVm("promotions", "Promotions et frais", MaterialIconKind.School, "ToneBlue"),
                new BackstageItemVm("frais", "Catégories de frais", MaterialIconKind.TagMultipleOutline, "ToneGreen"),
            ]
            : [];
        if (!deviceOnly && Shell.CanAdministerAttendance)
            SchoolSections = [.. SchoolSections, new BackstageItemVm("presences", "Localisation et présences", MaterialIconKind.ClockCheckOutline, "ToneTeal")];
        if(!deviceOnly&&Shell.Can(Scolia.Domain.Security.Permissions.TimetableGridManage))
            Action("Grille des horaires",MaterialIconKind.CalendarRange,()=>Shell.Open(()=>new LeadershipGridPage(Shell)));
        OpenAttendanceAdministration = new AsyncCommand(Shell.OpenAttendanceAdministrationAsync);
        AttendanceConfiguration = new NativeAttendanceViewModel(Shell, administration: true, () =>
            ReferenceEquals(Shell.Current, this) && IsAttendanceAdministration && SettingsDetailVisible);
        if (!deviceOnly && Shell.IsServerComputer && Shell.Can(Perm.SettingsWrite))
            SchoolSections = [.. SchoolSections,
                new BackstageItemVm("licence", "Licence SCOLIA Pro",
                    MaterialIconKind.ShieldLockOutline, "ToneBlue")];
        if (!deviceOnly && Shell.Can(Perm.SettingsWrite) && Shell.Can(Perm.BackupManage))
            SchoolSections = [.. SchoolSections, new BackstageItemVm("sauvegardes", "Sauvegardes", MaterialIconKind.DatabaseExport, "ToneGreen")];
        ConfigureBackupSchedule = new AsyncCommand(() => Shell.Run(() => DataPage.ConfigureBackupsAsync(Shell)));
        BrowseBackups = new AsyncCommand(() => Shell.Open(() => new DataPage(Shell)));
        PosteSections =
        [
            new BackstageItemVm("apparence", "Thème et couleurs", MaterialIconKind.Palette, "TonePurple"),
            new BackstageItemVm("texte", "Texte et polices", MaterialIconKind.FormatFont, "ToneBlue"),
            new BackstageItemVm("fenetres", "Fenêtres et affichage", MaterialIconKind.WindowMaximize, "ToneTeal"),
            new BackstageItemVm("animations", "Animations et fluidité", MaterialIconKind.AnimationPlay, "ToneOrange"),
            new BackstageItemVm("sons", "Sons", MaterialIconKind.VolumeHigh, "TonePink"),
        ];
        // Sur Windows, la sécurité et les informations du logiciel appartiennent
        // explicitement aux Paramètres (pas au menu Compte).
        if (!Preferences.MobileLayout)
            PosteSections =
            [
                .. PosteSections,
                new BackstageItemVm("securite", "Sécurité du compte", MaterialIconKind.ShieldLockOutline, "ToneOrange"),
                new BackstageItemVm("apropos", "À propos et mises à jour", MaterialIconKind.InformationOutline, "ToneIndigo"),
            ];
        else
        {
            PosteSections = [.. PosteSections.Where(s => s.Value != "fenetres")];
            // Conserver le parcours historique Android (mot de passe et biométrie).
            if (open == "securite")
            {
                open = null;
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    Shell.OpenBackstage();
                    Shell.Backstage.Section = Shell.Backstage.Items.First(i => i.Value == "mot-de-passe");
                });
            }
        }
        if (schoolOnly && HasSchoolSections) PosteSections = [];
        var all = SchoolSections.Concat(PosteSections).ToList();
        section = all.FirstOrDefault(s => s.Value == open) ?? all[0];
        // Ouverture ciblée depuis une autre fonctionnalité : afficher directement la rubrique.
        mobileDetailsShown = open is not null || !Phone;
        OpenMobileSection = new RelayCommand<BackstageItemVm>(item =>
        {
            if (item is null) return;
            mobileDetailsShown = true;
            if (ReferenceEquals(Section, item))
                _ = Shell.Run(RefreshAsync);
            else
                Section = item;
            RefreshMobileSectionVisibility();
        });
        BackToMobileSections = new RelayCommand(() => TryBackToMobileSections());
        CreateSection = new AsyncCommand(() => Shell.Run(NewSectionAsync));
        EditSectionOnPhone = new RelayCommand<SectionRowVm>(row =>
        {
            if (row is null) return;
            SelectedSection = row;
            _ = Shell.Run(() => EditSectionAsync(row.Source));
        });
        CreatePromotion = new AsyncCommand(() => Shell.Run(() => NewPromotionAsync(Shell)));
        EditPromotionOnPhone = new RelayCommand<PromotionRowVm>(row =>
        {
            if (row is null) return;
            SelectedPromotion = row;
            _ = Shell.Run(() => PromotionFormAsync(Shell, row.Source));
        });
        OpenAccountSecurity = new RelayCommand(() =>
        {
            if (!Preferences.MobileLayout)
                Section = PosteSections.First(item => item.Value == "securite");
            else
            {
                Shell.OpenBackstage();
                Shell.Backstage.Section = Shell.Backstage.Items.First(item => item.Value == "mot-de-passe");
            }
        });
        AboutModel = new AboutViewModel(shell);
        if (section?.Value == "securite" && !Preferences.MobileLayout) ActivateSecurity();
        Swatches = Preferences.AccentSwatches.Select(a => new AccentSwatchVm(a.Key, a.Label, new SolidColorBrush(a.Color),
            new RelayCommand(() => { Prefs.Accent = a.Key; RaiseSwatches(); }), () => Prefs.Accent == a.Key)).ToList();
        ResetPrefs = new RelayCommand(() => { Prefs.Reset(); RaisePrefs(); Shell.Notify("Réglages de ce poste rétablis."); });
        TestSound = new RelayCommand<string>(kind => Sounds.Play(Prefs, Enum.TryParse<SoundKind>(kind, out var k) ? k : SoundKind.Notification, force: true));
        RebuildActions();
    }

    // ---------- Réglages de ce poste : chaque changement s'applique tout de suite et reste enregistré ----------
    public Preferences Prefs => Shell.Prefs;
    public IReadOnlyList<AccentSwatchVm> Swatches { get; }
    public RelayCommand ResetPrefs { get; }
    public RelayCommand OpenAccountSecurity { get; }
    public BackstageViewModel SecurityModel => Shell.Backstage;
    public AboutViewModel AboutModel { get; }
    public SchoolLicenseViewModel License => Shell.License;
    public bool CanCheckWindowsUpdates => Shell.Backstage.CanCheckWindowsUpdates;
    public AsyncCommand CheckWindowsUpdates => Shell.Backstage.CheckWindowsUpdates;
    private void ActivateSecurity() =>
        Shell.Backstage.Section = new BackstageItemVm("mot-de-passe", "Sécurité du compte",
            MaterialIconKind.ShieldLockOutline, "ToneOrange");
    public RelayCommand<string> TestSound { get; }

    /// <summary>Montre une bannière d'exemple : la personne voit ce qu'elle recevra d'un autre poste.</summary>
    public RelayCommand TestAlert => testAlert ??= new RelayCommand(() => Shell.ShowAlert(new AppAlert(AlertKind.Payment,
        "Nouvel encaissement", "Exemple : reçu R-000123 de 50 000 FC pour ACC101 (Espèces).", "Secrétariat · PC-ACCUEIL")));
    private RelayCommand? testAlert;
    public IReadOnlyList<ChoiceItem> Themes => Preferences.Themes;
    public IReadOnlyList<ChoiceItem> Fonts => Preferences.Fonts;
    public IReadOnlyList<ChoiceItem> TextSizes => Preferences.TextSizes;
    public IReadOnlyList<ChoiceItem> StartupModes => Preferences.StartupModes;
    public IReadOnlyList<ChoiceItem> Speeds => Preferences.Speeds;
    public IReadOnlyList<ChoiceItem> OpeningDurations => Preferences.OpeningDurations;
    /// <summary>Sur un téléphone, il n'y a pas de sons de Windows : seuls ceux de SCOLIA sont proposés.</summary>
    public IReadOnlyList<ChoiceItem> SoundStyles => Platform.IsMobile ? Preferences.SoundStyles.Where(s => s.Value != "systeme").ToList() : Preferences.SoundStyles;

    // Textes qui nomment le système : Windows sur l'ordinateur, l'appareil sur un téléphone.
    public string SystemThemeLabel => Platform.IsMobile ? "Selon l'appareil" : "Selon Windows";
    public string FontHint => Platform.IsMobile
        ? "Toutes les polices sont fournies avec SCOLIA."
        : "Celles de Windows, ou celles fournies avec SCOLIA.";
    public string VolumeHint => Platform.IsMobile ? "Sans effet sur le volume du téléphone." : "Sans effet sur le volume de Windows.";
    public string SoundStyleHint => Platform.IsMobile ? "Doux ou clochette : deux jeux de sons de SCOLIA." : "Doux et clochette sont des sons de SCOLIA ; ou les sons habituels de Windows.";

    /// <summary>Nom de l'établissement dans l'aperçu du texte.</summary>
    public string PreviewSchool => Shell.SchoolLine.Split(" · ")[0] is { Length: > 0 } name ? name : "Votre établissement";

    private static ChoiceItem? Pick(IReadOnlyList<ChoiceItem> list, string value) => list.FirstOrDefault(c => c.Value == value);

    public ChoiceItem? Theme { get => Pick(Themes, Prefs.Theme); set { if (value is not null) { Prefs.Theme = value.Value; RaiseThemes(); } } }
    public bool ThemeSystem { get => Prefs.Theme == "system"; set { if (value) { Prefs.Theme = "system"; RaiseThemes(); } } }
    public bool ThemeLight { get => Prefs.Theme == "light"; set { if (value) { Prefs.Theme = "light"; RaiseThemes(); } } }
    public bool ThemeDark { get => Prefs.Theme == "dark"; set { if (value) { Prefs.Theme = "dark"; RaiseThemes(); } } }
    public ChoiceItem? Font { get => Pick(Fonts, Prefs.Font); set { if (value is not null) Prefs.Font = value.Value; } }
    public ChoiceItem? Startup { get => Pick(StartupModes, Prefs.Startup); set { if (value is not null) Prefs.Startup = value.Value; } }
    public ChoiceItem? Speed { get => Pick(Speeds, Prefs.Speed); set { if (value is not null) Prefs.Speed = value.Value; } }
    public ChoiceItem? OpeningDuration
    {
        get => Pick(OpeningDurations, Prefs.OpeningSeconds.ToString(CultureInfo.InvariantCulture));
        set { if (value is not null) Prefs.OpeningSeconds = int.Parse(value.Value, CultureInfo.InvariantCulture); }
    }
    public ChoiceItem? SoundStyle { get => Pick(SoundStyles, Prefs.SoundStyle); set { if (value is not null) Prefs.SoundStyle = value.Value; } }
    /// <summary>Taille du texte de 80 à 160 %, réglée au curseur.</summary>
    public double TextScale { get => Prefs.Scale; set { Prefs.Scale = value; Raise(nameof(TextScaleLabel)); } }
    public string TextScaleLabel => Prefs.ZoomLabel;
    public double Volume { get => Prefs.SoundVolume; set { Prefs.SoundVolume = (int)Math.Round(value); Raise(nameof(VolumeLabel)); } }
    public string VolumeLabel => Prefs.VolumeLabel;

    private void RaiseThemes()
    {
        Raise(nameof(Theme)); Raise(nameof(ThemeSystem)); Raise(nameof(ThemeLight)); Raise(nameof(ThemeDark));
    }

    private void RaiseSwatches()
    {
        foreach (var s in Swatches) s.Refresh();
    }

    private void RaisePrefs()
    {
        RaiseThemes();
        RaiseSwatches();
        foreach (var name in new[] { nameof(Font), nameof(Startup), nameof(Speed), nameof(OpeningDuration), nameof(SoundStyle), nameof(TextScale), nameof(TextScaleLabel), nameof(Volume), nameof(VolumeLabel), nameof(Prefs) })
            Raise(name);
    }

    /// <summary>Affiche dans l'en-tête les seules actions de la rubrique ouverte.</summary>
    private void RebuildActions()
    {
        Actions.Clear();
        switch (section?.Value)
        {
            case "annees":
                Action("Nouvelle année", MaterialIconKind.CalendarPlus, () => NewYearAsync(Shell), primary: true);
                Action("Configurer les mois et le retard", MaterialIconKind.CalendarEdit, EditYearScheduleAsync, row: true);
                Action("Définir comme courante", MaterialIconKind.CalendarCheck, SetCurrentYearAsync, row: true);
                Action("Clôturer l'année", MaterialIconKind.CalendarLock, CloseYearAsync, row: true);
                if (CanReadCentralCalendar)
                {
                    Action("Nouvelle année centrale", MaterialIconKind.CalendarPlus, NewCentralYearAsync);
                    Action("Copie centrale", MaterialIconKind.Calendar, () => ShowCentralCalendarAsync(false));
                    Action("Actualiser la copie centrale", MaterialIconKind.CalendarCheck, () => ShowCentralCalendarAsync(true));
                }
                break;
            case "sections":
                Action("Nouvelle section", MaterialIconKind.ViewGridPlus, NewSectionAsync, primary: true);
                Action("Modifier", MaterialIconKind.Pencil, EditSelectedAsync, open: true);
                Action("Supprimer", MaterialIconKind.Delete, DeleteSectionAsync, row: true);
                if (CanReadCentralCalendar)
                {
                    Action("Sections centrales", MaterialIconKind.ViewGrid, () => ShowCentralSectionsAsync(false));
                    Action("Actualiser les sections centrales", MaterialIconKind.CloudSync, () => ShowCentralSectionsAsync(true));
                    Action("Relier le serveur central", MaterialIconKind.CloudOutline, LinkCentralServerAsync);
                }
                break;
            case "promotions":
                if (CanImportCatalog)
                    Action("Importer automatiquement les cours", MaterialIconKind.FileImportOutline, () => Shell.Open(() => new ItmCatalogImportPage(Shell)));
                Action("Nouvelle promotion", MaterialIconKind.FolderPlus, () => NewPromotionAsync(Shell), primary: true);
                Action("Modifier", MaterialIconKind.Pencil, EditSelectedAsync, open: true);
                Action("Supprimer", MaterialIconKind.Delete, DeletePromotionAsync, row: true);
                if (CanReadCentralCalendar)
                {
                    Action("Promotions centrales", MaterialIconKind.Calendar, () => ShowCentralPromotionsAsync(false));
                    Action("Actualiser les promotions centrales", MaterialIconKind.CalendarCheck, () => ShowCentralPromotionsAsync(true));
                }
                break;
            case "frais":
                Action("Nouvelle catégorie", MaterialIconKind.TagPlusOutline, () => CategoryFormAsync(Shell, null), primary: true);
                Action("Modifier", MaterialIconKind.Pencil, EditSelectedAsync, open: true);
                Action("Supprimer", MaterialIconKind.Delete, DeleteCategoryAsync, row: true);
                break;
            case "presences":
                return; // Le réglage GPS dispose de son propre bouton natif.
            case "licence":
                return; // Les actions de licence restent dans sa propre fiche.
            case "etablissement":
                Action("Changer le logo", MaterialIconKind.Image, ChangeLogoAsync);
                break;
            default:
                Action("Rétablir les réglages", MaterialIconKind.Restore, () => { ResetPrefs.Execute(null); return Task.CompletedTask; });
                return;
        }
        ActionRefresh();
    }

    public override string Title => schoolOnly ? "Établissement" : "Configuration";
    public override string Subtitle => subtitle;
    public override MaterialIconKind Glyph => MaterialIconKind.CogOutline;

    public IReadOnlyList<BackstageItemVm> SchoolSections { get; }
    public IReadOnlyList<BackstageItemVm> PosteSections { get; }
    public bool HasSchoolSections => SchoolSections.Count > 0;
    public bool HasPosteSections => PosteSections.Count > 0;
    public bool CanImportCatalog => !deviceOnly && ItmCatalogImportPage.CanAccess(Shell);
    public AsyncCommand OpenCatalogImport => openCatalogImport ??= new AsyncCommand(() => Shell.Open(() => new ItmCatalogImportPage(Shell)));
    private AsyncCommand? openCatalogImport;

    /// <summary>Toutes les rubriques, pour la liste déroulante du téléphone.</summary>
    public IReadOnlyList<BackstageItemVm> AllSections => [.. SchoolSections, .. PosteSections];

    /// <summary>Deux listes à gauche : choisir dans l'une efface la sélection de l'autre.</summary>
    public BackstageItemVm? SchoolSection { get => SchoolSections.Contains(section!) ? section : null; set { if (value is not null) Section = value; } }
    public BackstageItemVm? PosteSection { get => PosteSections.Contains(section!) ? section : null; set { if (value is not null) Section = value; } }

    public BackstageItemVm? Section
    {
        get => section;
        set
        {
            var wasAttendance = IsAttendanceAdministration;
            if (!Set(ref section, value)) return;
            if (wasAttendance) AttendanceConfiguration.Cancel();
            foreach (var name in new[] { nameof(IsSchool), nameof(IsBackupSchedule), nameof(IsAttendanceAdministration), nameof(IsYears), nameof(IsSections), nameof(IsPromotions), nameof(IsFees), nameof(IsAppearance), nameof(IsText),
                         nameof(IsWindows), nameof(IsAnimations), nameof(IsSounds), nameof(IsSecurity), nameof(IsAbout), nameof(IsLicense), nameof(IsPoste), nameof(ShowResetLink), nameof(SchoolSection), nameof(PosteSection), nameof(SectionTitle), nameof(SectionHint) })
                Raise(name);
            if (value?.Value == "securite" && !Preferences.MobileLayout) ActivateSecurity();
            if (value?.Value == "licence") _ = License.RefreshAsync();
            RebuildActions();
            if (value is not null) _ = Shell.Run(RefreshAsync);
        }
    }

    public override object? SelectedRow => section?.Value switch
    {
        "annees" => SelectedYear,
        "sections" => SelectedSection,
        "promotions" => SelectedPromotion,
        "frais" => SelectedCategory,
        _ => null,
    };

    protected override bool HasRows => section?.Value is "annees" or "sections" or "promotions" or "frais";

    public bool IsBackupSchedule => section?.Value == "sauvegardes";
    public bool IsAttendanceAdministration => section?.Value == "presences";
    public bool IsSchool => section?.Value == "etablissement";
    public bool IsLicense => section?.Value == "licence";
    public bool IsYears => section?.Value == "annees";
    public bool IsSections => section?.Value == "sections";
    public bool IsPromotions => section?.Value == "promotions";
    public bool IsFees => section?.Value == "frais";
    public bool IsAppearance => section?.Value == "apparence";
    public bool IsText => section?.Value == "texte";
    public bool IsWindows => section?.Value == "fenetres";
    public bool IsAnimations => section?.Value == "animations";
    public bool IsSounds => section?.Value == "sons";
    public bool IsSecurity => section?.Value == "securite";
    public bool IsAbout => section?.Value == "apropos";
    public bool IsPoste => PosteSections.Contains(section!);
    /// <summary>Lien « Rétablir » en bas de page sur le téléphone ; sur l'ordinateur, le bouton de l'en-tête suffit.</summary>
    public bool ShowResetLink => IsPoste && Platform.IsMobile;
    public string SectionTitle => section?.Label ?? string.Empty;

    /// <summary>Phrase d'explication sous le titre de chaque rubrique.</summary>
    public string SectionHint => section?.Value switch
    {
        "etablissement" => "Ce qui figure sur les reçus, les listes et les cartes d'accès.",
        "presences" => "Point GPS de l’établissement et distance autorisée pour le pointage des travailleurs.",
        "sauvegardes" => "Fréquence des copies locales et en ligne, conservation et accès aux sauvegardes.",
        "licence" => "Échéance, jours restants et statut du serveur SCOLIA. Aucun dossier scolaire n'est envoyé à JP-Services.",
        "annees" => "Les années scolaires, leurs mois de paiement et l'année courante.",
        "sections" => "Les filières de l'établissement, qui regroupent les promotions.",
        "promotions" => "Les classes, leur code de 4 caractères, leur mensualité et leurs frais.",
        "frais" => "Les frais autres que la mensualité (inscription, examen, tenue…) et leur montant. Seules les catégories créées ici existent.",
        "apparence" => Platform.IsMobile ? "Clair, sombre ou selon l'appareil, et la couleur des boutons et des sélections." : "Clair, sombre ou selon Windows, et la couleur des boutons et des sélections.",
        "texte" => "Police, taille du texte, interligne et espace entre les contenus sur cet appareil.",
        "fenetres" => "La fenêtre au lancement et ce qui entoure les pages.",
        "animations" => "Fondus, transitions entre pages et écran d'ouverture.",
        "sons" => "Un son discret à chaque action, et les bannières des autres postes.",
        "securite" => "Mot de passe, code d'accès et biométrie du compte.",
        "apropos" => "Informations du logiciel, éditeur, assistance et recherche des mises à jour officielles.",
        _ => string.Empty,
    };

    public FormViewModel? SchoolForm { get => schoolForm; private set => Set(ref schoolForm, value); }
    public ObservableCollection<YearRowVm> Years { get; } = [];
    public AsyncCommand EditSelectedCalendar => editSelectedCalendar ??= new AsyncCommand(() => Shell.Run(EditYearScheduleAsync));
    private AsyncCommand? editSelectedCalendar;
    public ObservableCollection<SectionRowVm> SectionRows { get; } = [];
    public bool HasSectionRows => SectionRows.Count > 0;
    public bool HasNoSections => SectionRows.Count == 0;
    public ObservableCollection<PromotionRowVm> Promotions { get; } = [];
    public bool HasPromotionRows => Promotions.Count > 0;
    public bool HasNoPromotions => Promotions.Count == 0;
    public YearRowVm? SelectedYear
    {
        get => selectedYear;
        set { if (Set(ref selectedYear, value)) { Raise(nameof(HasSelectedYear)); Raise(nameof(SelectedYearTitle)); } }
    }
    public bool HasSelectedYear => selectedYear is not null;
    public string SelectedYearTitle => selectedYear is null ? string.Empty
        : $"Année {selectedYear.Label}{(selectedYear.IsCurrent ? " · courante" : string.Empty)}";
    public SectionRowVm? SelectedSection { get => selectedSection; set => Set(ref selectedSection, value); }
    public PromotionRowVm? SelectedPromotion { get => selectedPromotion; set => Set(ref selectedPromotion, value); }
    public ObservableCollection<FeeCategoryRowVm> Categories { get; } = [];
    public FeeCategoryRowVm? SelectedCategory { get => selectedCategory; set => Set(ref selectedCategory, value); }

    public override void Left() => AttendanceConfiguration.Cancel();

    public override void Entered()
    {
        if (attendanceOpened && IsAttendanceAdministration && SettingsDetailVisible) _ = AttendanceConfiguration.RefreshIfIdleAsync();
    }

    public override async Task LoadAsync()
    {
        // La liste de rubriques est disponible hors ligne : charger uniquement
        // la rubrique ouverte, et jamais une fiche cachée au premier affichage.
        if (MobileCategoriesVisible) return;
        if (IsAttendanceAdministration)
        {
            subtitle = "Zone de pointage du personnel";
            Raise(nameof(Subtitle));
            attendanceOpened = true;
            await AttendanceConfiguration.RefreshIfIdleAsync();
            return;
        }
        if (IsBackupSchedule)
        {
            subtitle = "Fréquences et copies de sauvegarde";
            Raise(nameof(Subtitle));
            return;
        }
        if (IsPoste)
        {
            subtitle = "Réglages de ce poste";
            Raise(nameof(Subtitle));
            RaisePrefs();
            return;
        }
        switch (section?.Value)
        {
            case "annees":
                await LoadYearsAsync();
                break;
            case "sections":
                await LoadSectionsAsync();
                break;
            case "promotions":
                await LoadPromotionsAsync();
                break;
            case "frais":
                await LoadCategoriesAsync();
                break;
            default:
                await LoadSchoolAsync();
                break;
        }
    }

    private async Task LoadSchoolAsync()
    {
        var s = await Shell.Api.GetAsync<SchoolDto>("api/etablissement");
        var form = new FormViewModel("Établissement", string.Empty, async f =>
        {
            await Shell.Api.SendAsync(HttpMethod.Put, "api/etablissement", new
            {
                name = f.Text("nom"),
                shortName = f.Text("sigle"),
                motto = f.OptionalText("slogan"),
                address = f.OptionalText("adresse"),
                city = f.OptionalText("ville"),
                country = f.OptionalText("pays"),
                phone = f.OptionalText("telephone"),
                email = f.OptionalText("email"),
                website = f.OptionalText("site"),
                currencyCode = f.Text("devise"),
                currencySymbol = f.Text("symbole"),
                wholeAmountsOnly = f.Flag("entiers"),
                receiptFooter = f.OptionalText("pied"),
                phoneCountryCode = f.Text("indicatif"),
                cardMinistry = f.OptionalText("ministere"),
                cardDirection = f.OptionalText("direction"),
                cardDivision = f.OptionalText("division"),
                cardZone = f.OptionalText("zone"),
                cardInstitute = f.OptionalText("institut"),
                cardAddress = f.OptionalText("adresse-institut"),
                province = f.Has("province") ? f.OptionalText("province") : s.Province,
                commune = f.Has("commune") ? f.OptionalText("commune") : s.Commune,
                officialCode = f.Has("code-ecole") ? f.OptionalText("code-ecole") : s.OfficialCode,
            });
            Shell.Notify("Établissement enregistré. Les reçus suivants utilisent ces informations.");
            return true;
        })
        { SubmitText = "Enregistrer", ShowCancel = false, Embedded = true };
        form.AddHeader("Identité", "Nom et sigle figurent en tête des reçus, des listes et des cartes d'accès.");
        form.Add("nom", "Nom de l'établissement", value: s.Name, required: true);
        form.Add("sigle", "Sigle", value: s.ShortName, required: true);
        form.Add("slogan", "Devise ou slogan", value: s.Motto);
        form.AddHeader("Coordonnées");
        form.Add("adresse", "Adresse", value: s.Address);
        form.Add("ville", "Ville", value: s.City);
        form.Add("pays", "Pays", value: s.Country);
        form.Add("telephone", "Téléphone", FieldKind.Phone, value: s.Phone, hint: "10 chiffres, ex. 0812345678");
        form.Add("email", "E-mail", value: s.Email);
        form.Add("site", "Site web", value: s.Website);
        form.AddHeader("Monnaie et reçus");
        form.Add("devise", "Monnaie (code ISO)", value: s.CurrencyCode, required: true, hint: "CDF");
        form.Add("symbole", "Symbole affiché", value: s.CurrencySymbol, required: true, hint: "FC");
        form.Add("indicatif", "Indicatif téléphonique", value: s.PhoneCountryCode, required: true, hint: "243 pour la RDC, utilisé par les relances WhatsApp");
        form.AddFlag("entiers", "Montants en unités entières", s.WholeAmountsOnly);
        form.Add("pied", "Mention en bas des reçus", FieldKind.Multiline, s.ReceiptFooter);
        form.AddHeader("Cartes d'accès", $"En-tête officiel imprimé sur les cartes des {Shell.StudentTerms.Plural}.");
        form.Add("ministere", "Ministère", value: s.CardMinistry);
        form.Add("direction", "Direction", value: s.CardDirection);
        form.Add("division", "Division provinciale", value: s.CardDivision);
        form.Add("zone", "Zone de santé", value: s.CardZone);
        form.Add("institut", "Institut", value: s.CardInstitute);
        form.Add("adresse-institut", "Adresse de l'institut", value: s.CardAddress);
        if (InstitutionProfiles.UsesSchoolCycles(s.InstitutionType))
        {
            form.AddHeader("Bulletins officiels", "Identification de l'école imprimée sur les bulletins du primaire et du secondaire.");
            form.Add("province", "Province", value: s.Province, hint: "Ex. Kinshasa");
            form.Add("commune", "Commune ou territoire", value: s.Commune, hint: "Ex. Lingwala");
            form.Add("code-ecole", "Code de l'école", value: s.OfficialCode, hint: "Code attribué par l'EPST, imprimé case par case");
        }
        SchoolForm = form;
        subtitle = $"{s.Name} · {s.CurrencyCode}";
        Raise(nameof(Subtitle));
    }

    private bool CanReadCentralCalendar => Shell.IsLoggedIn && Shell.Can(Perm.SettingsWrite) &&
        Shell.Session is { MustChangePassword: false } session &&
        session.Role.ToLowerInvariant() is "secretariat" or "administrateur" or "direction";

    private async Task LinkCentralServerAsync()
    {
        if (!CanReadCentralCalendar || Shell.Session is not { } account) return;
        ScoliaClient.ConfiguredCentralOrigin approved;
        try { approved = await Shell.Api.ReadConfiguredCentralOriginAsync(CancellationToken.None); }
        catch (ApiException ex) when (ex.Status == 404)
        {
            Shell.Notify("La base centrale doit d’abord être configurée par l’établissement.");
            return;
        }
        if (!ReferenceEquals(Shell.Session, account)) return;
        var form = new FormViewModel("Relier le serveur central",
            "Utilisez l’adresse et l’invitation remises par votre établissement.", async f =>
        {
            if (!ReferenceEquals(Shell.Session, account) || !CanReadCentralCalendar)
                throw new ApiException("Le compte a changé.");
            if (!Uri.TryCreate(f.Text("adresse"), UriKind.Absolute, out var address) ||
                address.AbsoluteUri != approved.Origin ||
                !Guid.TryParse(f.Text("invitation"), out var invitation) || invitation == Guid.Empty)
                throw new ApiException("Vérifiez l’adresse du serveur central et l’identifiant de l’invitation.");
            var passwordField = f.Find("motDePasse");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            try
            {
                await Shell.Api.PairCurrentCentralAccountAsync(account, approved, address, invitation,
                    f.Text("code"), passwordField.Text, timeout.Token);
            }
            catch (CentralPairingException ex) { throw new ApiException(ex.Message, ex.Status); }
            finally { passwordField.Text = string.Empty; }
            return true;
        }) { SubmitText = "Relier cet appareil", PlaysSound = false };
        form.Add("adresse", "Adresse HTTPS communiquée par l’établissement", required: true);
        form.Add("invitation", "Identifiant de l’invitation", required: true);
        form.Add("code", "Code de l’invitation", FieldKind.Secret, required: true);
        form.Add("motDePasse", "Mot de passe du compte", FieldKind.Secret, required: true);
        try
        {
            if (await Shell.Ask(form) && ReferenceEquals(Shell.Session, account))
            {
                Shell.Notify("Appareil relié. La copie locale va être préparée.");
                await Shell.RefreshCentralCopyAsync(account);
            }
        }
        finally
        {
            form.Find("motDePasse").Text = string.Empty;
            form.Find("code").Text = string.Empty;
        }
    }

    private async Task NewCentralYearAsync()
    {
        if (!CanReadCentralCalendar || Shell.Session is not { } session) return;
        if (Shell.Api.ActiveCentralYearOutbox(session.UserName) is null)
        {
            Shell.Notify("Vérifiez le jumelage et les droits du compte.");
            return;
        }
        var form = new FormViewModel("Nouvelle année centrale",
            "La création reste en attente jusqu’à confirmation du serveur central.", f =>
        {
            if (!CanReadCentralCalendar || !ReferenceEquals(Shell.Session, session))
                throw new ApiException("Le compte ou ses droits ont changé.");
            var start = int.Parse(f.ChoiceValue("debut")!, CultureInfo.InvariantCulture);
            var end = int.Parse(f.ChoiceValue("fin")!, CultureInfo.InvariantCulture);
            var cutoff = int.Parse(f.ChoiceValue("limite")!, CultureInfo.InvariantCulture);
            Shell.Api.QueueCentralYear(session.UserName, f.Text("libelle"), start, end, cutoff);
            Shell.Notify("Année centrale en attente de validation.");
            return Task.FromResult(true);
        }) { PlaysSound = false };
        form.Add("libelle", "Année scolaire", required: true, hint: "Exemple 2026-2027");
        form.Find("libelle").Suggest = f => YearLabels(f.Text);
        form.AddChoice("debut", "Premier mois", CalendarMonths, "9", required: true);
        form.AddChoice("fin", "Dernier mois", CalendarMonths, "6", required: true);
        form.AddChoice("limite", "Dernier jour pour payer sans retard", PaymentDeadlineDays, "5", required: true);
        await Shell.Ask(form);
    }

    private async Task ShowCentralCalendarAsync(bool refresh)
    {
        if (!CanReadCentralCalendar || Shell.Session is not { } session) return;
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        CentralAcademicSnapshot? snapshot;
        try
        {
            snapshot = await Shell.Api.ReadActiveCentralAcademicCatalogAsync(session.UserName, refresh, budget.Token);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or CentralPairingException { Status: >= 500 })
        {
            Shell.Notify("Serveur central indisponible. Affichage des données conservées sur l’appareil.");
            if (!ReferenceEquals(Shell.Session, session)) return;
            snapshot = await Shell.Api.ReadActiveCentralAcademicCatalogAsync(session.UserName);
        }
        if (!CanReadCentralCalendar || !ReferenceEquals(Shell.Session, session)) return;
        var outbox = Shell.Api.ActiveCentralYearOutbox(session.UserName);
        var pending = outbox?.Read() ?? [];
        if (snapshot is null && pending.Count == 0)
        {
            Shell.Notify("Aucun calendrier central disponible. Actualisez la copie depuis un appareil jumelé.");
            return;
        }
        var lines = new List<string>();
        foreach (var item in pending)
            lines.Add(item.Error is null ? $"{item.Label} · en attente de validation" : $"{item.Label} · {item.Error}");
        if (snapshot is not null)
        {
            lines.Add("Copie reçue le " + snapshot.SavedAt.ToLocalTime().ToString("dd/MM/yyyy HH:mm", CultureInfo.CurrentCulture));
            foreach (var year in snapshot.Years.OrderByDescending(y => y.IsCurrent).ThenByDescending(y => y.Label))
            {
                lines.Add(string.Empty);
                lines.Add($"{year.Label}{(year.IsCurrent ? " · courante" : string.Empty)} · {Labels.Status(year.Status)}");
                lines.Add($"{Format.Date(year.StartDate)} → {Format.Date(year.EndDate)}");
                foreach (var period in year.Periods)
                    lines.Add($"{period.Name} {period.CalendarYear} · exigible le {Format.Date(period.DueDate)}");
            }
        }
        var conflicts = pending.Where(item => item.Error is not null).ToArray();
        var view = new FormViewModel("Calendrier central", "Copie sur cet appareil", _ => Task.FromResult(true))
        {
            Message = string.Join('\n', lines), SubmitText = conflicts.Length == 0 ? "Fermer" : "Retirer la saisie sélectionnée",
            ShowCancel = conflicts.Length != 0, PlaysSound = false,
        };
        if (conflicts.Length > 0)
            view.AddChoice("conflit", "Création refusée", conflicts.Select(item =>
                new ChoiceItem(item.OperationId.ToString("D"), item.Label)).ToArray(),
                conflicts[0].OperationId.ToString("D"), required: true);
        if (await Shell.Ask(view) && conflicts.Length > 0 && ReferenceEquals(Shell.Session, session) && CanReadCentralCalendar &&
            Guid.TryParse(view.ChoiceValue("conflit"), out var discard) &&
            await Shell.Confirm("Retirer la saisie refusée", "Cette création sera retirée de la file de cet appareil.",
                "Retirer", danger: true) && ReferenceEquals(Shell.Session, session) && CanReadCentralCalendar)
            Shell.Api.ActiveCentralYearOutbox(session.UserName)?.DiscardConflict(discard);
    }

    private async Task LoadYearsAsync()
    {
        var years = await Shell.Api.GetAsync<List<AcademicYearDto>>("api/etablissement/annees");
        var keep = SelectedYear?.Id;
        Years.Clear();
        foreach (var y in years)
        {
            var status = Labels.Status(y.Status);
            var periods = y.Periods.OrderBy(p => p.Order).ToArray();
            var days = periods.Select(p => p.DueDate.AddDays(-1).Day).Distinct().ToArray();
            var deadline = periods.Length == 0 ? "À configurer"
                : days.Length == 1
                    ? $"Limite : le {days[0]} du mois suivant · retard dès le lendemain"
                    : "Limites variables : échéances déjà comptabilisées conservées";
            Years.Add(new YearRowVm(y.Id, y.Label, $"{Format.Date(y.StartDate)} → {Format.Date(y.EndDate)}", status, y.IsCurrent,
                periods.Length == 0 ? "Aucun mois" : $"{periods[0].Name} {periods[0].CalendarYear} → {periods[^1].Name} {periods[^1].CalendarYear} ({periods.Length} mois)",
                ThemeBrush.Get(y.Status == "Closed" ? "ToneNeutral" : "ToneGreen"), deadline, y));
        }
        // L'année courante est choisie d'office : le bouton « Configurer » agit tout de suite sur elle.
        SelectedYear = Years.FirstOrDefault(y => y.Id == keep) ?? Years.FirstOrDefault(y => y.IsCurrent) ?? Years.FirstOrDefault();
        subtitle = Format.Count(years.Count, "année scolaire", "années scolaires");
        Raise(nameof(Subtitle));
    }

    private async Task ShowCentralSectionsAsync(bool refresh)
    {
        if (!CanReadCentralCalendar || Shell.Session is not { } session) return;
        if (refresh)
        {
            using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            try
            {
                var state = await Shell.Api.SyncActiveCentralSectionsAsync(session.UserName, budget.Token);
                if (state?.Offline == true) Shell.Notify("Serveur central indisponible. Affichage de la copie locale.");
            }
            catch (CentralPairingException ex) { Shell.Notify(ex.Message, SoundKind.Error); return; }
        }
        if (!ReferenceEquals(Shell.Session, session) || !CanReadCentralCalendar) return;
        if (Shell.Api.ReadActiveCentralSections(session.UserName) is not { } central)
        {
            Shell.Notify("Aucun accès aux sections centrales. Vérifiez le jumelage et les droits du compte.");
            return;
        }
        var editable = !Shell.Api.LicenseReadOnly;
        var choices = new List<ChoiceItem>();
        if (editable) choices.Add(new ChoiceItem("new", "Nouvelle section centrale"));
        foreach (var row in central.State.Sections)
        {
            var status = central.Conflicts.Any(c => c.SectionId == row.Id) ? " · conflit" :
                row.IsPending ? " · en attente de validation" : row.IsActive ? " · active" : " · inactive";
            choices.Add(new ChoiceItem(row.Id, row.Code + " · " + row.Name + status));
        }
        if (choices.Count == 0)
        {
            Shell.Notify("Aucune section centrale sur cet appareil.");
            return;
        }
        var select = new FormViewModel("Sections centrales",
            $"{central.State.PendingCount} modification(s) en attente · révision {central.State.Revision}",
            _ => Task.FromResult(true)) { SubmitText = editable ? "Ouvrir" : "Fermer", PlaysSound = false };
        select.AddChoice("section", "Section centrale", choices.ToArray(), choices[0].Value, required: true);
        if (!await Shell.Ask(select) || !editable || !ReferenceEquals(Shell.Session, session) || !CanReadCentralCalendar)
            return;

        var selected = select.ChoiceValue("section");
        var rowToEdit = central.State.Sections.FirstOrDefault(row => row.Id == selected);
        if (rowToEdit?.IsPending == true)
        {
            var conflict = central.Conflicts.FirstOrDefault(c => c.SectionId == selected);
            if (conflict is null)
            {
                Shell.Notify("Cette modification attend la validation du serveur central.");
                return;
            }
            if (await Shell.Confirm("Résoudre le conflit",
                    $"La saisie « {conflict.Code} · {conflict.Name} » a été refusée. Vous pouvez retirer cette saisie locale puis rouvrir la section centrale.",
                    "Retirer la saisie locale", danger: true) &&
                ReferenceEquals(Shell.Session, session) && CanReadCentralCalendar)
            {
                await Shell.Api.DiscardActiveCentralSectionConflictAsync(session.UserName, central.Origin,
                    Guid.Parse(conflict.SectionId), conflict.OperationId);
                Shell.Notify("Saisie locale retirée. Actualisez la liste pour consulter l’état central.");
            }
            return;
        }
        if (rowToEdit is null && selected != "new") return;
        var id = rowToEdit is null ? Guid.NewGuid() : Guid.Parse(rowToEdit.Id);
        var form = new FormViewModel(rowToEdit is null ? "Nouvelle section centrale" : "Modifier la section centrale",
            "La modification sera conservée sur l’appareil jusqu’à confirmation du serveur central.", async f =>
        {
            if (!ReferenceEquals(Shell.Session, session) || !CanReadCentralCalendar)
                throw new ApiException("Le compte ou ses droits ont changé.");
            await Shell.Api.QueueCentralSectionAsync(central.Origin, session.UserName, id,
                f.Text("code").Trim().ToUpperInvariant(), f.Text("nom").Trim(), f.Flag("actif"),
                expectedRevision: rowToEdit?.Revision ?? 0);
            Shell.Notify("Modification en attente de validation centrale.");
            return true;
        }) { PlaysSound = false };
        form.Add("code", "Code", value: rowToEdit?.Code, required: true, hint: "2 à 16 caractères. Lettres, chiffres, tiret ou soulignement.");
        form.Add("nom", "Désignation", value: rowToEdit?.Name, required: true);
        form.AddFlag("actif", "Section active", rowToEdit?.IsActive ?? true);
        await Shell.Ask(form);
    }

    private async Task LoadSectionsAsync()
    {
        var sections = await Shell.Api.GetAsync<List<SectionDto>>("api/etablissement/sections");
        var previouslySelectedId = SelectedSection?.Id;
        SectionRows.Clear();
        foreach (var s in sections)
            SectionRows.Add(new SectionRowVm(s.Id, s.Code, s.Name, s.IsActive ? "Oui" : "Non", s,
                Format.Count(s.PromotionCount, "promotion", "promotions"), Format.Count(s.StudentCount, Shell.StudentTerms.Singular, Shell.StudentTerms.Plural)));
        SelectedSection = SectionRows.FirstOrDefault(s => s.Id == previouslySelectedId);
        Raise(nameof(HasSectionRows));
        Raise(nameof(HasNoSections));
        subtitle = Format.Count(sections.Count, "section", "sections");
        Raise(nameof(Subtitle));
    }

    private async Task ShowCentralPromotionsAsync(bool refresh)
    {
        if (!CanReadCentralCalendar || Shell.Session is not { } session) return;
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        var calendar = await Shell.Api.ReadActiveCentralAcademicCatalogAsync(session.UserName, ct: budget.Token);
        if (calendar is null && refresh)
            calendar = await Shell.Api.ReadActiveCentralAcademicCatalogAsync(session.UserName, refresh: true, ct: budget.Token);
        if (!CanReadCentralCalendar || !ReferenceEquals(Shell.Session, session)) return;
        if (calendar is null || calendar.Years.Count == 0)
        {
            Shell.Notify("Actualisez d'abord la copie du calendrier central dans Années scolaires.");
            return;
        }
        var years = calendar.Years.OrderByDescending(y => y.IsCurrent).ThenByDescending(y => y.Label).ToArray();
        var form = new FormViewModel("Promotions centrales", "Choisissez une année scolaire", _ => Task.FromResult(true))
        {
            SubmitText = "Consulter",
        };
        form.AddChoice("annee", "Année scolaire", years.Select(y =>
            new ChoiceItem(y.Id.ToString("D"), y.Label)).ToArray(), years[0].Id.ToString("D"), required: true);
        if (!await Shell.Ask(form) || !CanReadCentralCalendar || !ReferenceEquals(Shell.Session, session) ||
            !Guid.TryParse(form.ChoiceValue("annee"), out var yearId)) return;
        using var readBudget = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        var snapshot = await Shell.Api.ReadActiveCentralPromotionsAsync(session.UserName, yearId, refresh, readBudget.Token);
        if (!CanReadCentralCalendar || !ReferenceEquals(Shell.Session, session)) return;
        if (snapshot is null)
        {
            Shell.Notify(refresh ? "Aucune copie complète reçue. La copie précédente reste inchangée."
                : "Aucune copie locale pour cette année. Actualisez les promotions centrales.");
            return;
        }
        var lines = new List<string>
        {
            "Consultation uniquement · sans frais ni inscriptions.",
            "Copie reçue le " + snapshot.SavedAt.ToLocalTime().ToString("dd/MM/yyyy HH:mm", CultureInfo.CurrentCulture),
        };
        foreach (var promotion in snapshot.Promotions.OrderBy(p => p.Code, StringComparer.Ordinal))
        {
            lines.Add(string.Empty);
            lines.Add($"{promotion.Code} · {promotion.Name}");
            lines.Add($"{promotion.SectionName ?? "Sans section"} · niveau {promotion.Level} · {(promotion.IsActive ? "Active" : "Inactive")}");
            if (promotion.Capacity is { } capacity) lines.Add($"Capacité : {capacity}");
        }
        await Shell.Ask(new FormViewModel("Promotions centrales", years.First(y => y.Id == yearId).Label, _ => Task.FromResult(true))
        {
            Message = string.Join('\n', lines), SubmitText = "Fermer", ShowCancel = false,
        });
    }

    private async Task LoadPromotionsAsync()
    {
        var promotions = await Shell.Api.GetAsync<List<PromotionDto>>("api/etablissement/promotions");
        var previouslySelectedId = SelectedPromotion?.Id;
        Promotions.Clear();
        var university = Shell.Session?.InstitutionType == InstitutionProfiles.SuperieurLmd;
        foreach (var p in promotions)
            Promotions.Add(new PromotionRowVm(p.Id, p.Code, p.Name, ItmConfiguration.FindSection(p.ItmSectionCode) is { } official ? official.Label + (p.SectionName is { } historic && historic != official.Label ? " · historique : " + historic : string.Empty) : p.SectionName ?? "—", $"{p.Level}", $"{p.StudentCount}",
                university ? $"{p.Fees.Count(f => LmdInstallmentPlan.IsTranche(f.Label))} tranche(s)" : Money(p.MonthlyFee), Money(p.AnnualTotal), p.IsActive ? "Oui" : "Non", p, university ? "Échéancier" : "Mensualité"));
        SelectedPromotion = Promotions.FirstOrDefault(p => p.Id == previouslySelectedId);
        Raise(nameof(HasPromotionRows));
        Raise(nameof(HasNoPromotions));
        subtitle = Format.Count(promotions.Count, "promotion", "promotions");
        Raise(nameof(Subtitle));
    }

    private async Task LoadCategoriesAsync()
    {
        var categories = await Shell.Api.GetAsync<List<FeeCategoryDto>>("api/etablissement/categories-frais");
        Categories.Clear();
        foreach (var c in categories)
            Categories.Add(new FeeCategoryRowVm(c.Id, c.Name, Money(c.Amount), CategoryScheduleLabel(c),
                Format.Count(c.PromotionCount, "promotion", "promotions"), c.IsActive ? "Oui" : "Non", c));
        subtitle = categories.Count == 0
            ? "Aucune catégorie : seules les mensualités sont facturées"
            : Format.Count(categories.Count, "catégorie de frais", "catégories de frais");
        Raise(nameof(Subtitle));
    }

    private sealed record FeeScheduleSupport(bool Supported);

    private static string CategoryScheduleLabel(FeeCategoryDto category) => category.Frequency == "Monthly"
        ? "Chaque mois scolaire"
        : category.InstallmentCount > 1
            ? $"{category.InstallmentCount} échéances/an"
            : category.DueDate is { } d ? Format.Date(d) : "À la rentrée";

    /// <summary>Création ou modification d'une catégorie de frais, appliquée si besoin à toutes les promotions de l'année.</summary>
    public static async Task CategoryFormAsync(ShellViewModel shell, FeeCategoryDto? existing)
    {
        // Le formulaire reste immédiatement utilisable même si le calendrier n'est pas
        // en cache. Les frais fixes n'ont pas besoin de cette requête.
        var schoolMonths = (shell.Current as SettingsPage)?.Years.FirstOrDefault(y => y.IsCurrent)?.Source.Periods.Count ?? 0;
        var calendarRequested = false;
        var form = new FormViewModel(existing is null ? "Nouvelle catégorie de frais" : "Modifier la catégorie",
            "Le montant est dû à chaque échéance. La mensualité obligatoire de la promotion se règle séparément.", async f =>
        {
            var frequency = f.ChoiceValue("frequence") ?? "Fixed";
            var installments = frequency == "Fixed" ? int.Parse(f.ChoiceValue("nombre") ?? "1", CultureInfo.InvariantCulture) : 1;
            // Un ancien serveur peut ignorer les nouveaux champs JSON. Ne lui transmettons
            // jamais un échéancier qu'il ne confirme pas prendre en charge.
            if (frequency == "Monthly" || installments > 1 || existing is { Frequency: "Monthly" } || existing?.InstallmentCount > 1)
            {
                try
                {
                    var support = await shell.Api.GetFreshAsync<FeeScheduleSupport>("api/etablissement/categories-frais/calendriers");
                    if (support?.Supported != true)
                    {
                        shell.Notify("Le serveur ne prend pas encore en charge ces échéanciers. Actualisez le serveur avant d’enregistrer.");
                        return false;
                    }
                }
                catch (Exception ex) when (ex is ApiException or System.Text.Json.JsonException or HttpRequestException or TaskCanceledException)
                {
                    shell.Notify("Le serveur doit être connecté et compatible avec les nouveaux échéanciers. Aucun changement enregistré.");
                    return false;
                }
            }
            var body = new
            {
                name = f.Text("nom"),
                amount = f.Amount("montant"),
                dueDate = frequency == "Fixed" ? f.Day("echeance") : null,
                isActive = f.Flag("actif"),
                applyToPromotions = f.Flag("appliquer"),
                frequency,
                installmentCount = installments,
            };
            if (existing is null) await shell.Api.SendAsync(HttpMethod.Post, "api/etablissement/categories-frais", body);
            else await shell.Api.SendAsync(HttpMethod.Put, $"api/etablissement/categories-frais/{existing.Id}", body);
            shell.Notify(f.Flag("appliquer") ? "Catégorie enregistrée et appliquée aux promotions de l'année." : "Catégorie enregistrée.");
            return true;
        });
        form.Add("nom", "Nom de la catégorie", value: existing?.Name, required: true);
        var frequencyField = form.AddChoice("frequence", "Fréquence",
            [new("Fixed", "Fixe : 1 à 5 échéances par an"), new("Monthly", "Annuelle : chaque mois scolaire")],
            existing?.Frequency ?? "Fixed", required: true);
        var amount = form.Add("montant", "Montant par échéance", FieldKind.Amount, existing?.Amount.ToString("0.##", CultureInfo.InvariantCulture), required: true);
        var count = form.AddChoice("nombre", "Nombre d'échéances dans l'année", Enumerable.Range(1, FeeCategory.MaxInstallments)
            .Select(n => new ChoiceItem(n.ToString(CultureInfo.InvariantCulture), $"{n}")).ToList(),
            (existing?.InstallmentCount ?? 1).ToString(CultureInfo.InvariantCulture), required: true);
        var date = form.AddDay("echeance", "Première échéance (facultative)", existing?.DueDate);
        form.AddFlag("actif", "Catégorie active", existing?.IsActive ?? true);
        form.AddFlag("appliquer", existing is null ? "Appliquer à toutes les promotions de l'année courante" : "Mettre à jour le montant dans toutes les promotions de l'année courante",
            existing is null);
        void UpdateSchedule()
        {
            var monthly = frequencyField.Choice?.Value == "Monthly";
            if (monthly) { form.Fields.Remove(count); form.Fields.Remove(date); }
            else if (!form.Fields.Contains(count))
            {
                var i = form.Fields.IndexOf(amount) + 1;
                form.Fields.Insert(i, count);
                form.Fields.Insert(i + 1, date);
            }
            var number = monthly ? schoolMonths : int.Parse(count.Choice?.Value ?? "1", CultureInfo.InvariantCulture);
            var value = form.Amount("montant");
            amount.Hint = number > 0 && value > 0 && value <= decimal.MaxValue / number
                ? $"Total pour l'année : {Format.Money(value * number, shell.Session?.CurrencySymbol ?? string.Empty)} ({number} échéance(s))."
                : monthly ? "Reprend le calendrier de paiement de l'année scolaire." : "La première échéance est à la rentrée par défaut.";
        }
        async Task LoadCalendarPreviewAsync()
        {
            if (frequencyField.Choice?.Value != "Monthly" || schoolMonths > 0 || calendarRequested) return;
            calendarRequested = true;
            try
            {
                var years = await shell.Api.GetAsync<List<AcademicYearDto>>("api/etablissement/annees");
                schoolMonths = years?.FirstOrDefault(y => y.IsCurrent)?.Periods.Count ?? 0;
                if (ReferenceEquals(shell.Dialog, form)) UpdateSchedule();
            }
            catch (Exception ex) when (ex is ApiException or System.Text.Json.JsonException or HttpRequestException or TaskCanceledException)
            {
                // Le serveur reste la source du calendrier. On n'annonce pas de total inventé.
                if (ReferenceEquals(shell.Dialog, form)) UpdateSchedule();
            }
        }
        form.Changed = field =>
        {
            if (field == frequencyField || field == amount || field == count) UpdateSchedule();
            if (field == frequencyField) _ = LoadCalendarPreviewAsync();
        };
        UpdateSchedule();
        var opened = shell.Ask(form);
        _ = LoadCalendarPreviewAsync();
        if (await opened && shell.Current is SettingsPage page) await page.RefreshAsync();
    }

    private async Task DeleteCategoryAsync()
    {
        if (section?.Value != "frais" || SelectedCategory is null)
        {
            Shell.Notify("Sélectionnez une catégorie de frais.");
            return;
        }
        var c = SelectedCategory;
        if (!await Shell.Confirm("Supprimer la catégorie",
                $"« {c.Name} » sera retirée de toutes les promotions. Une catégorie déjà encaissée ne peut pas être supprimée : désactivez-la.",
                "Supprimer", danger: true))
            return;
        await Shell.Api.SendAsync(HttpMethod.Delete, $"api/etablissement/categories-frais/{c.Id}");
        Shell.Notify("Catégorie supprimée.");
        await RefreshAsync();
    }

    private async Task EditSelectedAsync()
    {
        switch (section?.Value)
        {
            case "promotions" when SelectedPromotion is not null:
                await PromotionFormAsync(Shell, SelectedPromotion.Source);
                break;
            case "frais" when SelectedCategory is not null:
                await CategoryFormAsync(Shell, SelectedCategory.Source);
                break;
            case "sections" when SelectedSection is not null:
                await EditSectionAsync(SelectedSection.Source);
                break;
            default:
                Shell.Notify("Sélectionnez une ligne à modifier.");
                break;
        }
    }

    private async Task EditSectionAsync(SectionDto s)
    {
        var form = new FormViewModel("Modifier la section",
            "Les promotions existantes restent liées à cette section, même si elle est désactivée.", async f =>
        {
            if (!ValidateSectionForm(f)) return false;
            await Shell.Api.SendAsync(HttpMethod.Put, $"api/etablissement/sections/{s.Id}",
                new { code = f.Text("code"), name = f.Text("nom"), isActive = f.Flag("actif") });
            Shell.Notify("Section enregistrée.");
            return true;
        });
        form.Add("code", "Code de la section", value: s.Code, required: true, hint: "12 caractères maximum, par exemple INF ou ACC.");
        form.Add("nom", "Désignation", value: s.Name, required: true, hint: "Nom complet de la filière.");
        form.AddFlag("actif", "Section active", s.IsActive);
        if (await Shell.Ask(form)) await RefreshAsync();
    }

    private async Task SetCurrentYearAsync()
    {
        if (SelectedYear is null)
        {
            Shell.Notify("Sélectionnez une année scolaire.");
            return;
        }
        var y = SelectedYear;
        var confirmed = await Shell.Confirm("Définir l'année courante",
            $"L'année {y.Label} devient l'année de travail : encaissements, notes et présences s'y rattachent.", "Définir");
        if (!confirmed) return;
        await Shell.Api.SendAsync(HttpMethod.Post, $"api/etablissement/annees/{y.Id}/courante");
        Shell.Notify($"Année {y.Label} définie comme courante.");
        await RefreshAsync();
    }

    private async Task CloseYearAsync()
    {
        if (SelectedYear is null)
        {
            Shell.Notify("Sélectionnez une année scolaire à clôturer.");
            return;
        }
        var y = SelectedYear;
        var confirmed = await Shell.Confirm("Clôturer l'année",
            $"L'année {y.Label} sera verrouillée. Les écritures ne pourront plus y être modifiées.", "Clôturer", danger: true);
        if (!confirmed) return;
        await Shell.Api.SendAsync(HttpMethod.Post, $"api/etablissement/annees/{y.Id}/cloture");
        Shell.Notify($"Année {y.Label} clôturée.");
        await RefreshAsync();
    }

    private async Task DeletePromotionAsync()
    {
        if (section?.Value != "promotions" || SelectedPromotion is null)
        {
            Shell.Notify("Sélectionnez une promotion à supprimer.");
            return;
        }
        var p = SelectedPromotion;
        var confirmed = await Shell.Confirm("Supprimer la promotion",
            $"La promotion {p.Code} sera retirée. Elle n'est possible que si elle ne compte aucun apprenant ni aucun reçu.", "Supprimer", danger: true);
        if (!confirmed) return;
        await Shell.Api.SendAsync(HttpMethod.Delete, $"api/etablissement/promotions/{p.Id}");
        Shell.Notify($"Promotion {p.Code} supprimée.");
        await RefreshAsync();
    }

    private async Task ChangeLogoAsync()
    {
        if (Shell.PickFileHandler is null) return;
        var picked = await Shell.PickFileHandler(LogoImage.Extensions);
        if (picked is null) return;
        // Toute image courante est acceptée : SCOLIA la convertit en PNG net, redressé, de 512 points au plus.
        byte[] png;
        try { png = await Task.Run(() => LogoImage.ToPng(picked.Data, picked.Name)); }
        catch (LogoImageException ex)
        {
            Shell.Notify(ex.Message);
            return;
        }
        await Shell.Api.UploadAsync<object>(HttpMethod.Put, "api/etablissement/logo",
            [new UploadedFile("fichier", Path.ChangeExtension(picked.Name, ".png"), png)]);
        await Shell.RefreshLogoAsync();
        Shell.Notify("Logo mis à jour. Il figure désormais sur l'écran de connexion, les reçus, les listes et les cartes.");
    }

    private async Task DeleteSectionAsync()
    {
        if (section?.Value != "sections" || SelectedSection is null)
        {
            Shell.Notify("Sélectionnez une section à supprimer.");
            return;
        }
        var s = SelectedSection;
        if (!await Shell.Confirm("Supprimer la section",
                $"La section {s.Name} sera supprimée. Une section qui regroupe des promotions, même d'années passées, ne peut pas l'être : désactivez-la.",
                "Supprimer", danger: true))
            return;
        await Shell.Api.SendAsync(HttpMethod.Delete, $"api/etablissement/sections/{s.Id}");
        Shell.Notify($"Section {s.Name} supprimée.");
        await RefreshAsync();
    }

    /// <summary>Contrôles lisibles sur mobile avant l'appel à l'API (qui vérifie aussi unicité et droits).</summary>
    public static bool ValidateSectionForm(FormViewModel form)
    {
        if (form.Text("code").Length is < 1 or > 12)
        {
            form.Find("code").Error = "Le code doit contenir entre 1 et 12 caractères.";
            form.Fail("Vérifiez le code de la section.");
            return false;
        }
        if (form.Text("nom").Length is < 1 or > 120)
        {
            form.Find("nom").Error = "La désignation doit contenir entre 1 et 120 caractères.";
            form.Fail("Vérifiez la désignation de la section.");
            return false;
        }
        return true;
    }

    private async Task NewSectionAsync()
    {
        var form = new FormViewModel("Nouvelle section",
            "Créez une filière, puis associez-y les promotions dans « Promotions et frais ».", async f =>
        {
            if (!ValidateSectionForm(f)) return false;
            await Shell.Api.SendAsync(HttpMethod.Post, "api/etablissement/sections",
                new { code = f.Text("code"), name = f.Text("nom"), isActive = f.Flag("actif") });
            Shell.Notify("Section créée. Elle est disponible pour les promotions.");
            return true;
        });
        form.Add("code", "Code de la section", required: true, hint: "12 caractères maximum, par exemple INF ou ACC.");
        form.Add("nom", "Désignation", required: true, hint: "Exemple : Sciences infirmières.");
        form.AddFlag("actif", "Section active", true);
        if (await Shell.Ask(form)) await RefreshAsync();
    }

    /// <summary>Mois scolaires affichés par leur nom, au lieu d'exiger des numéros 1-12.</summary>
    public static IReadOnlyList<ChoiceItem> CalendarMonths { get; } =
        Enumerable.Range(1, 12).Select(i => new ChoiceItem(i.ToString(CultureInfo.InvariantCulture),
            CultureInfo.GetCultureInfo("fr-FR").DateTimeFormat.GetMonthName(i) is { } month
                ? char.ToUpperInvariant(month[0]) + month[1..] : i.ToString(CultureInfo.InvariantCulture))).ToArray();

    /// <summary>
    /// Mois prédits : le dernier mois suit le premier (dix mois d'école) tant qu'il n'a pas été choisi à la main,
    /// et le résumé se recalcule à chaque choix : nombre de mois, période, exemple de retard.
    /// </summary>
    public static void PredictMonths(FormViewModel form, FormField summary, bool endFollows = true)
    {
        var start = form.Find("debut");
        var end = form.Find("fin");
        var limit = form.Find("limite");
        var endChosen = !endFollows;
        var following = false;
        void Describe()
        {
            if (start.Choice is null || end.Choice is null || limit.Choice is null) return;
            var first = int.Parse(start.Choice.Value, CultureInfo.InvariantCulture);
            var last = int.Parse(end.Choice.Value, CultureInfo.InvariantCulture);
            var day = int.Parse(limit.Choice.Value, CultureInfo.InvariantCulture);
            var count = (last - first + 12) % 12 + 1;
            var following1 = CalendarMonths[SetupViewModel.MonthsAhead(first, 1) - 1].Label.ToLowerInvariant();
            summary.Hint = $"{Format.Count(count, "mois", "mois")} : de {start.Choice.Label.ToLowerInvariant()} à {end.Choice.Label.ToLowerInvariant()}. " +
                $"Pour {start.Choice.Label.ToLowerInvariant()}, limite le {day} {following1} : retard dès le {day + 1} {following1}.";
        }
        var previous = form.Changed;
        form.Changed = field =>
        {
            previous?.Invoke(field);
            if (field == end && !following) endChosen = true;
            if (field == start && !endChosen && start.Choice is { } chosen)
            {
                var target = SetupViewModel.MonthsAhead(int.Parse(chosen.Value, CultureInfo.InvariantCulture), 9).ToString(CultureInfo.InvariantCulture);
                following = true;
                try { end.Choice = end.Options.First(o => o.Value == target); }
                finally { following = false; }
            }
            if (field == start || field == end || field == limit) Describe();
        };
        Describe();
    }

    /// <summary>Libellés d'année proposés : « 2026 », « 26 » ou « 2026- » donnent « 2026-2027 ».</summary>
    public static IReadOnlyList<string> YearLabels(string typed)
    {
        var digits = new string(typed.TakeWhile(c => char.IsDigit(c)).ToArray());
        var rest = typed[digits.Length..].Trim();
        if (rest.Length > 1 || (rest.Length == 1 && rest != "-") || digits.Length is not (2 or 4)) return [];
        var year = digits.Length == 2 ? 2000 + int.Parse(digits, CultureInfo.InvariantCulture) : int.Parse(digits, CultureInfo.InvariantCulture);
        return year is < 2000 or > 2099 ? [] : [$"{year}-{year + 1}"];
    }

    public static IReadOnlyList<ChoiceItem> PaymentDeadlineDays { get; } =
        Enumerable.Range(1, 28).Select(i => new ChoiceItem(i.ToString(CultureInfo.InvariantCulture),
            $"{i} du mois suivant")).ToArray();

    /// <summary>Calendrier complet à la création : début, fin et dernier jour sans retard.</summary>
    public static async Task NewYearAsync(ShellViewModel shell)
    {
        var proposal = await shell.Api.GetAsync<Dictionary<string, string>>("api/installation/annee-proposee");
        var form = new FormViewModel("Nouvelle année scolaire",
            "Définissez les mois à encaisser et la limite de paiement. Le retard commencera le jour suivant.", async f =>
        {
            var start = int.Parse(f.ChoiceValue("debut")!, CultureInfo.InvariantCulture);
            var end = int.Parse(f.ChoiceValue("fin")!, CultureInfo.InvariantCulture);
            var cutoff = int.Parse(f.ChoiceValue("limite")!, CultureInfo.InvariantCulture);
            await shell.Api.SendAsync(HttpMethod.Post, "api/etablissement/annees", new
            {
                label = f.Text("libelle"),
                startMonth = start,
                endMonth = end,
                monthCount = (end - start + 12) % 12 + 1,
                lastOnTimeDay = cutoff,
                dueDay = cutoff + 1,
                copyPromotionsFromCurrent = f.Flag("copier"),
                makeCurrent = f.Flag("courante"),
            });
            shell.Notify("Année créée : les mois à encaisser et les dates de retard sont configurés.");
            return true;
        });
        form.Add("libelle", "Année scolaire", value: proposal.GetValueOrDefault("label"), required: true,
            hint: "Exemple : 2026-2027");
        form.AddHeader("Mois de facturation", "Les deux mois sont inclus, même si la période traverse décembre.");
        form.AddChoice("debut", "Premier mois à encaisser", CalendarMonths, "9", required: true);
        form.AddChoice("fin", "Dernier mois à encaisser", CalendarMonths, "6", required: true);
        form.AddChoice("limite", "Dernier jour pour payer sans retard", PaymentDeadlineDays, "5", required: true);
        var example = form.AddHeader("Exemple", "Pour octobre, limite le 5 novembre : déclaration de retard dès le 6 novembre.");
        PredictMonths(form, example);
        // « 2026 » propose « 2026-2027 », comme une saisie semi-automatique.
        form.Find("libelle").Suggest = f => YearLabels(f.Text);
        form.RefreshSuggestions();
        form.AddFlag("copier", "Copier les promotions et leurs frais de l'année courante", true);
        form.AddFlag("courante", "Utiliser cette nouvelle année pour les inscriptions et paiements", true);
        if (await shell.Ask(form) && shell.Current is SettingsPage page) await page.RefreshAsync();
    }

    /// <summary>Modifier les périodes d'une année existante, en conservant les identifiants des mensualités.</summary>
    private async Task EditYearScheduleAsync()
    {
        if (SelectedYear is not { } chosen)
        {
            Shell.Notify("Sélectionnez d'abord une année scolaire dans la liste.");
            return;
        }
        if (chosen.Source.Status == "Closed")
        {
            Shell.Notify("Cette année est clôturée : son calendrier ne peut plus être modifié.");
            return;
        }
        var periods = chosen.Source.Periods.OrderBy(p => p.Order).ToArray();
        var first = periods.FirstOrDefault()?.Month ?? 9;
        var last = periods.LastOrDefault()?.Month ?? 6;
        // Le calendrier des mois à venir prime sur les échéances historiques déjà payées.
        var cutoff = periods.Length == 0 ? 5 : periods[^1].DueDate.AddDays(-1).Day;
        var form = new FormViewModel($"Mois et échéance · {chosen.Label}",
            "Modifiez le début, la fin et le dernier jour sans retard. Les mois de paiement seront mis à jour dans toutes les promotions de cette année.", async f =>
        {
            await Shell.Api.SendAsync(HttpMethod.Put, $"api/etablissement/annees/{chosen.Id}/calendrier", new
            {
                startMonth = int.Parse(f.ChoiceValue("debut")!, CultureInfo.InvariantCulture),
                endMonth = int.Parse(f.ChoiceValue("fin")!, CultureInfo.InvariantCulture),
                lastOnTimeDay = int.Parse(f.ChoiceValue("limite")!, CultureInfo.InvariantCulture),
            });
            Shell.Notify("Calendrier mis à jour : les mois apparaîtront dans Encaisser, pour les promotions avec une mensualité.");
            return true;
        });
        form.AddHeader("Période de l'année", "Choisissez les mois par leur nom. La période peut traverser décembre.");
        form.AddChoice("debut", "Premier mois de paiement", CalendarMonths, first.ToString(CultureInfo.InvariantCulture), required: true);
        form.AddChoice("fin", "Dernier mois de paiement", CalendarMonths, last.ToString(CultureInfo.InvariantCulture), required: true);
        form.AddChoice("limite", "Dernier jour sans retard (mois suivant)", PaymentDeadlineDays, cutoff.ToString(CultureInfo.InvariantCulture), required: true);
        PredictMonths(form, form.AddHeader("Résumé"), endFollows: false);
        form.AddHeader("Protection des reçus", "Les mois déjà encaissés ou pris en charge ne peuvent pas être renommés ni supprimés ; leur échéance historique reste inchangée. Les mois non réglés et les nouveaux mois peuvent être configurés. Synchronisez les appareils avant de modifier.");
        if (await Shell.Ask(form)) await RefreshAsync();
    }

    /// <summary>Crée une promotion avec ses frais mensuels et ses frais ponctuels.</summary>
    public static async Task NewPromotionAsync(ShellViewModel shell) => await PromotionFormAsync(shell, null);

    /// <summary>Boîte de création ou de modification d'une promotion.</summary>
    public static async Task PromotionFormAsync(ShellViewModel shell, PromotionDto? existing)
    {
        var form = await CreatePromotionFormAsync(shell, existing);
        if (form is not null && await shell.Ask(form) && shell.Current is SettingsPage page) await page.RefreshAsync();
    }

    internal static async Task<FormViewModel?> CreatePromotionFormAsync(ShellViewModel shell, PromotionDto? existing)
    {
        var sections = await shell.Api.GetAsync<List<SectionDto>>("api/etablissement/sections");
        // Une section désactivée n'est plus proposée, sauf si la promotion y est déjà rattachée.
        var sectionChoices = sections.Where(s => s.IsActive || s.Id == existing?.SectionId)
            .Select(s => new ChoiceItem(s.Id.ToString(), s.IsActive ? $"{s.Code} · {s.Name}" : $"{s.Code} · {s.Name} (désactivée)")).ToList();
        // Les autres frais viennent du catalogue : une ligne par catégorie créée, avec son montant pour cette promotion.
        List<FeeCategoryDto> categories;
        try { categories = await shell.Api.GetAsync<List<FeeCategoryDto>>("api/etablissement/categories-frais"); }
        catch (ApiException) { categories = []; }
        var applied = existing?.Fees.Where(f => f.CategoryId is not null).GroupBy(f => f.CategoryId!.Value)
            .ToDictionary(g => g.Key, g => g.OrderBy(f => f.DueDate).First()) ?? [];
        var shown = categories.Where(c => c.IsActive || applied.ContainsKey(c.Id)).ToList();
        // Un complexe réunit plusieurs niveaux : il faut sélectionner le cycle de
        // chaque classe, sans le déduire du code ou de la section.
        var plan = await shell.Api.GetAsync<SchoolCycleConfigurationDto>("api/etablissement/cycles");
        var schoolUsesCycles = InstitutionProfiles.UsesSchoolCycles(plan.InstitutionType);
        var itm = InstitutionProfiles.Canonicalize(plan.InstitutionType) == InstitutionProfiles.ItmIm;
        var schoolIsPublic = plan.Governance == "Public";
        var allowsZeroMonthly = schoolUsesCycles || schoolIsPublic
            || plan.InstitutionType == InstitutionProfiles.SuperieurLmd;
        if (schoolIsPublic) shown.Clear();
        var activeCycles = plan.Cycles.Where(c => c.IsActive).ToList();
        if (schoolUsesCycles && activeCycles.Count == 0)
        {
            shell.Notify("Configurez d'abord les cycles dans Paramètres > Cycles scolaires avant de créer une classe.");
            return null;
        }
        var cycleChoices = activeCycles.Select(c =>
            new ChoiceItem(c.Id.ToString(), c.Name)).ToList();
        // Université : chaque promotion appartient à une filière, un parcours ou une spécialité.
        var university = plan.InstitutionType == InstitutionProfiles.SuperieurLmd;
        var school = university ? await shell.Api.GetAsync<SchoolDto>("api/etablissement") : null;
        var wholeAmounts = school?.WholeAmountsOnly ?? false;
        var currency = school?.CurrencySymbol ?? "$";
        var academicFees = existing?.Fees.Where(f => LmdInstallmentPlan.IsTranche(f.Label)).OrderBy(f => f.DueDate).ToList() ?? [];
        var annualTotal = academicFees.Sum(f => f.Amount);
        if (university) shown.RemoveAll(c => LmdInstallmentPlan.IsTranche(c.Name));
        var filiereChoices = university
            ? (await shell.Api.GetAsync<List<LmdStructureDto>>("api/etablissement/lmd/structures"))
                .Where(u => u.IsActive && u.Kind is "Filiere" or "Pathway" or "Speciality")
                .Select(u => new ChoiceItem(u.Id.ToString(), u.Name)).ToList()
            : [];

        var form = new FormViewModel(existing is null ? "Nouvelle promotion" : "Modifier la promotion",
            schoolIsPublic
                ? "Public : gestion de la classe sans frais exigibles. Une décision réglementaire sera nécessaire pour activer la perception."
                : university ? "Les frais académiques annuels sont propres à cette promotion et répartis en tranches décroissantes."
                : allowsZeroMonthly
                    ? "Associez la classe au bon cycle ; vous pouvez laisser la mensualité à zéro si elle ne s'applique pas."
                    : "La mensualité est obligatoire. Pour chaque catégorie, laissez le montant vide si elle ne concerne pas cette classe.", async f =>
        {
            if (itm && (existing is null || f.ChoiceValue("itmsection") is not null || f.ChoiceValue("itmapproach") is not null)
                && (ItmConfiguration.FindSection(f.ChoiceValue("itmsection")) is null || !ItmConfiguration.IsApproach(f.ChoiceValue("itmapproach"))))
            {
                f.Find("itmapproach").Error = "Choisissez explicitement la section et l’approche APC ou APO.";
                return false;
            }
            var monthly = university ? 0m : f.Amount("mensualite");
            decimal total = 0;
            int count = 0;
            bool newPlan = false;
            if (university && !schoolIsPublic)
            {
                total = f.Amount("annuel");
                count = int.Parse(f.ChoiceValue("tranches") ?? "3", CultureInfo.InvariantCulture);
                newPlan = academicFees.Count == 0 || total != annualTotal || count != academicFees.Count;
                if (newPlan)
                {
                    try { _ = LmdInstallmentPlan.Split(total, count, wholeAmounts); }
                    catch (ArgumentException ex) { f.Find("annuel").Error = ex.Message; return false; }
                }
                else monthly = existing?.MonthlyFee ?? 0m;
            }
            if (!university && (schoolIsPublic ? monthly != 0 : allowsZeroMonthly ? monthly < 0 : monthly <= 0))
            {
                f.Find("mensualite").Error = schoolIsPublic
                    ? "Aucune mensualité scolaire publique sans autorisation : indiquez zéro."
                    : allowsZeroMonthly ? "La mensualité ne peut pas être négative." : "La mensualité est obligatoire.";
                return false;
            }
            var fees = new List<object>();
            foreach (var category in shown)
            {
                var amount = f.Amount($"categorie-{category.Id:N}");
                // Une tranche universitaire garde son échéance quand la promotion est modifiée.
                DateOnly? due = category.Name.StartsWith("Frais académiques — ", StringComparison.Ordinal) &&
                                applied.TryGetValue(category.Id, out var tranche) ? tranche.DueDate : null;
                if (amount > 0) fees.Add(new { categoryId = category.Id, amount, dueDate = due });
            }
            if (university && !newPlan && !schoolIsPublic)
                foreach (var tranche in academicFees)
                    fees.Add(new { categoryId = tranche.CategoryId, amount = tranche.Amount, dueDate = (DateOnly?)tranche.DueDate });
            int? capacity = Format.TryAmount(f.Text("capacite"), out var cap) ? (int?)(int)cap : null;
            var body = new
            {
                code = f.Text("code"),
                name = f.Text("nom"),
                sectionId = itm ? existing?.SectionId : f.ChoiceValue("section") is { } s ? Guid.Parse(s) : (Guid?)null,
                itmSectionCode = itm ? f.ChoiceValue("itmsection") : null,
                itmApproach = itm ? f.ChoiceValue("itmapproach") : null,
                level = (int)f.Amount("niveau"),
                capacity,
                isActive = f.Flag("actif"),
                nextPromotionCode = f.OptionalText("suivante"),
                schoolCycleId = schoolUsesCycles && f.ChoiceValue("cycle") is { } selected
                    ? Guid.Parse(selected) : (Guid?)null,
                academicUnitId = university && f.ChoiceValue("filiere") is { Length: > 0 } unit
                    ? Guid.Parse(unit) : (Guid?)null,
                monthlyFee = monthly,
                lmdAnnualFee = newPlan ? new { annualTotal = total, count } : null,
                oneTimeFees = fees,
                managesCategories = true,
                managesFeeSchedules = true,
            };
            if (existing is null) await shell.Api.SendAsync(HttpMethod.Post, "api/etablissement/promotions", body);
            else await shell.Api.SendAsync(HttpMethod.Put, $"api/etablissement/promotions/{existing.Id}", body);
            shell.Notify(existing is null ? "Promotion créée." : "Promotion enregistrée.");
            return true;
        });
        if (itm)
        {
            form.AddChoice("itmsection", "Section ITM/IEM", ItmConfiguration.Sections.Select(x => new ChoiceItem(x.Code, x.Label)).ToList(),
                existing?.ItmSectionCode, required: existing is null);
            form.AddChoice("itmapproach", "Approche pédagogique", new[] { new ChoiceItem("APC", ItmConfiguration.ApproachLabel("APC")),
                new ChoiceItem("APO", ItmConfiguration.ApproachLabel("APO")) }, existing?.ItmApproach, required: existing is null);
            form.AddHeader("Programme pédagogique", existing?.ItmProgramReference ??
                "Le programme vérifié correspondant est ajouté automatiquement s’il est disponible et la promotion ne contient pas déjà de cours. Sinon, aucun cours fictif n’est ajouté.");
        }
        form.Add("code", "Code (4 caractères)", value: existing?.Code, required: true);
        form.Add("nom", "Désignation", value: existing?.Name, required: true);
        if (schoolUsesCycles)
            form.AddChoice("cycle", "Cycle scolaire", cycleChoices,
                existing?.SchoolCycleId?.ToString() ?? (cycleChoices.Count == 1 ? cycleChoices[0].Value : null),
                required: true);
        if (university)
            form.AddChoice("filiere", "Filière, parcours ou spécialité", filiereChoices,
                existing?.AcademicUnitId?.ToString(), required: filiereChoices.Count > 0);
        if (!itm) form.AddChoice("section", "Section", sectionChoices, existing?.SectionId?.ToString());
        form.Add("niveau", university ? "Niveau (1 à 3 : L1 à L3 ; 4 et 5 : M1, M2)" : "Niveau", FieldKind.Amount,
            existing?.Level.ToString() ?? "1", required: true);
        form.Add("capacite", "Capacité", FieldKind.Amount, existing?.Capacity?.ToString());
        form.Add("suivante", "Promotion suivante", value: existing?.NextPromotionCode, hint: "Code de la promotion de l'année suivante");
        if (university && !schoolIsPublic)
        {
            form.AddHeader("Frais académiques de la promotion", "La première tranche est la plus élevée. Les suivantes diminuent ; le total est conservé.");
            form.Add("annuel", $"Total annuel ({currency})", FieldKind.Amount,
                annualTotal > 0 ? annualTotal.ToString("0.##", CultureInfo.InvariantCulture) : null, required: true);
            form.AddChoice("tranches", "Nombre de tranches", Enumerable.Range(1, LmdInstallmentPlan.MaxCount)
                .Select(n => new ChoiceItem(n.ToString(CultureInfo.InvariantCulture), $"{n} tranche(s)")).ToList(),
                (academicFees.Count > 0 ? academicFees.Count : 3).ToString(CultureInfo.InvariantCulture), required: true);
        }
        else if (!university) form.Add("mensualite", schoolIsPublic ? "Mensualité (public : zéro)"
            : allowsZeroMonthly ? "Mensualité (0 si non appliquée)" : "Mensualité (obligatoire)",
            FieldKind.Amount,
            existing is { MonthlyFee: > 0 } ? existing.MonthlyFee.ToString("0.##", CultureInfo.InvariantCulture)
                : allowsZeroMonthly ? "0" : null, required: true);
        form.AddFlag("actif", "Promotion active", existing?.IsActive ?? true);
        form.AddHeader("Autres frais", shown.Count == 0
            ? "Aucune catégorie de frais n'est créée. Créez les frais d'inscription ou d'examen dans Configuration, Catégories de frais si nécessaires."
            : "Montant par échéance pour cette promotion. Vide : la catégorie ne s'applique pas.");
        foreach (var category in shown)
        {
            var value = applied.TryGetValue(category.Id, out var item) ? item.Amount
                : existing is null && category.IsActive ? category.Amount : (decimal?)null;
            form.Add($"categorie-{category.Id:N}", category.Name + (category.IsActive ? string.Empty : " (désactivée)"), FieldKind.Amount,
                value?.ToString("0.##", CultureInfo.InvariantCulture), hint: $"{CategoryScheduleLabel(category)} · Montant par échéance : {Format.Money(category.Amount, shell.Session?.CurrencySymbol ?? string.Empty)}");
        }
        if (itm)
        {
            var auto = false;
            form.Changed = field =>
            {
                if (auto || existing is not null || field.Key is not ("itmsection" or "itmapproach" or "niveau")) return;
                var selectedSection = form.ChoiceValue("itmsection");
                var selectedApproach = form.ChoiceValue("itmapproach");
                var selectedLevel = (int)form.Amount("niveau");
                if (ItmConfiguration.FindSection(selectedSection) is null || !ItmConfiguration.IsApproach(selectedApproach) ||
                    selectedLevel is < 1 or > 9) return;
                auto = true;
                try
                {
                    form.Find("code").Text = ItmConfiguration.SuggestedCode(selectedSection!, selectedLevel, selectedApproach!);
                    form.Find("nom").Text = ItmConfiguration.PromotionName(selectedSection!, selectedLevel, selectedApproach!);
                }
                finally { auto = false; }
            };
        }
        else await PredictPromotionAsync(shell, form, sections, existing);
        if (university && !schoolIsPublic)
        {
            var annualField = form.Find("annuel");
            var previous = form.Changed;
            void Preview()
            {
                var total = form.Amount("annuel");
                var count = int.Parse(form.ChoiceValue("tranches") ?? "3", CultureInfo.InvariantCulture);
                if (academicFees.Count > 0 && total == annualTotal && count == academicFees.Count)
                {
                    annualField.Hint = "Plan existant conservé : " + string.Join(" · ", academicFees.Select((f, i) => $"T{i + 1} : {f.Amount:0.##} {currency}"));
                    return;
                }
                try { annualField.Hint = string.Join(" · ", LmdInstallmentPlan.Split(total, count, wholeAmounts).Select((a, i) => $"T{i + 1} : {a:0.##} {currency}")); }
                catch (ArgumentException ex) { annualField.Hint = ex.Message; }
            }
            form.Changed = field => { previous?.Invoke(field); if (field.Key is "annuel" or "tranches") Preview(); };
            Preview();
        }

        return form;
    }

    /// <summary>
    /// Prédiction dans la fiche promotion : « INF1 » propose « Première Infirmière » puis les autres niveaux ;
    /// une désignation choisie remplit le code, le niveau, la promotion suivante et la section.
    /// </summary>
    private static async Task PredictPromotionAsync(ShellViewModel shell, FormViewModel form, IReadOnlyList<SectionDto> sections, PromotionDto? existing)
    {
        List<PromotionDto> others;
        try { others = (await shell.Api.GetAsync<List<PromotionDto>>("api/etablissement/promotions")).Where(p => p.Id != existing?.Id).ToList(); }
        catch (Exception ex) when (ex is HttpRequestException or ApiException) { others = []; }
        var context = new PromotionNames.Context(
            sections.Select(s => (s.Code, s.Name)).ToList(),
            others.Select(p => (p.Code, p.Name)).ToList());
        var usedCodes = others.Select(p => p.Code.ToUpperInvariant()).ToHashSet();
        var usedNames = others.Select(p => PromotionNames.Normalize(p.Name)).ToHashSet();
        var code = form.Find("code");
        var name = form.Find("nom");
        var level = form.Find("niveau");
        var next = form.Find("suivante");
        var section = form.Find("section");
        var levelTouched = existing is not null;
        var auto = false;

        string Prefix() => PromotionNames.ParseCode(code.Text).Prefix is { Length: >= 2 } p ? p
            : PromotionNames.TradeOf(name.Text) is { } trade && PromotionNames.PrefixFor(trade, context) is { } q ? q : string.Empty;

        name.Suggest = f => PromotionNames.Suggest(code.Text, f.Text, context)
            .Where(n => !usedNames.Contains(PromotionNames.Normalize(n))).Take(6).ToList();
        code.Suggest = f =>
        {
            var (prefix, typedLevel) = PromotionNames.ParseCode(f.Text);
            if (typedLevel is not null && f.Text.Trim().Length > 0) return [];
            var target = PromotionNames.LevelOf(name.Text);
            if (prefix.Length < 2) prefix = Prefix();
            if (prefix.Length < 2) return [];
            var levels = target is { } t ? [t] : Enumerable.Range(1, PromotionNames.DefaultLevels);
            return levels.Select(l => PromotionNames.Code(prefix, l)).Where(c => !usedCodes.Contains(c) && c != f.Text.Trim().ToUpperInvariant()).ToList();
        };
        name.Picked = (_, chosen) =>
        {
            if (PromotionNames.LevelOf(chosen) is not { } l) return;
            var prefix = Prefix();
            auto = true;
            try { if (prefix.Length >= 2 && PromotionNames.ParseCode(code.Text).Level != l) code.Text = PromotionNames.Code(prefix, l); }
            finally { auto = false; }
            Fill(l);
        };
        code.Picked = (_, chosen) => { if (PromotionNames.ParseCode(chosen).Level is { } l) Fill(l); };
        form.Changed = changed =>
        {
            if (changed == level && !auto) levelTouched = true;
            // Code complet tapé à la main : le niveau suit, tant que la personne ne l'a pas changé elle-même.
            if (changed == code && PromotionNames.ParseCode(code.Text).Level is { } l && !levelTouched)
            {
                auto = true;
                try { level.Text = l.ToString(CultureInfo.InvariantCulture); }
                finally { auto = false; }
            }
        };

        void Fill(int l)
        {
            auto = true;
            try { FillLinked(l); }
            finally { auto = false; }
        }

        void FillLinked(int l)
        {
            if (!levelTouched) level.Text = l.ToString(CultureInfo.InvariantCulture);
            var prefix = Prefix();
            if (string.IsNullOrWhiteSpace(next.Text) && prefix.Length >= 2 && l < PromotionNames.DefaultLevels)
                next.Text = PromotionNames.Code(prefix, l + 1);
            if (section.Choice is null && PromotionNames.TradeOf(name.Text) is { } trade)
            {
                var match = sections.FirstOrDefault(s => s.Code.Equals(prefix, StringComparison.OrdinalIgnoreCase))
                    ?? sections.FirstOrDefault(s => PromotionNames.Normalize(s.Name) == PromotionNames.Normalize(trade));
                if (match is not null) section.Choice = section.Options.FirstOrDefault(o => o.Value == match.Id.ToString());
            }
        }
        form.RefreshSuggestions();
    }
}

/// <summary>Compte utilisateur dans la liste des utilisateurs.</summary>
public sealed record UserRowVm(Guid Id, string UserName, string DisplayName, string Role, string Active, IBrush ActiveBrush, string LastLogin, string Locked, UserDto Source);

/// <summary>Utilisateurs : comptes nominatifs, rôles, activation et mots de passe provisoires.</summary>
public sealed class UsersPage : PageViewModel
{
    private UserRowVm? selected;
    private string subtitle = string.Empty;

    public UsersPage(ShellViewModel shell) : base(shell)
    {
        Action("Nouvel utilisateur", MaterialIconKind.AccountPlus, () => NewUserAsync(Shell), primary: true);
        Action("Modifier", MaterialIconKind.AccountEdit, EditAsync, open: true);
        Action("Réinitialiser le mot de passe", MaterialIconKind.KeyChange, ResetPasswordAsync, row: true);
        Action("Retirer l'accès au serveur", MaterialIconKind.AccountCancel, RevokeServerAccountAsync, row: true, danger: true);
        ActionRefresh();
    }

    public override string Title => "Utilisateurs";
    public override string Subtitle => subtitle;
    public override MaterialIconKind Glyph => MaterialIconKind.AccountCogOutline;

    public ObservableCollection<UserRowVm> Items { get; } = [];
    public UserRowVm? Selected { get => selected; set => Set(ref selected, value); }

    public override async Task LoadAsync()
    {
        var users = await Shell.Api.GetAsync<List<UserDto>>("api/utilisateurs");
        Items.Clear();
        foreach (var u in users)
            Items.Add(new UserRowVm(u.Id, u.UserName, u.DisplayName, u.RoleLabel, u.IsActive ? "Actif" : "Désactivé",
                ThemeBrush.Get(u.IsActive ? "ToneGreen" : "ToneNeutral"),
                u.LastLoginUtc is { } l ? Format.DateTime(l) : "jamais",
                u.IsLocked ? "Verrouillé" : "—", u));
        subtitle = $"{Format.Count(users.Count(u => u.IsActive), "compte actif", "comptes actifs")} sur {users.Count}";
        Raise(nameof(Subtitle));
    }

    /// <summary>Les comptes utilisent les fiches actives du personnel, pas le filtre des attributions de l'année scolaire.
    /// Une fiche déjà liée à un autre compte n'est pas proposée : un compte désactivé se réactive plutôt que de se dupliquer.</summary>
    internal static IReadOnlyList<ChoiceItem> EligibleTeacherChoices(IEnumerable<StaffDto> staff, IEnumerable<UserDto> users,
        Guid? editingId = null, Guid? currentLink = null, bool keepInactive = false)
    {
        var occupied = users.Where(u => u.Id != editingId && u.StaffMemberId.HasValue)
            .Select(u => u.StaffMemberId!.Value).ToHashSet();
        return staff.Where(t => t.Id != Guid.Empty && (t.IsActive || (keepInactive && t.Id == currentLink)) && !occupied.Contains(t.Id))
            .OrderBy(t => t.LastName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(t => t.FirstName, StringComparer.CurrentCultureIgnoreCase)
            .Select(t => new ChoiceItem(t.Id.ToString(), $"{Format.FullName(t.LastName, t.MiddleName, t.FirstName)} · {t.Function} · {t.Number}"
                + (t.IsActive ? "" : " (fiche inactive)"))).ToList();
    }

    /// <summary>Recherche locale multicritère, par nom, fonction ou numéro, sans appel serveur à chaque frappe.</summary>
    internal static IReadOnlyList<ChoiceItem> FilterTeacherChoices(IReadOnlyList<ChoiceItem> choices, string query)
    {
        var terms = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (terms.Length == 0) return choices;
        var compare = CultureInfo.CurrentCulture.CompareInfo;
        return choices.Where(c => terms.All(term => compare.IndexOf(c.Label, term,
            CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0)).ToList();
    }

    private static async Task<IReadOnlyList<ChoiceItem>> TeacherChoicesAsync(ShellViewModel shell, UserDto? current, bool keepInactive)
    {
        // Lire les deux listes auprès du serveur : un cache hors ligne ne permet pas de confirmer la disponibilité d'un compte.
        var roster = shell.Api.GetFreshAsync<List<StaffDto>>("api/personnel");
        var accounts = shell.Api.GetFreshAsync<List<UserDto>>("api/utilisateurs");
        await Task.WhenAll(roster, accounts);
        return EligibleTeacherChoices(await roster, await accounts, current?.Id, current?.StaffMemberId, keepInactive);
    }

    private static Guid? TeacherLink(FormViewModel f) =>
        TeachingRoleValue(f.ChoiceValue("role")) && Guid.TryParse(f.ChoiceValue("enseignant"), out var id) ? id : null;

    private static bool TeachingRoleValue(string? role) => role is "Enseignant" or "Proviseur" or "Prefet";

    private static IReadOnlyList<ChoiceItem> AccountRoles(ShellViewModel shell) => Labels.Roles.Concat(
        shell.Session?.InstitutionType is InstitutionProfiles.ItmIm or InstitutionProfiles.ItmIem
            ? [new ChoiceItem("Proviseur", "Proviseur · enseignant"), new ChoiceItem("Prefet", "Préfet · enseignant")] : Array.Empty<ChoiceItem>()).Select(r => new ChoiceItem(r.Value, r.Value switch
    {
        "Secretariat" => "Secrétariat",
        "Comptabilite" => "Comptabilité",
        "Promoteur" => "Promoteur / Responsable",
        "Enseignant" => "Enseignant",
        _ => r.Label,
    })).ToList();

    /// <summary>Dans le même formulaire, charger/actualiser la fiche ou la créer explicitement sans perdre les saisies.</summary>
    private static void ConfigureTeacherFields(ShellViewModel shell, FormViewModel form, UserDto? current = null)
    {
        var role = form.Find("role");
        var teacher = form.Find("enseignant");
        var search = form.Find("rechercheEnseignant");
        var jury = form.Find("jury");
        var isItm = shell.Session?.InstitutionType is not { } type ||
            (!InstitutionProfiles.UsesSchoolCycles(type) && type != InstitutionProfiles.SuperieurLmd);

        bool IsTeacher() => TeachingRoleValue(role.Choice?.Value);
        bool KeepInactive() => current is not null && !form.Flag("actif");
        string? preferred = current?.StaffMemberId?.ToString();
        var refreshGeneration = 0;
        IReadOnlyList<ChoiceItem> allChoices = [];

        void ApplySearch(string? desired = null)
        {
            var selected = desired ?? teacher.Choice?.Value;
            search.Visible = IsTeacher() && allChoices.Count >= 6;
            var choices = search.Visible ? FilterTeacherChoices(allChoices, search.Text) : allChoices;
            teacher.Options = choices;
            // Un filtre qui exclut la sélection l'efface explicitement : ne jamais enregistrer une fiche devenue invisible.
            teacher.Choice = choices.FirstOrDefault(c => c.Value == selected);
            preferred = teacher.Choice?.Value;
            teacher.Hint = allChoices.Count == 0
                ? "Aucune fiche active disponible. Créez une fiche enseignant ou vérifiez les comptes existants dans Comptes enseignants."
                : choices.Count == 0
                    ? "Aucune fiche ne correspond à cette recherche. Modifiez le nom ou le numéro saisi."
                    : "Choisissez la fiche correspondante. Les comptes existants sont exclus ; réactivez un compte désactivé plutôt que de le dupliquer.";
        }

        async Task RefreshAsync(string? select = null)
        {
            if (!IsTeacher() || form.Busy || form.Completion.IsCompleted) return;
            var generation = ++refreshGeneration;
            var desired = select ?? teacher.Choice?.Value ?? preferred;
            preferred = desired;
            teacher.ChoiceLoading = true;
            teacher.ChoiceLookupSucceeded = false;
            search.Visible = false;
            allChoices = [];
            teacher.Choice = null;
            teacher.Options = [];
            teacher.Hint = "Chargement des fiches du personnel…";
            try
            {
                var choices = await TeacherChoicesAsync(shell, current, KeepInactive());
                if (generation != refreshGeneration || !IsTeacher() || form.Completion.IsCompleted) return;
                allChoices = choices;
                if (select is not null) search.Text = string.Empty;
                ApplySearch(desired);
                teacher.ChoiceLookupSucceeded = true;
                teacher.ChoiceLoading = false;
            }
            catch (Exception ex) when (ex is ApiException or HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
            {
                if (generation != refreshGeneration || !IsTeacher() || form.Completion.IsCompleted) return;
                teacher.Options = [];
                teacher.Choice = null;
                teacher.ChoiceLoading = false;
                teacher.Hint = "Impossible de charger les fiches. Vérifiez la connexion au serveur, puis actualisez.";
            }
        }

        teacher.ChoiceRefresh = new AsyncCommand(() => RefreshAsync());
        if (shell.Can(Perm.StaffManage))
        {
            teacher.ChoiceCreate = new AsyncCommand(async () =>
            {
                if (!IsTeacher() || form.Busy || form.Completion.IsCompleted || !teacher.CanCreateChoice) return;
                NewTeacherResult? created = null;
                var child = new FormViewModel("Créer une fiche enseignant", "Vérifiez d'abord que la personne n'existe pas déjà dans le personnel.", async f =>
                {
                    // Créer seulement la fiche, jamais un deuxième compte : le formulaire parent crée ensuite l'identifiant demandé.
                    created = await shell.Api.SendAsync<NewTeacherResult>(HttpMethod.Post, "api/comptes-enseignants/nouvel-enseignant", new
                    {
                        lastName = f.Text("nom"), middleName = f.Text("postnom"), firstName = f.Text("prenom"),
                        gender = f.ChoiceValue("sexe"), phone = f.Text("telephone"), email = f.Text("email"),
                        function = "Enseignant", createAccount = false, juryAccess = false,
                    });
                    return true;
                });
                child.Add("nom", "Nom", required: true);
                child.Add("postnom", "Post-nom");
                child.Add("prenom", "Prénom", required: true);
                child.AddChoice("sexe", "Sexe", Labels.Genders, required: true);
                child.Add("telephone", "Téléphone", FieldKind.Phone);
                child.Add("email", "E-mail");
                if (await shell.AskChild(form, child) && created is { StaffMemberId: var id } && id != Guid.Empty)
                {
                    await RefreshAsync(id.ToString());
                    if (teacher.Choice?.Value == id.ToString())
                    {
                        if (string.IsNullOrWhiteSpace(form.Text("nom"))) form.Find("nom").Text = created.FullName;
                        teacher.Hint = "Fiche enregistrée et sélectionnée. Terminez la création du compte.";
                    }
                }
            });
        }

        void UpdateRole()
        {
            var enabled = IsTeacher();
            teacher.Visible = enabled;
            search.Visible = enabled && allChoices.Count >= 6 && !teacher.ChoiceLoading;
            teacher.Required = enabled && !KeepInactive();
            jury.Visible = role.Choice?.Value == "Enseignant" && isItm;
            role.Hint = role.Choice?.Value switch
            {
                "Secretariat" => "Administration de l'établissement.",
                "Comptabilite" => "Encaissements et caisse.",
                "Promoteur" => "Consultation d'indicateurs agrégés, sans modification.",
                "Enseignant" => "Encodage des cotes de ses seuls cours, par code anonyme.",
                "Proviseur" => "Ses cours attribués, organisation pédagogique et suivi des présences.",
                "Prefet" => "Ses cours attribués, lecture du pilotage et validation des présences.",
                _ => null,
            };
            if (enabled) _ = RefreshAsync();
            else
            {
                ++refreshGeneration;
                teacher.ChoiceLoading = false;
                teacher.ChoiceLookupSucceeded = false;
            }
        }
        form.Changed = field =>
        {
            if (field.Key is "role" or "actif") UpdateRole();
            else if (field.Key == "rechercheEnseignant" && IsTeacher() && !teacher.ChoiceLoading) ApplySearch();
            else if (field.Key == "enseignant" && !teacher.ChoiceLoading) preferred = teacher.Choice?.Value;
        };
        UpdateRole();
    }

    /// <summary>Formulaire de création d'un compte nominatif.</summary>
    public static async Task NewUserAsync(ShellViewModel shell)
    {
        var form = await CreateUserFormAsync(shell);
        if (await shell.Ask(form) && shell.Current is UsersPage page) await page.RefreshAsync();
    }

    internal static Task<FormViewModel> CreateUserFormAsync(ShellViewModel shell)
    {
        if (!shell.Can(Perm.UsersManage)) throw new UnauthorizedAccessException("Gestion des comptes non autorisée.");
        var form = new FormViewModel("Nouvel utilisateur", "Renseignez les informations du compte.", async f =>
        {
            await shell.Api.SendAsync(HttpMethod.Post, "api/utilisateurs", new
            {
                userName = f.Text("identifiant"),
                displayName = f.Text("nom"),
                role = f.ChoiceValue("role"),
                password = f.Text("motDePasse"),
                staffMemberId = TeacherLink(f),
                juryAccess = f.ChoiceValue("role") == "Enseignant" && f.Find("jury").Visible && f.Flag("jury"),
            });
            shell.Notify("Compte créé.");
            return true;
        });
        form.Add("identifiant", "Identifiant", required: true);
        form.Add("nom", "Nom complet", required: true);
        form.AddChoice("role", "Rôle", AccountRoles(shell), "Secretariat", required: true);
        form.Add("rechercheEnseignant", "Rechercher une fiche", hint: "Nom, fonction ou numéro.").Visible = false;
        form.AddChoice("enseignant", "Fiche enseignant", []);
        form.AddFlag("jury", "Membre du jury (épreuves du jury)", false);
        form.Add("motDePasse", "Code provisoire", FieldKind.Secret, required: true,
            hint: AccessCode.Hint + " À changer à la première connexion.");
        ConfigureTeacherFields(shell, form);
        return Task.FromResult(form);
    }

    private async Task EditAsync()
    {
        if (Selected is null)
        {
            Shell.Notify("Sélectionnez un compte.");
            return;
        }
        var form = await EditUserFormAsync(Selected.Source);
        if (await Shell.Ask(form)) await RefreshAsync();
    }

    internal Task<FormViewModel> EditUserFormAsync(UserDto u)
    {
        if (!Shell.Can(Perm.UsersManage)) throw new UnauthorizedAccessException("Gestion des comptes non autorisée.");
        var form = new FormViewModel("Modifier le compte", $"Identifiant {u.UserName}", async f =>
        {
            await Shell.Api.SendAsync(HttpMethod.Put, $"api/utilisateurs/{u.Id}", new
            {
                displayName = f.Text("nom"),
                role = f.ChoiceValue("role"),
                isActive = f.Flag("actif"),
                staffMemberId = TeacherLink(f),
                juryAccess = f.ChoiceValue("role") == "Enseignant" && f.Find("jury").Visible && f.Flag("jury"),
            });
            Shell.Notify("Compte enregistré.");
            return true;
        });
        form.Add("nom", "Nom complet", value: u.DisplayName, required: true);
        form.AddChoice("role", "Rôle", AccountRoles(Shell), u.Role, required: true);
        form.Add("rechercheEnseignant", "Rechercher une fiche", hint: "Nom, fonction ou numéro.").Visible = false;
        form.AddChoice("enseignant", "Fiche enseignant", []);
        form.AddFlag("jury", "Membre du jury (épreuves du jury)", u.JuryAccess);
        form.AddFlag("actif", "Compte actif", u.IsActive);
        ConfigureTeacherFields(Shell, form, u);
        return Task.FromResult(form);
    }

    /// <summary>
    /// Retrait côté serveur : désactivation auditée et invalidation des sessions.
    /// Le compte et ses historiques ne sont pas effacés ; un gestionnaire pourra
    /// le réactiver dans Modifier après vérification de son titulaire.
    /// </summary>
    private async Task RevokeServerAccountAsync()
    {
        if (Selected?.Source is not { } user) return;
        if (!user.IsActive)
        {
            Shell.Notify("Ce compte n'a déjà plus d'accès au serveur.");
            return;
        }
        if (!await Shell.Confirm("Retirer l'accès serveur",
                $"Désactiver le compte « {user.UserName} » sur l'ordinateur principal ? Ses sessions connectées seront invalidées et ses nouvelles opérations refusées. Les notes et historiques restent conservés.",
                "Retirer l'accès", danger: true)) return;
        await Shell.Api.SendAsync(HttpMethod.Put, $"api/utilisateurs/{user.Id}", new
        {
            displayName = user.DisplayName,
            role = user.Role,
            isActive = false,
            staffMemberId = user.StaffMemberId,
            juryAccess = user.JuryAccess,
        });
        Shell.Notify($"Accès serveur du compte « {user.UserName} » désactivé sans supprimer ses données.");
        await RefreshAsync();
    }

    private async Task ResetPasswordAsync()
    {
        if (Selected is null)
        {
            Shell.Notify("Sélectionnez un compte.");
            return;
        }
        var form = ResetUserForm(Selected.Source);
        if (await Shell.Ask(form)) await RefreshAsync();
    }

    internal FormViewModel ResetUserForm(UserDto u)
    {
        if (!Shell.Can(Perm.UsersManage)) throw new UnauthorizedAccessException("Gestion des comptes non autorisée.");
        var form = new FormViewModel("Réinitialiser le mot de passe",
            $"Compte {u.UserName} · L'accès actuel sera remplacé. Les sessions existantes seront invalidées.", async f =>
        {
            var temporary = f.Text("motDePasse");
            if (AccessCode.Problem(temporary) is { } weakness)
            {
                f.Find("motDePasse").Error = weakness;
                f.Fail("Choisissez un code conforme à la politique de sécurité.");
                return false;
            }
            if (temporary != f.Text("confirmation"))
            {
                f.Find("confirmation").Error = "Les deux codes ne correspondent pas.";
                f.Fail("Confirmez le code provisoire avant de continuer.");
                return false;
            }
            await Shell.Api.SendAsync(HttpMethod.Post, $"api/utilisateurs/{u.Id}/mot-de-passe", new { newPassword = temporary });
            // Le serveur invalide le SecurityStamp et impose le changement au prochain accès.
            f.Find("motDePasse").Text = string.Empty;
            f.Find("confirmation").Text = string.Empty;
            Shell.Notify("Nouveau code provisoire enregistré. Le compte devra le remplacer à sa prochaine connexion.");
            return true;
        });
        form.Add("motDePasse", "Nouveau code provisoire", FieldKind.Secret, required: true,
            hint: AccessCode.Hint + " À remettre uniquement au titulaire du compte.");
        form.Add("confirmation", "Confirmer le nouveau code", FieldKind.Secret, required: true,
            hint: "Ressaisissez exactement le même code pour éviter les erreurs.");
        return form;
    }
}

/// <summary>L'espace Établissement, séparé des réglages personnels du poste.</summary>
public sealed class SchoolSettingsPage(ShellViewModel shell, string? open = null) : SettingsPage(shell, open, schoolOnly: true)
{
    public override MaterialIconKind Glyph => MaterialIconKind.OfficeBuilding;
}
