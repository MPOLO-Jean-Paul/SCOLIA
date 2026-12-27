using Material.Icons;
using Scolia.Bureau.Infrastructure;
using Scolia.Bureau.ViewModels;
using Scolia.Domain.School;
using static Material.Icons.MaterialIconKind;

namespace Scolia.Bureau.Ribbon;

/// <summary>Catalogue du ruban, mêmes onglets, groupes et libellés que l'interface web. Les commandes sans droit sont retirées.</summary>
public static class RibbonCatalog
{
    private const string Blue = "ToneBlue";
    private const string Green = "ToneGreen";
    private const string Orange = "ToneOrange";
    private const string Purple = "TonePurple";
    private const string Red = "ToneRed";
    private const string Neutral = "ToneNeutral";

    /// <summary>
    /// Raccourci de chaque commande, par libellé. Les combinaisons Ctrl+Alt ne sont pas utilisées :
    /// sur un clavier AZERTY, AltGr envoie Ctrl+Alt, ce qui déclencherait une commande en tapant un caractère.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Shortcuts { get; } = new Dictionary<string, string>
    {
        ["Tableau de bord"] = "Ctrl+D",
        ["Barre latérale"] = "Ctrl+B",
        ["Actualiser"] = "F5",
        ["Rechercher"] = "Ctrl+K",
        ["Imprimer"] = "Ctrl+P",
        ["Plein écran"] = "F11",
        ["Apprenants"] = "Ctrl+Shift+A",
        ["Nouvelle inscription"] = "Ctrl+N",
        ["Réinscriptions"] = "Ctrl+Shift+R",
        ["Encaisser"] = "F2",
        ["Journal des reçus"] = "Ctrl+J",
        ["Reçus (Excel)"] = "Alt+E",
        ["Reçus (PDF)"] = "Alt+P",
        ["Recouvrement"] = "Ctrl+R",
        ["Suivi mensuel"] = "Ctrl+Shift+O",
        ["Prises en charge"] = "Ctrl+Shift+S",
        ["Débiteurs (Excel)"] = "Alt+D",
        ["Débiteurs (PDF)"] = "Alt+B",
        ["Caisse"] = "Ctrl+Shift+C",
        ["Dépenses"] = "Ctrl+E",
        ["Nouvelle dépense"] = "Ctrl+Shift+N",
        ["Arrêter la caisse"] = "Ctrl+Shift+Q",
        ["Cours et notes"] = "Ctrl+G",
        ["Résultats"] = "Ctrl+T",
        ["Nouveau cours"] = "Alt+C",
        ["Nouvelle évaluation"] = "Alt+V",
        ["Présences"] = "Ctrl+Shift+P",
        ["Discipline"] = "Ctrl+Shift+I",
        ["Nouvel incident"] = "Alt+I",
        ["Personnel et paie"] = "Ctrl+Shift+M",
        ["Nouveau membre"] = "Alt+M",
        ["Paramètres"] = "Ctrl+OemComma",
        ["Utilisateurs"] = "Ctrl+Shift+U",
        ["Nouvelle promotion"] = "Alt+N",
        ["Nouvelle année"] = "Alt+A",
        ["Nouvel utilisateur"] = "Alt+U",
        ["Sauvegardes"] = "Ctrl+Shift+B",
        ["Rapports et exports"] = "Ctrl+Shift+X",
        ["Situation (PDF)"] = "Alt+Y",
        ["Apprenants (Excel)"] = "Alt+W",
        ["Journal d'audit"] = "Ctrl+Shift+J",
        ["Sauvegarder"] = "Alt+S",
        ["Importer SCOLIA V79"] = "Alt+L",
        ["Mode sombre"] = "Ctrl+Shift+L",
        ["Taille du texte"] = "Alt+T",
        ["Densité compacte"] = "Alt+K",
        ["Barre d'état"] = "Alt+O",
        ["Préférences"] = "Ctrl+Shift+E",
        ["Quadrillage"] = "Alt+G",
        ["Info-bulles"] = "Alt+Q",
        ["Animations"] = "Alt+X",
        ["Réduire le ruban"] = "Ctrl+F1",
        ["Zoom arrière"] = "Ctrl+OemMinus",
        ["Zoom avant"] = "Ctrl+OemPlus",
        ["Zoom 100 %"] = "Ctrl+D0",
        ["Raccourcis clavier"] = "F1",
        ["À propos"] = "Shift+F1",
        ["Vérifier la base"] = "F8",
        ["Vérifier le journal"] = "F7",
        ["Annuler le reçu"] = "Ctrl+Shift+Delete",
        ["Vérifier en ligne"] = "Ctrl+Shift+V",
        ["Modifier"] = "F4",
        ["Relevé de compte"] = "Alt+R",
        ["Liste des apprenants"] = "Ctrl+Shift+F",
    };

    public static List<RibbonTabVm> Build(ShellViewModel shell)
    {
        // Le moteur de cours et de délibération ITM ne concerne que les ITM/IM ; les écoles et les
        // universités ont leurs propres écrans de résultats, de délibération et de règlement.
        var type = shell.Session?.InstitutionType;
        var university = type == InstitutionProfiles.SuperieurLmd;
        var school = InstitutionProfiles.UsesSchoolCycles(type);
        var graded = school && type != InstitutionProfiles.Maternelle;
        var itm = !school && !university;
        var tabs = new List<RibbonTabVm>
        {
            new("accueil", "Accueil",
            [
                Group("Rechercher",
                    Large(shell, "Rechercher", Magnify, $"Recherche globale : {shell.StudentTerms.Plural}, reçus, pages et commandes.", () => { shell.FindInHeader(); return Task.CompletedTask; }, Blue)),
                Group("Page",
                    Large(shell, "Actualiser", Refresh, "Recharge les données affichées depuis le serveur.", () => shell.Reload(), Blue),
                    Large(shell, "Imprimer", Printer, "Imprime le document de la page affichée.", () => shell.Current?.PrintAsync() ?? Task.CompletedTask, Blue),
                    Platform.IsMobile ? null : Small(shell, "Plein écran", Fullscreen, "Affiche SCOLIA sans bordures de fenêtre.", () => { shell.ToggleFullscreen(); return Task.CompletedTask; }, Neutral, toggle: true, isOn: () => shell.IsFullscreen)),
                ..RecentsGroups(shell),
            ]),
            new("secretariat", "Secrétariat",
            [
                Group(shell.StudentTerms.PluralTitle,
                    Large(shell, shell.StudentTerms.PluralTitle, FeatureVisuals.ForPage<StudentsPage>(), $"Liste, recherche et fiches des {shell.StudentTerms.Plural}.", () => shell.Open(() => new StudentsPage(shell)), Blue, perm: Perm.StudentsRead, shortcut: Shortcuts["Apprenants"]),
                    Large(shell, "Nouvelle inscription", AccountPlusOutline, $"Inscrit {shell.StudentTerms.Indefinite}. Le matricule est attribué automatiquement.", () => StudentForms.CreateAsync(shell), Green, perm: Perm.StudentsWrite),
                    Small(shell, "Réinscriptions", FeatureVisuals.ForPage<ReEnrollmentPage>(), $"Reconduit les {shell.StudentTerms.Plural} vers la promotion suivante.", () => shell.Open(() => new ReEnrollmentPage(shell)), Neutral, perm: Perm.StudentsWrite)),
            ]),
            new("finances", "Finances",
            [
                Group("Encaissement",
                    Large(shell, "Encaisser", FeatureVisuals.ForPage<CashierPage>(), "Encaisse un versement : il est réparti sur les échéances et numéroté.", () => shell.Open(() => new CashierPage(shell)), Green, perm: Perm.PaymentsCreate),
                    Large(shell, "Encaissement par lot", FeatureVisuals.ForPage<BatchPaymentPage>(), $"Plusieurs {shell.StudentTerms.Plural} et plusieurs mois en une opération : un reçu numéroté par {shell.StudentTerms.Singular}.", () => shell.Open(() => new BatchPaymentPage(shell)), Green, perm: Perm.PaymentsCreate),
                    Large(shell, "Journal des reçus", FeatureVisuals.ForPage<ReceiptsPage>(), "Tous les reçus, leur statut et les annulations motivées.", () => shell.Open(() => new ReceiptsPage(shell)), Neutral, perm: Perm.PaymentsRead)),
                Group("Suivi",
                    Large(shell, "Suivi mensuel", FeatureVisuals.ForPage<MonthlyPage>(), "Qui a payé le mois choisi, par promotion ou pour tout l'établissement.", () => shell.Open(() => new MonthlyPage(shell)), Blue, perm: Perm.ReportsRead),
                    Large(shell, "Recouvrement", FeatureVisuals.ForPage<DebtorsPage>(), "Retards classés par ancienneté, avec rappels WhatsApp et SMS.", () => shell.Open(() => new DebtorsPage(shell)), Orange, perm: Perm.ReportsRead),
                    Small(shell, "Prises en charge", FeatureVisuals.ForPage<SponsorshipsPage>(), "Bourses, sponsors et exonérations de l'année.", () => shell.Open(() => new SponsorshipsPage(shell)), Neutral, perm: Perm.PaymentsRead)),
                Group("Caisse",
                    Large(shell, "Caisse", FeatureVisuals.ForPage<CashPage>(), "Mouvements de la période et situation de la caisse.", () => shell.Open(() => new CashPage(shell)), Green, perm: Perm.PaymentsRead),
                    Large(shell, "Dépenses", FeatureVisuals.ForPage<ExpensesPage>(), "Sorties de caisse et de banque, numérotées et justifiées.", () => shell.Open(() => new ExpensesPage(shell)), Red, perm: Perm.PaymentsRead),
                    Small(shell, "Inventaire du matériel", Archive, "Consulte les stocks et gère les mouvements selon vos droits.", () => InventoryDialog.OpenAsync(shell), Neutral, perm: Perm.PaymentsRead),
                    Small(shell, "Nouvelle dépense", WalletPlusOutline, "Ouvre le formulaire d'une nouvelle dépense.", () => ExpensesPage.NewExpenseAsync(shell), Neutral, perm: Perm.ExpensesWrite),
                    Small(shell, "Arrêter la caisse", LockOutline, "Compte les espèces et verrouille la période.", () => CashPage.ClosingAsync(shell), Neutral, perm: Perm.CashClose)),
            ]),
            new("scolarite", "Scolarité",
            [
                itm ? Group("Cours",
                    Large(shell, "Cours et notes", FeatureVisuals.ForPage<GradesPage>(), "Cours, évaluations et saisie des notes.", () => shell.Open(() => new GradesPage(shell)), Purple, perm: Perm.AcademicsRead),
                    Large(shell, "Résultats", FeatureVisuals.ForPage<ResultsPage>(), "Moyennes, rangs, décisions et bulletins PDF.", () => shell.Open(() => new ResultsPage(shell)), Purple, perm: Perm.AcademicsRead),
                    Small(shell, "Nouveau cours", FileDocumentPlusOutline, "Crée un cours dans la promotion choisie.", () => GradesPage.NewCourseAsync(shell), Neutral, perm: Perm.AcademicsWrite),
                    Small(shell, "Nouvelle évaluation", ClipboardPlusOutline, "Crée une évaluation pour un cours.", () => GradesPage.NewAssessmentAsync(shell), Neutral, perm: Perm.AcademicsWrite))
                : graded ? Group("Résultats",
                    Large(shell, "Résultats et bulletins", FeatureVisuals.ForPage<EpstResultsPage>(), "Points, totaux, pourcentages, place et bulletins officiels de la classe.", () => shell.Open(() => new EpstResultsPage(shell)), Purple, perm: Perm.AcademicsRead),
                    Large(shell, "Délibération", FeatureVisuals.ForPage<EpstDeliberationPage>(), "Décisions de fin d'année, jury, repêchage et procès-verbal.", () => shell.Open(() => new EpstDeliberationPage(shell)), Red, perm: Perm.AcademicsRead),
                    Small(shell, "Examens nationaux", FeatureVisuals.ForPage<NationalExamsPage>(), "Candidats à l'ENAFEP, à la fin du CTEB et à l'Examen d'État.", () => shell.Open(() => new NationalExamsPage(shell)), Neutral, perm: Perm.AcademicsRead))
                : university ? Group("Résultats",
                    Large(shell, "Notes des EC", FeatureVisuals.ForPage<LmdMarksPage>(), "Saisie des notes de chaque élément constitutif, par session.", () => shell.Open(() => new LmdMarksPage(shell)), Purple, perm: Perm.AcademicsRead),
                    Large(shell, "Délibération LMD", FeatureVisuals.ForPage<LmdResultsPage>(), "S1 partiel, première et deuxième session, relevés et procès-verbal.", () => shell.Open(() => new LmdResultsPage(shell)), Red, perm: Perm.AcademicsRead),
                    Small(shell, "Dettes académiques", FeatureVisuals.ForPage<LmdDebtsPage>(), "UE reportées et leur apurement.", () => shell.Open(() => new LmdDebtsPage(shell)), Neutral, perm: Perm.AcademicsRead))
                : Group("Résultats"),
                Group("Vie de classe",
                    Large(shell, "Présences", FeatureVisuals.ForPage<AttendancePage>(), "Appel quotidien par promotion et taux d'assiduité.", () => shell.Open(() => new AttendancePage(shell)), Blue, perm: Perm.AcademicsRead),
                    Large(shell, "Discipline", FeatureVisuals.ForPage<DisciplinePage>(), "Incidents, sanctions et suivi du comportement.", () => shell.Open(() => new DisciplinePage(shell)), Red, perm: Perm.AcademicsRead),
                    Small(shell, "Nouvel incident", AlertPlusOutline, "Signale un incident de discipline.", () => DisciplinePage.NewDecisionAsync(shell), Neutral, perm: Perm.AcademicsWrite))
            ]),
            // Gestion des délibérations : tout ce qui va avec, dans l'ordre du travail.
            itm ? new("deliberation", "Délibérations",
            [
                Group("Enseignants et cours",
                    Large(shell, "Attribution des cours", FeatureVisuals.ForPage<TeachingPage>(), "Cours de chaque promotion (maxima, pondération, semestre) et leur enseignant.", () => shell.Open(() => new TeachingPage(shell)), Orange, perm: Perm.AcademicsRead),
                    Large(shell, "Comptes enseignants", FeatureVisuals.ForPage<TeacherAccountsPage>(), "Crée l'enseignant, son identifiant et son code provisoire ; privilège jury.", () => shell.Open(() => new TeacherAccountsPage(shell)), Blue, perm: Perm.UsersManage)),
                Group("Préparation",
                    Large(shell, "Paramètres de délibération", FeatureVisuals.ForPage<DeliberationSettingsPage>(), "Encodage des enseignants, règles, autorités et épreuves du jury, rangés par blocs.", () => shell.Open(() => new DeliberationSettingsPage(shell)), Orange, perm: Perm.DeliberationManage),
                    Small(shell, "Codes anonymes", FeatureVisuals.ForPage<AnonymousCodesPage>(), $"Importe les {shell.StudentTerms.Plural} inscrits et leur attribue un code officiel.", () => shell.Open(() => new AnonymousCodesPage(shell)), Neutral, perm: Perm.DeliberationManage)),
                Group("Encodage",
                    Large(shell, "Encodage des cotes", FeatureVisuals.ForPage<MarksPage>(), "Cotes du S1, du S2 et moyennes d'appui, par feuille ou par code anonyme.", () => shell.Open(() => new MarksPage(shell)), Purple, perm: Perm.AcademicsRead),
                    Small(shell, "Réception des cotes", FeatureVisuals.ForPage<EncodingProgressPage>(), "Vérifier les cotes enregistrées et officiellement remises ; ouvrir une feuille exacte.", () => shell.Open(() => new EncodingProgressPage(shell)), Neutral, perm: Perm.AcademicsRead)),
                Group("Jury",
                    Large(shell, "Délibération", FeatureVisuals.ForPage<DeliberationPage>(), "Résultats par semestre et jury annuel, décisions motivées, clôture et procès-verbal.", () => shell.Open(() => new DeliberationPage(shell)), Red, perm: Perm.AcademicsRead)),
            ])
            : new("deliberation", "Délibérations",
            [
                Group("Préparation",
                    Large(shell, "Règlement pédagogique", FeatureVisuals.ForPage<RegulationPage>(), "Seuils, repêchage, compensation et dettes de l'année : à valider avant tout document officiel.", () => shell.Open(() => new RegulationPage(shell)), Orange, perm: Perm.AcademicsRead),
                    Small(shell, "Comptes enseignants", FeatureVisuals.ForPage<TeacherAccountsPage>(), "Crée l'enseignant, son identifiant et son code provisoire.", () => shell.Open(() => new TeacherAccountsPage(shell)), Neutral, perm: Perm.UsersManage)),
            ]),
            // Espace enseignant : son accueil et ses feuilles, rien d'autre.
            !itm ? new("enseignant", "Mon espace",
            [
                Group("Espace enseignant",
                    Large(shell, "Mes branches et notes", FeatureVisuals.ForPage<TeacherCurriculumPage>(), "Mes branches ou mes EC : saisir les notes de mes élèves ou étudiants.", () => shell.Open(() => new TeacherCurriculumPage(shell)), Purple, perm: Perm.MarksEncode)),
            ])
            : new("enseignant", "Mon espace",
            [
                Group("Espace enseignant",
                    Large(shell, "Mon espace", FeatureVisuals.ForPage<TeacherHomePage>(), "Mes cours, leur avancement, les annonces et les règles de l'encodage.", () => shell.Open(() => new TeacherHomePage(shell)), Purple, perm: Perm.MarksEncode),
                    Large(shell, "Mes cours et cotes", FeatureVisuals.ForPage<MarksPage>(), "Feuilles anonymes de mes cours : encoder, reprendre un fichier, remettre.", () => shell.Open(() => new MarksPage(shell)), Purple, perm: Perm.MarksEncode),
                    shell.TeacherOnly ? Small(shell, "Mon emploi du temps", CalendarRange, "Consulte les créneaux de mes cours.", () => WeeklyTimetableDialog.OpenAsync(shell), Neutral, perm: Perm.MarksEncode) : null),
            ]),
            new("personnel", "Personnel",
            [
                Group("Personnel",
                    Large(shell, "Personnel et paie", FeatureVisuals.ForPage<StaffPage>(), "Dossiers du personnel, bulletins mensuels et paiement des salaires selon vos droits.", () => shell.Open(() => new StaffPage(shell)), Neutral, perm: Perm.StaffRead),
                    Large(shell, "Pointage", FeatureVisuals.ForPage<StaffAttendancePage>(), "Entrées et sorties du personnel, retards et bilan pour la paie.", () => shell.Open(() => new StaffAttendancePage(shell)), Neutral, perm: Perm.StaffRead),
                    Small(shell, "Nouveau membre", AccountTieOutline, "Ajoute un membre du personnel.", () => StaffPage.NewMemberAsync(shell), Neutral, perm: Perm.StaffManage))
            ]),
            new("pilotage", "Pilotage",
            [
                Group("Pilotage",
                    Large(shell, "Tableau de bord", FeatureVisuals.ForPage<DashboardPage>(), "Journée en cours, indicateurs de l'année, recettes et retards de paiement.", () => shell.Open(() => new DashboardPage(shell)), Blue, perm: Perm.ReportsRead),
                    Large(shell, "Rapports et exports", FeatureVisuals.ForPage<ReportsPage>(), "Tous les documents de SCOLIA en PDF ou en Excel, au même endroit.", () => shell.Open(() => new ReportsPage(shell)), Blue, perm: Perm.ReportsRead)),
                Group("Exports rapides",
                    Small(shell, "Situation (PDF)", FilePdfBox, "Situation financière de chaque promotion, en PDF.", () => shell.Download("api/rapports/promotions/export?format=pdf", "situation-par-promotion.pdf"), Neutral, perm: Perm.ReportsRead),
                    Small(shell, $"{shell.StudentTerms.PluralTitle} (Excel)", AccountGroupOutline, $"Liste générale des {shell.StudentTerms.Plural} de l'année avec leur solde.", () => shell.Download("api/rapports/apprenants/export?format=xlsx", "liste-generale-apprenants.xlsx"), Neutral, perm: Perm.ReportsRead, shortcut: Shortcuts["Apprenants (Excel)"]),
                    Small(shell, "Reçus (Excel)", ReceiptTextOutline, "Exporte tous les reçus dans un classeur Excel.", () => shell.Download("api/paiements/export?format=xlsx", "recus.xlsx"), Neutral, perm: Perm.PaymentsRead),
                    Small(shell, "Reçus (PDF)", ReceiptText, "Exporte la liste des reçus au format PDF.", () => shell.Download("api/paiements/export?format=pdf", "recus.pdf"), Neutral, perm: Perm.PaymentsRead),
                    Small(shell, "Débiteurs (Excel)", ChartBar, "Exporte la liste des retards de paiement dans Excel.", () => shell.Download("api/rapports/debiteurs/export?format=xlsx", "debiteurs.xlsx"), Neutral, perm: Perm.ReportsRead),
                    Small(shell, "Débiteurs (PDF)", AlertCircleOutline, "Exporte la liste des retards de paiement en PDF.", () => shell.Download("api/rapports/debiteurs/export?format=pdf", "debiteurs.pdf"), Neutral, perm: Perm.ReportsRead))
            ]),
            new("donnees", "Données",
            [
                Group("Sauvegardes",
                    Large(shell, "Sauvegardes", FeatureVisuals.ForPage<DataPage>(), "Sauvegardes vérifiées, téléchargement et restauration.", () => shell.Open(() => new DataPage(shell)), Green, perm: Perm.BackupManage),
                    Large(shell, "Sauvegarde en ligne", FeatureVisuals.ForPage<CloudBackupPage>(), "Copie chiffrée automatique vers la console JP-Services et reprise des opérations faites pendant une coupure.", () => shell.Open(() => new CloudBackupPage(shell)), Blue, perm: Perm.BackupManage),
                    Small(shell, "Sauvegarder", ContentSaveOutline, "Crée tout de suite une sauvegarde vérifiée.", () => DataPage.BackupNowAsync(shell), Neutral, perm: Perm.BackupManage),
                    Small(shell, "Exporter le classeur", FileExcelOutline, "Télécharge le registre réimportable de l’année scolaire courante.", () => DataPage.ExportRegistryAsync(shell), Neutral, perm: Perm.SettingsWrite),
                    Small(shell, "Importation du classeur", Upload, "Importe les listes nominatives, promotions et, s’ils existent, les paiements d’un classeur Excel.", () => DataPage.ImportAsync(shell), Neutral, perm: Perm.SettingsWrite),
                    Small(shell, "Modèle d'import", FileExcelOutline, "Classeur vide à remplir pour reprendre des données tenues dans un autre fichier Excel.", () => DataPage.TemplateAsync(shell), Neutral, perm: Perm.SettingsWrite)),
                Group("Contrôle",
                    Large(shell, "Journal d'audit", FeatureVisuals.ForPage<AuditPage>(), "Qui a fait quoi, et vérification de la chaîne d'empreintes.", () => shell.Open(() => new AuditPage(shell)), Neutral, perm: Perm.AuditRead),
                    Small(shell, "Vérifier la base", DatabaseCheckOutline, "Contrôle d'intégrité de la base de données.", () => DataPage.CheckDatabaseAsync(shell), Neutral, perm: Perm.BackupManage),
                    !shell.Can(Perm.AuditRead) ? null : Small(shell, "Vérifier le journal", ShieldCheckOutline, "Contrôle de la chaîne d'empreintes du journal d'audit.", () => AuditPage.VerifyAsync(shell), Neutral, perm: Perm.UsersManage)),
                Group("Effacement",
                    !shell.Can(Perm.PaymentsCancel) ? null : Small(shell, "Effacer des paiements", FeatureVisuals.ForPage<EraseDataPage>(), $"Efface les reçus et paiements des {shell.StudentTerms.Plural} cochés ou de tous. Les dossiers restent. Mot de passe, récapitulatif et sauvegarde automatique avant.", () => shell.Open(() => new EraseDataPage(shell, payments: true)), Red, perm: Perm.BackupManage),
                    !shell.Can(Perm.StudentsWrite) ? null : Small(shell, "Effacer des dossiers", FeatureVisuals.ForPage<EraseDataPage>(), $"Efface les dossiers des {shell.StudentTerms.Plural} cochés ou de tous, avec leur historique. Mot de passe, récapitulatif et sauvegarde automatique avant.", () => shell.Open(() => new EraseDataPage(shell, payments: false)), Red, perm: Perm.BackupManage)),
            ]),
            new("parametres", "Paramètres",
            [
                Group("Établissement",
                    Large(shell, "Configuration", FeatureVisuals.ForPage<SettingsPage>(), "Réglages de cet appareil.", () => shell.Open(() => new SettingsPage(shell, deviceOnly: true)), Neutral),
                    Large(shell, "Configuration de l’établissement", MaterialIconKind.OfficeBuilding, "Établissement, années scolaires, sections et promotions.", () => shell.Open(() => new SchoolSettingsPage(shell)), Blue, perm: Perm.SettingsWrite),
                    ItmCatalogImportPage.CanAccess(shell) ? Large(shell, "Importer automatiquement les cours", MaterialIconKind.FileImportOutline, "Associer les promotions existantes au catalogue officiel APC/APO.", () => shell.Open(() => new ItmCatalogImportPage(shell)), Blue, perm: Perm.SettingsWrite) : null,
                    Large(shell, "Utilisateurs", FeatureVisuals.ForPage<UsersPage>(), "Comptes nominatifs, rôles et mots de passe provisoires.", () => shell.Open(() => new UsersPage(shell)), Neutral, perm: Perm.UsersManage),
                    Small(shell, "Nouvelle promotion", School, "Crée une promotion avec ses frais.", () => SettingsPage.NewPromotionAsync(shell), Neutral, perm: Perm.SettingsWrite),
                    Small(shell, "Nouvelle année", CalendarPlus, "Prépare une nouvelle année scolaire.", () => SettingsPage.NewYearAsync(shell), Neutral, perm: Perm.SettingsWrite),
                    Small(shell, "Nouvel utilisateur", AccountKeyOutline, "Crée un compte nominatif.", () => UsersPage.NewUserAsync(shell), Neutral, perm: Perm.UsersManage)),
                // Téléphone : chaque réglage ouvre ses choix (thème, couleur, police et taille), au lieu de basculer d'un coup.
                Platform.IsMobile ? Group("Apparence",
                    Large(shell, "Thème", ThemeLightDark, "Système, clair ou sombre.", () => { shell.ShowThemeSheet(); return Task.CompletedTask; }, Blue),
                    Small(shell, "Couleur d'accent", Palette, "Couleur des boutons, de la sélection et des liens.", () => { shell.ShowAccentSheet(); return Task.CompletedTask; }, Purple),
                    Small(shell, "Police et taille du texte", FormatFont, "Police, taille, interligne et espace entre les contenus, avec un aperçu.", () => { shell.ShowTextSettings(); return Task.CompletedTask; }, Orange),
                    Small(shell, "Préférences", Tune, "Tous les réglages de cet appareil : thème, couleurs, police, animations et sons.", () => PreferencesDialog.ShowAsync(shell), Neutral)) :
                Group("Apparence",
                    Large(shell, "Mode sombre", WeatherNight, "Bascule entre le thème clair et le thème sombre.", () => { shell.Prefs.IsDark = !shell.Prefs.IsDark; return Task.CompletedTask; }, Blue, toggle: true, isOn: () => shell.Prefs.IsDark),
                    Small(shell, "Taille du texte", FormatSize, "Fait défiler les tailles : petite, normale, grande, très grande.", () => { CycleTextSize(shell); return Task.CompletedTask; }, Neutral),
                    Small(shell, "Densité compacte", FormatLineSpacing, "Lignes et boutons plus serrés, pour afficher davantage de données.", () => { shell.Prefs.Compact = !shell.Prefs.Compact; return Task.CompletedTask; }, Neutral, toggle: true, isOn: () => shell.Prefs.Compact),
                    Small(shell, "Barre d'état", ViewDashboardOutline, "Affiche la barre du bas : statut, serveur et zoom.", () => { shell.Prefs.StatusBar = !shell.Prefs.StatusBar; return Task.CompletedTask; }, Neutral, toggle: true, isOn: () => shell.Prefs.StatusBar),
                    Small(shell, "Préférences", Tune, "Ouvre Paramètres, réglages de ce poste : thème, couleurs, police, fenêtres, animations et sons.", () => PreferencesDialog.ShowAsync(shell), Neutral)),
                Group("Affichage",
                    Small(shell, "Quadrillage", Grid, "Affiche les lignes entre les colonnes des tableaux.", () => { shell.Prefs.Grid = !shell.Prefs.Grid; return Task.CompletedTask; }, Neutral, toggle: true, isOn: () => shell.Prefs.Grid),
                    Small(shell, "Info-bulles", InformationOutline, "Affiche la description des commandes au survol.", () => { shell.Prefs.Tips = !shell.Prefs.Tips; return Task.CompletedTask; }, Neutral, toggle: true, isOn: () => shell.Prefs.Tips),
                    Small(shell, "Animations", AutoFix, "Désactive les transitions de l'interface.", () => { shell.Prefs.Animations = !shell.Prefs.Animations; return Task.CompletedTask; }, Neutral, toggle: true, isOn: () => shell.Prefs.Animations),
                    Small(shell, "Barre latérale", DockLeft, "Affiche ou masque la navigation à gauche.", () => { shell.ToggleSidebar(); return Task.CompletedTask; }, Neutral, toggle: true, isOn: () => shell.SidebarShown),
                    Small(shell, "Réduire le ruban", ChevronUp, "Masque les commandes et ne garde que les onglets.", () => { shell.Prefs.RibbonCollapsed = !shell.Prefs.RibbonCollapsed; return Task.CompletedTask; }, Neutral, toggle: true, isOn: () => shell.Prefs.RibbonCollapsed)),
                Group("Zoom",
                    Small(shell, "Zoom arrière", MagnifyMinus, "Réduit la taille de l'interface.", () => { shell.Prefs.Scale -= 0.1; return Task.CompletedTask; }, Neutral),
                    Small(shell, "Zoom avant", MagnifyPlus, "Agrandit la taille de l'interface.", () => { shell.Prefs.Scale += 0.1; return Task.CompletedTask; }, Neutral),
                    Small(shell, "Zoom 100 %", Restore, "Rétablit la taille normale.", () => { shell.Prefs.Scale = 1.0; return Task.CompletedTask; }, Neutral)),
            ]),
            new("aide", "Aide",
            [
                Group("Aide",
                    Large(shell, "Raccourcis clavier", Keyboard, "Liste des raccourcis clavier de SCOLIA.", () => ShortcutsDialog.ShowAsync(shell), Blue),
                    Large(shell, "À propos", Information, "Version de SCOLIA Pro et conditions d'utilisation.", () => AboutDialog.ShowAsync(shell), Neutral),
                    Large(shell, "Info sur l'application", BookOpenPageVariantOutline, "Catalogue du fonctionnement général de SCOLIA, module par module.", () => { shell.ShowAppInfo(); return Task.CompletedTask; }, Blue)),
            ]),
        };

        tabs.Insert(0, new RibbonTabVm("fichier", "Fichier", []));
        if (shell.Current is ReceiptDetailPage receipt) tabs.Add(ReceiptContext(shell, receipt));
        if (shell.Current is StudentDetailPage student) tabs.Add(StudentContext(shell, student));

        // Un groupe dont aucune commande n'est permise disparaît ; un onglet sans groupe aussi
        // (l'onglet « Délibérations » pour un enseignant, « Mon espace » pour le secrétariat).
        return tabs
            .Select(t => t.IsFile || t.IsContext || t.Groups.All(g => g.Commands.Count > 0)
                ? t : new RibbonTabVm(t.Id, t.Title, t.Groups.Where(g => g.Commands.Count > 0).ToList()))
            .Where(t => t.Id == "fichier" || t.Groups.Count > 0).ToList();
    }

    private static RibbonGroupVm Group(string title, params RibbonCommandVm?[] commands) =>
        new(title, commands.Where(c => c is not null).Cast<RibbonCommandVm>().ToList());

    private static RibbonGroupVm RecentsGroup(ShellViewModel shell)
    {
        // Quatre écrans au plus : le groupe reste sur une ligne, sans défilement du ruban.
        var items = shell.Recents.Take(4)
            .Select(r => new RibbonCommandVm(r.Label, Clock, $"Ouvrir {r.Label}.", new AsyncCommand(() => shell.Open(r.Open)), false, Neutral))
            .ToList();
        return new RibbonGroupVm("Récents", items);
    }

    private static IEnumerable<RibbonGroupVm> RecentsGroups(ShellViewModel shell) => shell.Recents.Count == 0 ? [] : [RecentsGroup(shell)];

    private static RibbonCommandVm? Large(ShellViewModel shell, string label, MaterialIconKind icon, string tip, Func<Task> action, string tone,
        string? perm = null, bool toggle = false, Func<bool>? isOn = null, string? shortcut = null) =>
        Make(shell, label, icon, tip, action, tone, true, perm, toggle, isOn, shortcut);

    private static RibbonCommandVm? Small(ShellViewModel shell, string label, MaterialIconKind icon, string tip, Func<Task> action, string tone,
        string? perm = null, bool toggle = false, Func<bool>? isOn = null, string? shortcut = null) =>
        Make(shell, label, icon, tip, action, tone, false, perm, toggle, isOn, shortcut);

    private static RibbonCommandVm? Make(ShellViewModel shell, string label, MaterialIconKind icon, string tip, Func<Task> action, string tone,
        bool large, string? perm, bool toggle, Func<bool>? isOn, string? shortcut)
    {
        if (perm is not null && !shell.Can(perm)) return null;
        var command = new AsyncCommand(() => shell.Run(action));
        var vm = new RibbonCommandVm(label, icon, shell.Prefs.Tips ? tip : string.Empty, command, large, FeatureVisuals.CommandTone(label, tone), toggle, shortcut ?? Shortcuts.GetValueOrDefault(label));
        if (isOn is not null) vm.IsOn = isOn();
        return vm;
    }

    private static RibbonTabVm ReceiptContext(ShellViewModel shell, ReceiptDetailPage receipt)
    {
        var groups = new List<RibbonGroupVm>
        {
            Group("Reçu",
                Large(shell, "Imprimer", Printer, "Ouvre le reçu au format PDF A5, avec son QR de vérification.", () => receipt.PrintAsync(), Blue),
                Large(shell, "Annuler le reçu", Cancel, "Annule le reçu avec un motif. Un reçu n'est jamais supprimé.", () => receipt.CancelAsync(), Red, perm: Perm.PaymentsCancel),
                Small(shell, "Vérifier en ligne", ShieldCheckOutline, "Ouvre la page publique de vérification du reçu.", () => { receipt.OpenVerification(); return Task.CompletedTask; }, Neutral),
                Small(shell, "Journal des reçus", FeatureVisuals.ForPage<ReceiptsPage>(), "Retour à la liste des reçus.", () => shell.Open(() => new ReceiptsPage(shell)), Neutral)),
        };
        return new RibbonTabVm("outils-recu", "Reçu", groups, "Outils du reçu", Orange);
    }

    private static RibbonTabVm StudentContext(ShellViewModel shell, StudentDetailPage student)
    {
        var groups = new List<RibbonGroupVm>
        {
            Group("Encaissement",
                Large(shell, "Encaisser", FeatureVisuals.ForPage<CashierPage>(), $"Encaisse un versement pour cet {shell.StudentTerms.Singular}.", () => shell.Open(() => new CashierPage(shell, student.StudentId)), Green, perm: Perm.PaymentsCreate)),
            Group("Dossier",
                Large(shell, "Modifier", Pencil, $"Modifie l'identité de {shell.StudentTerms.Elided}.", () => student.EditAsync(), Blue, perm: Perm.StudentsWrite),
                Small(shell, "Relevé de compte", FileDocumentOutline, "Relevé PDF des frais et des paiements.", () => student.StatementAsync(), Neutral, perm: Perm.PaymentsRead),
                Small(shell, $"Liste des {shell.StudentTerms.Plural}", FeatureVisuals.ForPage<StudentsPage>(), "Retour à la liste.", () => shell.Open(() => new StudentsPage(shell)), Neutral, shortcut: Shortcuts["Liste des apprenants"])),
        };
        return new RibbonTabVm("outils-apprenant", shell.StudentTerms.SingularTitle, groups, $"Outils de {shell.StudentTerms.Elided}", Purple);
    }

    private static void CycleTextSize(ShellViewModel shell)
    {
        var sizes = Preferences.TextSizes.Select(s => double.Parse(s.Value, System.Globalization.CultureInfo.InvariantCulture)).ToList();
        var next = sizes.FindIndex(s => Math.Abs(s - shell.Prefs.Scale) < 0.01);
        shell.Prefs.Scale = sizes[(next + 1) % sizes.Count];
    }
}

/// <summary>Permissions attendues par les commandes, identiques à celles du serveur.</summary>
public static class Perm
{
    public const string StudentsRead = "apprenants.lire";
    public const string StudentsWrite = "apprenants.ecrire";
    public const string StudentFinanceRead = "apprenants.situation-financiere";
    public const string PaymentsRead = "paiements.lire";
    public const string PaymentsCreate = "paiements.encaisser";
    public const string PaymentsCancel = "paiements.annuler";
    public const string ExpensesWrite = "depenses.ecrire";
    public const string CashClose = "caisse.arreter";
    public const string ReportsRead = "rapports.lire";
    public const string PilotageRead = "pilotage.lire";
    public const string SettingsWrite = "parametres.ecrire";
    public const string UsersManage = "utilisateurs.gerer";
    public const string AuditRead = "audit.lire";
    public const string BackupManage = "sauvegardes.gerer";
    public const string AcademicsWrite = "scolarite.ecrire";
    public const string DisciplineCancel = "discipline.annuler";
    public const string AcademicsRead = "scolarite.lire";
    public const string StaffManage = "personnel.gerer";
    public const string StaffRead = "personnel.lire";
    public const string PayrollManage = "paie.gerer";
    public const string SponsorshipManage = "prises-en-charge.gerer";
    public const string DeliberationManage = "deliberation.gerer";
    /// <summary>Compte enseignant : encodage et remise des cotes de ses seuls cours, par code anonyme.</summary>
    public const string MarksEncode = "cotes.encoder";
    /// <summary>Privilège jury : encodage des épreuves du jury de toutes les promotions.</summary>
    public const string JuryEncode = "jury.encoder";
    /// <summary>Compte étudiant : ses propres résultats publiés, rien d'autre.</summary>
    public const string OwnResultsRead = "resultats.consulter";
    public const string ParentRead = "parent.consulter";
}
