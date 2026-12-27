using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Scolia.Bureau.Api;
using Scolia.Bureau.Infrastructure;
using Scolia.Bureau.Ribbon;
using Scolia.Bureau.ViewModels;
using Scolia.Bureau.Views;

internal static class PhoneActionRouteChecks
{
    public static void Run(string output, Uri server, string password)
    {
        Platform.IsMobile = true;
        Preferences.MobileLayout = true;
        PhoneLayout.Set(true);
        PlatformTheme.Apply(true);
        Application.Current!.DataTemplates.Add(new ViewLocator());
        var report = new List<string>();
        var failureCount = 0;
        void Check(string label, bool ok)
        {
            var line = (ok ? "OK " : "ÉCHEC ") + label;
            Console.WriteLine(line); report.Add(line);
            if (!ok) failureCount++;
        }
        void Pump()
        {
            for (var i = 0; i < 5; i++)
            {
                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Thread.Sleep(15);
            }
        }
        void Until(Func<bool> ready, int seconds = 8)
        {
            var end = DateTime.UtcNow.AddSeconds(seconds);
            while (!ready() && DateTime.UtcNow < end) Pump();
            Pump();
        }
        void Wait(Task task)
        {
            var end = DateTime.UtcNow.AddSeconds(20);
            while (!task.IsCompleted && DateTime.UtcNow < end) Pump();
            if (!task.IsCompleted) throw new TimeoutException("Action de recette trop longue.");
            task.GetAwaiter().GetResult();
        }
        // Directly invoke the native control's actual click pipeline (RaiseEvent followed by Command);
        // calling the VM command or RaiseEvent alone would miss the regression.
        var clickMethod = typeof(Button).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Avalonia Button.OnClick absent.");
        void Click(Button button)
        {
            clickMethod.Invoke(button, null);
            Pump();
        }
        Type[] homes = [typeof(HomePage), typeof(HomePage), typeof(TeacherHomePage), typeof(PromoterDashboardPage)];
        string[] accounts = ["admin", "comptable", "enseignant", "promoteur"];
        string[] roles = ["Secretariat", "Comptabilite", "Enseignant", "Promoteur"];
        string[][] perms = [
            [Perm.StudentsRead, Perm.StudentsWrite, Perm.AcademicsRead, Perm.AcademicsWrite, Perm.PaymentsRead,
                Perm.PaymentsCreate, Perm.PaymentsCancel, Perm.ReportsRead, Perm.ExpensesWrite, Perm.CashClose,
                Perm.StaffManage, Perm.StaffRead, Perm.DeliberationManage, Perm.SettingsWrite, Perm.UsersManage,
                Perm.BackupManage, Perm.AuditRead],
            [Perm.StudentsRead, Perm.StudentFinanceRead, Perm.PaymentsRead, Perm.PaymentsCreate, Perm.PaymentsCancel, Perm.ReportsRead, Perm.ExpensesWrite, Perm.CashClose, Perm.AuditRead, Perm.StaffRead, Perm.PayrollManage],
            [Perm.MarksEncode, Perm.JuryEncode], [Perm.PilotageRead]
        ];
        for (var index = 0; index < accounts.Length; index++)
        {
            using var api = new ScoliaClient(server);
            var shell = new ShellViewModel(api, new Preferences { Animations = false, Tips = false, LockMinutes = 0 }) { Phone = true, PhoneWidth = 390 };
            var account = accounts[index];
            if (server.Port == 1)
            {
                var session = new SessionDto(Guid.NewGuid(), account, "Compte de recette", roles[index], roles[index], perms[index], false,
                    "École fictive", "Recette", "2026-2027", "FC", "+243", PermissionPolicyVersion: 2);
                typeof(ShellViewModel).GetField("session", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(shell, session);
                shell.RebuildRibbon();
                Wait(shell.Open(() => index switch { 2 => new TeacherHomePage(shell), 3 => new PromoterDashboardPage(shell), _ => new HomePage(shell) }));
            }
            else
            {
                var login = api.LoginAsync(account, password); Wait(login);
                Wait(shell.OpenSessionAsync(login.Result));
                shell.Sync.Stop();
            }
            var frame = new PhoneFrame { DataContext = shell };
            var window = new Window { Width = 390, Height = 844, Content = frame };
            window.Show(); Pump();
            Check(account + " : accueil exact", shell.Current?.GetType() == homes[index]);
            Button? Find(object model, string css) => frame.GetVisualDescendants().OfType<Button>()
                .FirstOrDefault(b => ReferenceEquals(b.DataContext, model) && b.Classes.Contains(css) && b.IsEffectivelyVisible);
            bool EnterBlock(PhoneMenuBlockVm block)
            {
                shell.PhoneMenuOpen = true; Pump();
                var button = Find(block, "phonecategorycard");
                if (button is null) return false;
                Click(button);
                return ReferenceEquals(shell.ActivePhoneMenuBlock, block);
            }
            if (index == 0 && shell.CanAdministerAttendance)
            {
                Wait(shell.OpenAttendanceAdministrationAsync()); Pump();
                Check(account + " : Localisation → rubrique présences", shell.Current is SettingsPage { IsAttendanceAdministration: true, SettingsDetailVisible: true });
                var settingsBlock = shell.PhoneMenuBlocks.Single(b => b.NavigationGroups.Any(g => g.Items.Any(item => item.Label == "Configuration")));
                var settingsGroup = settingsBlock.NavigationGroups.Single(g => g.Items.Any(item => item.Label == "Configuration"));
                var settingsItem = settingsGroup.Items.Single(item => item.Label == "Configuration");
                if (EnterBlock(settingsBlock))
                {
                    if (!settingsGroup.IsExpanded && Find(settingsGroup, "phonecategory") is { } fold) Click(fold);
                    if (Find(settingsItem, "phonerow") is { } target) Click(target);
                }
                Until(() => shell.Current is SettingsPage { MobileCategoriesVisible: true } page && page.SchoolSections.Count == 0, 1);
                Check(account + " : depuis la localisation, Configuration ouvre les catégories de cet appareil",
                    shell.Current is SettingsPage { MobileCategoriesVisible: true } device && device.SchoolSections.Count == 0);
                // Le réglage de localisation doit aussi être trouvable depuis
                // la recherche interne à Configuration (et non une fenêtre Web).
                var localSearch = new SearchViewModel(shell, settingsOnly: true) { Query = "geolocalisation" };
                Wait(localSearch.SearchAsync());
                var location = localSearch.Results.SingleOrDefault(r => r.Title == "Localisation et présences");
                Check(account + " : recherche des réglages trouve localisation native", location is not null);
                location?.Open.Execute(null);
                Until(() => shell.Current is SchoolSettingsPage { IsAttendanceAdministration: true }, 2);
                Check(account + " : recherche ouvre la page école et GPS exacts", shell.Current is SchoolSettingsPage { IsAttendanceAdministration: true });
                var cash = new CashierPage(shell);
                Wait(cash.ConfigureCalendar.ExecuteAsync());
                Check(account + " : calendrier d’encaissement → années scolaires", shell.Current is SchoolSettingsPage { SectionTitle: "Années scolaires" });
                Wait(cash.ConfigurePromotion.ExecuteAsync());
                Check(account + " : promotion d’encaissement → promotions et frais", shell.Current is SchoolSettingsPage { SectionTitle: "Promotions et frais" });
                Wait(shell.Open(() => new HomePage(shell)));
            }
            if (shell.Current is HomePage)
            {
                var cards = ((HomePage)shell.Current).Tools.Select(card => (card.Title, card.ShortTitle)).ToArray();
                foreach (var (title, shortTitle) in cards)
                {
                    Wait(shell.Open(() => new HomePage(shell))); Pump();
                    var home = (HomePage)shell.Current!;
                    var card = home.Tools.Single(c => c.Title == title);
                    if (server.Port == 1 && shortTitle == "Inscrire") continue;
                    var expected = shortTitle switch
                    {
                        "Encaisser" => typeof(CashierPage),
                        "Caisse" => typeof(CashPage),
                        "Dépenses" => typeof(ExpensesPage),
                        "Paiements" => typeof(ReceiptsPage),
                        "Retards" => typeof(DebtorsPage),
                        "Rapports" => typeof(ReportsPage),
                        "Indicateurs" => typeof(DashboardPage),
                        "Présences" => typeof(AttendancePage),
                        "Réception des cotes" => typeof(EncodingProgressPage),
                        "Inscrire" => typeof(FormViewModel),
                        _ when title == shell.StudentTerms.PluralTitle => typeof(StudentsPage),
                        _ => throw new InvalidOperationException("Raccourci non catalogué : " + title)
                    };
                    var button = frame.GetVisualDescendants().OfType<Button>().FirstOrDefault(b =>
                        ReferenceEquals(b.DataContext, card) && b.IsEffectivelyVisible && b.Command is not null);
                    if (button is null) { Check(account + " : raccourci " + title + " accessible", false); continue; }
                    Click(button);
                    Until(() => expected == typeof(FormViewModel) ? shell.Dialog is FormViewModel : shell.Current?.GetType() == expected, 4);
                    var ok = expected == typeof(FormViewModel) ? shell.Dialog is FormViewModel { Title: "Nouvelle inscription" } : shell.Current?.GetType() == expected;
                    Check(account + " : raccourci " + title + " → " + expected.Name, ok);
                    if (shell.Dialog is FormViewModel form) form.Close(false);
                    shell.CloseDialog();
                }
            }
            else if (shell.Current is TeacherHomePage teacher)
            {
                var encode = frame.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Classes.Contains("mobileactionrow")
                    && Avalonia.Automation.AutomationProperties.GetName(b) == "Encoder mes cotes" && b.IsEffectivelyVisible);
                if (encode is null) Check(account + " : raccourci Encoder mes cotes accessible", false);
                else
                {
                    Click(encode);
                    Until(() => shell.Current is MarksPage, 1);
                    Check(account + " : raccourci Encoder mes cotes → MarksPage", shell.Current is MarksPage);
                }
            }
            Type ExpectedPage(string label) => label switch
            {
                "Accueil" => homes[index], "Mon espace" => typeof(TeacherHomePage),
                "Mes cours et cotes" or "Encodage des cotes" => typeof(MarksPage),
                "Tableau de bord" => typeof(DashboardPage), "Rapports et exports" => typeof(ReportsPage),
                "Configuration de l’établissement" => typeof(SchoolSettingsPage),
                "Importer automatiquement les cours" => typeof(ItmCatalogImportPage),
                "Utilisateurs" => typeof(UsersPage), "Réinscriptions" => typeof(ReEnrollmentPage),
                "Cartes d'accès" => typeof(CardsPage), "Cours et notes" => typeof(GradesPage),
                "Résultats" => typeof(ResultsPage), "Présences" => typeof(AttendancePage),
                "Discipline" => typeof(DisciplinePage), "Paiements" => typeof(ReceiptsPage),
                "Encaisser" => typeof(CashierPage), "Encaissement par lot" => typeof(BatchPaymentPage),
                "Suivi mensuel" => typeof(MonthlyPage), "Recouvrement" => typeof(DebtorsPage),
                "Prises en charge" => typeof(SponsorshipsPage), "Caisse" => typeof(CashPage),
                "Dépenses" => typeof(ExpensesPage), "Attribution des cours" => typeof(TeachingPage),
                "Comptes enseignants" => typeof(TeacherAccountsPage), "Paramètres de délibération" => typeof(DeliberationSettingsPage),
                "Codes anonymes" => typeof(AnonymousCodesPage), "Réception des cotes" => typeof(EncodingProgressPage),
                "Délibération et bulletins" => typeof(DeliberationPage), "Personnel et paie" => typeof(StaffPage),
                "Pointage" => typeof(StaffAttendancePage), "Connectivité" => typeof(ConnectivityPage),
                "Configuration" => typeof(SettingsPage), "Sauvegardes" => typeof(DataPage),
                "Sauvegarde en ligne" => typeof(CloudBackupPage), "Journal d'audit" => typeof(AuditPage),
                "Effacement des données" => typeof(EraseDataPage), "Guide de démarrage" => typeof(GuidedUsePage),
                _ when label == shell.StudentTerms.PluralTitle => typeof(StudentsPage),
                _ => throw new InvalidOperationException("Destination sans contrat de recette : " + label)
            };
            void Capture(string name)
            {
                Pump();
                using var image = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(390, 844));
                image.Render(window);
                image.Save(Path.Combine(output, name + ".png"));
            }
            shell.PhoneMenuOpen = true; Pump();
            var pointage = frame.GetVisualDescendants().OfType<Button>().SingleOrDefault(b =>
                b.IsEffectivelyVisible && Avalonia.Automation.AutomationProperties.GetName(b) == "Mon pointage");
            if (pointage is not null) Click(pointage);
            Until(() => shell.Current is NativePointagePage, 1);
            Check(account + " : Mon pointage ouvre seulement la vue native", shell.Current is NativePointagePage && !shell.PhoneMenuOpen);
            var nav = shell.PhoneMenuBlocks.SelectMany(block => block.NavigationGroups
                .SelectMany(group => group.Items.Select(item => (block, group, item)))).ToArray();
            foreach (var (block, group, item) in nav)
            {
                if (!EnterBlock(block)) { Check(account + " : ouvrir " + block.Title, false); continue; }
                if (!group.IsExpanded && Find(group, "phonecategory") is { } fold) Click(fold);
                var button = Find(item, "phonerow");
                if (button is null) { Check(account + " : bouton " + item.Label, false); shell.PhoneMenuOpen = false; continue; }
                var expected = ExpectedPage(item.Label);
                Click(button);
                Until(() => shell.Current?.GetType() == expected && !shell.PhoneMenuOpen, 1);
                var ok = item.PageType == expected && shell.Current?.GetType() == expected && !shell.PhoneMenuOpen;
                Check(account + " : " + item.Label + " → " + expected.Name + " (réel : " + shell.Current?.GetType().Name + ")", ok);
                if (!ok && failureCount < 5) Capture(account + "-echec-" + failureCount);
                if (ok && item.Label is "Rapports et exports" or "Paiements" or "Mes cours et cotes" or "Configuration de l’établissement")
                {
                    if (server.Port != 1) Until(() => shell.Current?.Busy != true, 4);
                    Capture(account + "-" + expected.Name);
                }
                shell.PhoneMenuOpen = false;
            }
            foreach (var tab in shell.PhoneTabs)
            {
                shell.PhoneMenuOpen = true; Pump();
                var button = Find(tab, "phonetab");
                if (button is null) { Check(account + " : onglet " + tab.TabLabel, false); continue; }
                Click(button);
                Until(() => shell.Current?.GetType() == tab.PageType && !shell.PhoneMenuOpen, 1);
                Check(account + " : onglet " + tab.TabLabel + " → " + tab.PageType.Name,
                    shell.Current?.GetType() == tab.PageType && !shell.PhoneMenuOpen);
            }
            var actions = shell.PhoneMenuBlocks.SelectMany(b => b.NavigationGroups.SelectMany(g => g.SupplementalCommands
                    .Select(c => (Block:b, Group:(object)g, Command:c)))
                .Concat(b.ToolGroups.SelectMany(g => g.Commands.Select(c => (Block:b, Group:(object)g, Command:c))))).ToArray();
            Check(account + " : vérification du journal uniquement avec les deux droits exigés par le serveur",
                actions.Any(a => a.Command.Label == "Vérifier le journal") == (shell.Can(Perm.AuditRead) && shell.Can(Perm.UsersManage)));
            var exportFiles = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["Situation (PDF)"] = "situation-par-promotion.pdf", ["Apprenants (Excel)"] = "liste-generale-apprenants.xlsx",
                ["Élèves (Excel)"] = "liste-generale-apprenants.xlsx", ["Étudiants (Excel)"] = "liste-generale-apprenants.xlsx",
                ["Reçus (Excel)"] = "recus.xlsx", ["Reçus (PDF)"] = "recus.pdf",
                ["Débiteurs (Excel)"] = "debiteurs.xlsx", ["Débiteurs (PDF)"] = "debiteurs.pdf",
                ["Modèle d'import"] = "modele-import-scolia.xlsx"
            };
            var openedDocuments = new List<string>();
            var documents = Path.Combine(output, account, "documents");
            Platform.DocumentsFolder = documents;
            Platform.OpenFile = path => openedDocuments.Add(path);
            shell.SaveWorkbookHandler = (name, data, current, _) =>
            {
                if (!current()) return Task.FromResult<string?>(null);
                var saved = Files.Save(data, name); openedDocuments.Add(saved);
                return Task.FromResult<string?>(saved);
            };
            int selectedFiles = 0;
            shell.PickFileHandler = _ => { selectedFiles++; return Task.FromResult<PickedFile?>(null); };
            var offlineActions = new HashSet<string>(["À propos", "Info sur l'application", "Aide et gestes", "Préférences",
                "Effacer des paiements", "Effacer des dossiers", "Personnel et paie", "Pointage", "Importation du classeur"], StringComparer.Ordinal);
            foreach (var (block, group, command) in actions)
            {
                if (server.Port == 1 && !offlineActions.Contains(command.Label)) continue;
                if (!EnterBlock(block)) { Check(account + " : catégorie action " + command.Label, false); continue; }
                if (Find(group, "phonecategory") is { } fold)
                {
                    var expanded = group is NavGroupVm ng ? ng.IsExpanded : ((PhoneToolGroupVm)group).IsExpanded;
                    if (!expanded) Click(fold);
                }
                var button = Find(command, "phonerow");
                if (button is null) { Check(account + " : action " + command.Label, false); shell.PhoneMenuOpen = false; continue; }
                var countBefore = openedDocuments.Count;
                var pickBefore = selectedFiles;
                List<BackupDto>? backupsBefore = null;
                if (command.Label == "Sauvegarder")
                {
                    var load = api.GetAsync<List<BackupDto>>("api/sauvegardes"); Wait(load); backupsBefore = load.Result;
                }
                Click(button);
                bool valid;
                string expected;
                if (exportFiles.TryGetValue(command.Label, out var file))
                {
                    Until(() => openedDocuments.Count > countBefore);
                    expected = file;
                    valid = openedDocuments.Count == countBefore + 1 && Path.GetFileName(openedDocuments[^1]) == file
                        && (file.EndsWith(".pdf", StringComparison.Ordinal) ? File.ReadAllBytes(openedDocuments[^1]).AsSpan(0,4).SequenceEqual("%PDF"u8)
                            : File.ReadAllBytes(openedDocuments[^1]).AsSpan(0,2).SequenceEqual("PK"u8));
                }
                else if (command.Label == "Exporter le classeur")
                {
                    Until(() => openedDocuments.Count > countBefore || shell.Dialog is FormViewModel);
                    // En gestion séparée, confirmer seulement l'export sans paiements (aucune écriture).
                    if (shell.Dialog is FormViewModel { Title: "Classeur sans paiements" } exportForm) exportForm.Submit.Execute(null);
                    Until(() => openedDocuments.Count > countBefore);
                    expected = "classeur Excel réimportable";
                    valid = openedDocuments.Count == countBefore + 1 && Path.GetExtension(openedDocuments[^1]) == ".xlsx"
                        && File.ReadAllBytes(openedDocuments[^1]).AsSpan(0,2).SequenceEqual("PK"u8);
                }
                else if (command.Label == "Importation du classeur")
                {
                    expected = "sélecteur Excel ouvert une seule fois (annulé)";
                    Until(() => selectedFiles > pickBefore, 2);
                    valid = selectedFiles == pickBefore + 1;
                }
                else if (command.Label == "Sauvegarder")
                {
                    expected = "une sauvegarde manuelle vérifiée";
                    Until(() => shell.Notice?.Contains("Sauvegarde créée et vérifiée.", StringComparison.Ordinal) == true);
                    var reload = api.GetAsync<List<BackupDto>>("api/sauvegardes"); Wait(reload);
                    valid = reload.Result.Count(b => b.Name.Contains("-manuelle", StringComparison.Ordinal))
                        == backupsBefore!.Count(b => b.Name.Contains("-manuelle", StringComparison.Ordinal)) + 1;
                }
                else if (command.Label is "Effacer des paiements" or "Effacer des dossiers")
                {
                    expected = command.Label == "Effacer des paiements" ? "écran d’effacement des paiements" : "écran d’effacement des dossiers";
                    Until(() => shell.Current is EraseDataPage, 1);
                    valid = shell.Current is EraseDataPage erase && erase.ErasePayments == (command.Label == "Effacer des paiements");
                    // Ne jamais exécuter ni confirmer l'effacement.
                }
                else if (command.Label is "Personnel et paie" or "Pointage")
                {
                    var type = command.Label == "Pointage" ? typeof(StaffAttendancePage) : typeof(StaffPage);
                    expected = type.Name;
                    Until(() => shell.Current?.GetType() == type, 1);
                    valid = shell.Current?.GetType() == type;
                }
                else
                {
                    Until(() => shell.Dialog is not null || (command.Label == "Préférences" && shell.Current is SettingsPage));
                    var actual = shell.Dialog is FormViewModel form ? form.Title : shell.Dialog?.GetType().Name ?? (shell.Current as SettingsPage)?.SectionTitle ?? shell.Current?.Title;
                    expected = command.Label switch
                    {
                        "À propos" => "AboutViewModel", "Info sur l'application" => "AppInfoViewModel",
                        "Aide et gestes" => "ShortcutsViewModel", "Préférences" => "Thème et couleurs",
                        "Nouvelle année" => "Nouvelle année scolaire", "Nouvel incident" => "Nouvelle décision",
                        "Mon emploi du temps" => "Emploi du temps hebdomadaire",
                        "Vérifier la base" => "Vérification de la base", "Vérifier le journal" => "Vérification du journal",
                        "Nouvelle inscription" or "Nouvelle dépense" or "Nouvelle promotion" or "Nouvel utilisateur"
                            or "Nouveau membre" or "Nouveau cours" or "Nouvelle évaluation" or "Arrêter la caisse"
                            or "Inventaire du matériel" => command.Label,
                        _ => throw new InvalidOperationException("Action sans contrat de recette : " + command.Label)
                    };
                    valid = actual == expected;
                    if (!valid) report.Add("Destination réelle : " + actual);
                }
                Check(account + " : action " + command.Label + " → " + expected, valid && !shell.PhoneMenuOpen);
                if (shell.Dialog is FormViewModel opened) opened.Close(false);
                else shell.CloseDialog();
                shell.PhoneMenuOpen = false; Pump();
            }
            Platform.OpenFile = null;
            Platform.DocumentsFolder = null;
            window.Close(); Pump();
            if (server.Port != 1) Wait(shell.LogoutAsync());
        }
        File.WriteAllLines(Path.Combine(output, "routes.txt"), report);
        Console.WriteLine($"Routes : {report.Count} vérifications, {failureCount} échec(s).");
        if (failureCount > 0) throw new InvalidOperationException("Routes non conformes.");
    }
}
