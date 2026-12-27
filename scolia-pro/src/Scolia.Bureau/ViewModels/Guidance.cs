using Material.Icons;
using Scolia.Bureau.Api;
using Scolia.Bureau.Infrastructure;
using Scolia.Bureau.Ribbon;

namespace Scolia.Bureau.ViewModels;

/// <summary>Un itinéraire explicite, sans prédiction intrusive ni télémétrie. Ne propose que des destinations autorisées.</summary>
public sealed record GuideDestination(string Title, string Detail, string[] Pages, string? Permission = null);
public sealed record GuideStepVm(string Title, string Detail, string Destination, AsyncCommand Open);

public static class GuidancePlan
{
    private static readonly GuideDestination[] destinations =
    [
        new("Préparer l’établissement", "Vérifiez votre année scolaire, les sections, promotions et frais avant les inscriptions.",
            ["SchoolSettingsPage", "SettingsPage"], Perm.SettingsWrite),
        new("Importer le programme", "Pour une promotion existante, sélectionnez sa section et APC ou APO. Vérifiez l’aperçu avant de confirmer.",
            ["ItmCatalogImportPage"], Perm.SettingsWrite),
        new("Organiser les cycles et périodes", "Vérifiez les matières et calendriers correspondant au profil scolaire activé.",
            ["SchoolCyclesPage", "LmdPlanningPage"], Perm.SettingsWrite),
        new("Dossiers des apprenants", "Inscrivez ou importez les apprenants dans la promotion et l’année correctes. Vérifiez les identités avant validation.",
            ["StudentsPage"], Perm.StudentsWrite),
        new("Comptes enseignants", "Créez les comptes nécessaires et transmettez le code provisoire en main propre.",
            ["TeacherAccountsPage"], Perm.UsersManage),
        new("Attribution des enseignements", "Associez les cours aux enseignants et promotions ; ne modifiez pas une délibération clôturée.",
            ["TeachingPage", "CurriculumAssignmentPage"], Perm.AcademicsRead),
        new("Préparer les codes anonymes", "Vérifiez les promotions et l’année avant l’attribution. Les enseignants encodent par code, pas par nom.",
            ["AnonymousCodesPage"], Perm.DeliberationManage),
        new("Ouvrir mes enseignements", "Vérifiez la promotion et le cours. Si aucun cours n’apparaît, demandez son attribution au secrétariat.",
            ["TeacherHomePage", "TeacherCurriculumPage"], Perm.MarksEncode),
        new("Encoder et transmettre les cotes", "Choisissez le cours et la période, contrôlez le code anonyme et le maximum. Synchronisez avant de considérer les cotes reçues.",
            ["MarksPage", "TeacherCurriculumPage"], Perm.MarksEncode),
        new("Suivre la réception des cotes", "Vérifiez les cotes reçues avant de délibérer ; une opération en attente n’est pas encore confirmée par le serveur.",
            ["EncodingProgressPage"], Perm.AcademicsRead),
        new("Préparer et encaisser", "Vérifiez frais, mois, apprenant et montant avant confirmation. Un reçu en attente ne constitue pas un reçu définitif.",
            ["CashierPage"], Perm.PaymentsCreate),
        new("Retrouver un reçu", "Filtrez par période ou apprenant. Vérifiez la référence avant de partager ou d’imprimer.",
            ["ReceiptsPage"], Perm.PaymentsRead),
        new("Consulter les indicateurs", "Vérifiez la période et l’actualité des données ; une copie hors ligne peut être ancienne.",
            ["PromoterDashboardPage", "DashboardPage"], null),
        new("Présences du personnel", "Consultez le registre ; pour modifier la zone GPS, utilisez « Localisation et présences » depuis l’établissement.",
            ["StaffAttendancePage"], Perm.StaffManage),
        new("Protéger les données", "Vérifiez la date du dernier instantané et gardez le code de secours hors du téléphone principal. N’effacez jamais vos données pour tester la restauration.",
            ["CloudBackupPage", "DataPage"], Perm.BackupManage),
        new("Connexion et synchronisation", "Lorsque la connexion revient, vérifiez l’état des opérations préparées, envoyées ou refusées avant de recommencer une saisie.",
            ["ConnectivityPage"], null),
    ];

    /// <summary>Ordre métier sans doublons : l'autorité reste la navigation construite par le rôle courant.</summary>
    public static IReadOnlyList<(GuideDestination Advice, NavItemVm Route)> Build(
        IEnumerable<NavItemVm> routes, Func<string, bool> hasPermission)
    {
        var available = routes.ToArray();
        var seen = new HashSet<Type>();
        var result = new List<(GuideDestination, NavItemVm)>();
        foreach (var entry in destinations)
        {
            if (entry.Permission is { } permission && !hasPermission(permission)) continue;
            var route = entry.Pages.Select(page => available.FirstOrDefault(item => item.PageType.Name == page)).FirstOrDefault(item => item is not null);
            if (route is null || !seen.Add(route.PageType)) continue;
            result.Add((entry, route));
        }
        return result;
    }

    public static (GuideDestination Advice, NavItemVm Route)? Next(
        string page, IEnumerable<NavItemVm> routes, Func<string, bool> hasPermission)
    {
        string[] nextPages = page switch
        {
            "SettingsPage" or "SchoolSettingsPage" => ["ItmCatalogImportPage", "StudentsPage", "TeachingPage", "CurriculumAssignmentPage"],
            "ItmCatalogImportPage" => ["TeachingPage", "TeacherAccountsPage", "StudentsPage"],
            "StudentsPage" or "ReEnrollmentPage" => ["TeachingPage", "TeacherAccountsPage", "AnonymousCodesPage"],
            "TeachingPage" or "CurriculumAssignmentPage" or "TeacherAccountsPage" => ["AnonymousCodesPage", "EncodingProgressPage"],
            "TeacherHomePage" => ["MarksPage"],
            "MarksPage" or "GradesPage" or "LmdMarksPage" => ["EncodingProgressPage", "ConnectivityPage"],
            "CashierPage" or "BatchPaymentPage" => ["ReceiptsPage"],
            "ReceiptsPage" or "CashPage" or "MonthlyPage" or "DebtorsPage" => ["DashboardPage", "ConnectivityPage"],
            "DataPage" or "CloudBackupPage" => ["ConnectivityPage"],
            _ => [],
        };
        var permitted = Build(routes, hasPermission);
        foreach (var destination in nextPages)
            foreach (var item in permitted)
                if (item.Route.PageType.Name == destination && destination != page)
                    return item;
        return null;
    }

    public static string Hint(string page) => page switch
    {
        "HomePage" or "StartPage" or "PromoterDashboardPage" =>
            "Premier démarrage ? Découvrez les étapes adaptées à votre compte, sans modifier vos données.",
        "TeacherHomePage" or "TeacherCurriculumPage" =>
            "Commencez par vérifier vos enseignements et la période. L’absence de cours peut nécessiter une attribution par le secrétariat.",
        "SettingsPage" or "SchoolSettingsPage" =>
            "Vérifiez l’année et la promotion avant de régler l’établissement. Enregistrez seulement après avoir contrôlé les choix.",
        "ItmCatalogImportPage" =>
            "Choisissez le programme officiel de chaque promotion. Les cours existants ne doivent jamais être écrasés.",
        "StudentsPage" or "ReEnrollmentPage" =>
            "Sélectionnez l’année et la promotion, puis vérifiez l’identité avant d’enregistrer le dossier.",
        "TeachingPage" or "CurriculumAssignmentPage" or "TeacherAccountsPage" =>
            "Vérifiez le cours, la promotion et le compte enseignant avant d’attribuer ou modifier un enseignement.",
        "MarksPage" or "LmdMarksPage" or "GradesPage" =>
            "Vérifiez le cours, la période et le maximum avant de confirmer les cotes. Une saisie en attente n’est pas encore reçue.",
        "DeliberationPage" or "EpstDeliberationPage" or "LmdResultsPage" =>
            "Contrôlez les cotes et la promotion avant la clôture. Ne publiez qu’après vérification des résultats.",
        "CashierPage" or "BatchPaymentPage" =>
            "Vérifiez le bénéficiaire, les frais et le total avant d’encaisser. Attendez la confirmation du reçu.",
        "ReceiptsPage" or "CashPage" or "MonthlyPage" or "DebtorsPage" =>
            "Vérifiez la période, les montants et la référence du reçu. Ne répétez pas une opération en attente.",
        "NativeAttendancePage" or "NativePointagePage" or "StaffAttendancePage" =>
            "Vérifiez la zone autorisée et l’heure confirmée. La position n’est demandée que lors du pointage.",
        "DataPage" or "CloudBackupPage" =>
            "Vérifiez la fraîcheur de la sauvegarde et gardez le code de secours hors de l’appareil principal.",
        "ConnectivityPage" or "NetworkHubPage" =>
            "Consultez les envois en attente ou refusés avant de recommencer. Hors connexion, une copie peut ne pas être à jour.",
        _ => "",
    };
}

/// <summary>Une information facultative liée à l'écran actuel : aucune ouverture automatique, aucune mutation métier.</summary>
public sealed class GuidePanelVm : Observable
{
    private readonly ShellViewModel shell;
    private readonly string page;
    private readonly string? scope;
    private readonly SessionDto? account;

    public GuidePanelVm(ShellViewModel shell, Type page)
    {
        this.shell = shell;
        this.page = page.Name;
        account = shell.Session;
        scope = GuidanceState.Scope(account, shell.Api.Server);
        Open = new AsyncCommand(async () =>
        {
            if (!Valid || shell.HasDialog || shell.Current?.GetType().Name != this.page) return;
            // Recalcul des destinations au clic, jamais une ancienne permission ou un ancien compte.
            if (Next is { } item) await item.Route.Open.ExecuteAsync();
            else await shell.Run(() => shell.Open(() => new GuidedUsePage(shell)));
        });
        Dismiss = new RelayCommand(() =>
        {
            if (!Valid || scope is null) return;
            GuidanceState.Local.SetHidden(scope, true);
            Refresh();
        });
    }

    private bool Valid => ReferenceEquals(account, shell.Session) && !shell.IsLocked && account is { MustChangePassword: false } &&
                          !shell.StudentOnly && scope is not null;
    private (GuideDestination Advice, NavItemVm Route)? Next => !Valid ? null :
        GuidancePlan.Next(page, shell.Navigation.SelectMany(group => group.Items), shell.Can);
    public string Title => Next is { } item ? $"Étape conseillée : {item.Route.Label}" : "Guide de démarrage";
    public string Hint => page == "SettingsPage" && !shell.Can(Perm.SettingsWrite)
        ? "Personnalisez l’affichage de cet appareil ; les réglages de l’école restent réservés aux comptes autorisés."
        : GuidancePlan.Hint(page);
    public bool Visible => Valid && shell.Prefs.Tips && Hint.Length > 0 && !GuidanceState.Local.IsHidden(scope);
    public AsyncCommand Open { get; }
    public RelayCommand Dismiss { get; }
    public void Refresh()
    {
        Raise(nameof(Visible));
        Raise(nameof(Title));
    }
}

/// <summary>Guide volontaire. Les boutons réutilisent les destinations du menu courant et revérifient la session.</summary>
public sealed class GuidedUsePage : PageViewModel
{
    private readonly SessionDto? account;
    private readonly string? scope;

    public GuidedUsePage(ShellViewModel shell) : base(shell)
    {
        account = shell.Session;
        scope = GuidanceState.Scope(account, shell.Api.Server);
        ToggleSuggestions = new RelayCommand(() =>
        {
            if (!Valid || scope is null) return;
            if (GuidanceState.Local.IsHidden(scope) || !Shell.Prefs.Tips)
            {
                GuidanceState.Local.SetHidden(scope, false);
                Shell.Prefs.Tips = true;
            }
            else GuidanceState.Local.SetHidden(scope, true);
            Raise(nameof(ToggleLabel));
        });
    }

    private bool Valid => ReferenceEquals(account, Shell.Session) && !Shell.IsLocked &&
                          account is { MustChangePassword: false } && !Shell.StudentOnly;
    public override string Title => "Guide de démarrage";
    public override string Subtitle => "À votre rythme · selon votre rôle";
    public override MaterialIconKind Glyph => MaterialIconKind.HelpCircleOutline;
    public string ToggleLabel => GuidanceState.Local.IsHidden(scope) || !Shell.Prefs.Tips
        ? "Réactiver les conseils" : "Masquer les conseils";
    public RelayCommand ToggleSuggestions { get; }

    public IReadOnlyList<GuideStepVm> Steps => !Valid ? [] :
        GuidancePlan.Build(Shell.Navigation.SelectMany(group => group.Items), Shell.Can)
            .Select(item => new GuideStepVm(item.Advice.Title, item.Advice.Detail, item.Route.Label,
                new AsyncCommand(async () =>
                {
                    if (!Valid || !ReferenceEquals(Shell.Current, this)) return;
                    if (item.Advice.Permission is { } permission && !Shell.Can(permission)) return;
                    var route = Shell.Navigation.SelectMany(group => group.Items)
                        .FirstOrDefault(nav => nav.PageType == item.Route.PageType);
                    if (route is not null) await route.Open.ExecuteAsync();
                }))).ToArray();

    public override void Entered()
    {
        Raise(nameof(Steps));
        Raise(nameof(ToggleLabel));
    }
}
