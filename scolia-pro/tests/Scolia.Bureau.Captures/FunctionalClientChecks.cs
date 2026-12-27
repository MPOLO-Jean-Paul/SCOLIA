using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Avalonia.Automation;
using Scolia.Bureau.Api;
using Scolia.Bureau.Infrastructure;
using Scolia.Bureau.Ribbon;
using Scolia.Bureau.ViewModels;
using Scolia.Bureau.Views;

internal static class FunctionalClientChecks
{
    public static void Run(string output)
    {
        var report = new List<string>();
        void Check(string name, bool valid)
        {
            if (!valid) throw new InvalidOperationException(name);
            report.Add("OK " + name);
        }
        using var server = new ScenarioServer();
        using var api = new ScoliaClient(server.Address);
        var shell = new ShellViewModel(api, new Preferences { Animations = false });
        // These transport tests exercise selections and writes, not authentication (covered by API tests).
        void Role(string role, params string[] extraPermissions) => typeof(ShellViewModel).GetField("session", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(shell,
            new SessionDto(Guid.NewGuid(), "test", "Test", role, role,
                (role == "Enseignant" ? new[] { Perm.MarksEncode } : new[] { Perm.AcademicsWrite }).Concat(extraPermissions).ToArray(),
                false, "Démonstration", "TEST", "2026-2027", "FC", "243"));
        Role("Secretariat");
        var courseId = Guid.NewGuid();
        var a = new AssessmentDto(Guid.NewGuid(), courseId, "Évaluation A", "Examen", 1, DateOnly.FromDateTime(DateTime.Today), 20, 1, 0);
        var b = a with { Id = Guid.NewGuid(), Title = "Évaluation B" };
        var enrollment = Guid.NewGuid();
        GradeSheetDto Sheet(AssessmentDto assessment, decimal score) => new(assessment, [new(enrollment, "CODE", assessment.Title, score, null)]);
        var releaseA = Signal();
        var releaseSave = Signal();
        server.Reply = async request =>
        {
            if (request.HttpMethod == "PUT") { await releaseSave.Task; return new { }; }
            if (request.Url!.AbsolutePath.Contains(a.Id.ToString(), StringComparison.Ordinal)) { await releaseA.Task; return Sheet(a, 3); }
            return Sheet(b, 12);
        };
        var grades = new GradesPage(shell) { Assessment = Row(a) };
        Until(() => server.Reads.Any(path => path.Contains(a.Id.ToString(), StringComparison.Ordinal)));
        Wait(grades.SaveGradesAsync());
        Check("Notes : aucun envoi avant le chargement de la feuille", server.Writes.IsEmpty);
        grades.Assessment = Row(b);
        Until(() => grades.Grades.Count == 1 && grades.Grades[0].FullName == b.Title);
        releaseA.SetResult();
        Pump();
        Check("Notes : une ancienne réponse ne mélange pas les évaluations", grades.Grades.Count == 1 && grades.Grades[0].Score == "12");
        grades.Grades[0].Score = "15";
        var saving = grades.SaveGradesAsync();
        Until(() => server.Writes.Count == 1);
        grades.Grades[0].Score = "17";
        releaseSave.SetResult();
        Wait(saving);
        Check("Notes : une saisie plus récente survit à la fin d'un enregistrement", grades.Grades[0].Score == "17");
        var write = server.Writes.Single();
        using var gradePayload = JsonDocument.Parse(write.Body);
        Check("Notes : l'envoi vise l'évaluation et les valeurs choisies", write.Path.Contains(b.Id.ToString(), StringComparison.Ordinal)
            && gradePayload.RootElement[0].GetProperty("score").GetDecimal() == 15);
        grades.Grades[0].Score = "21";
        Wait(grades.SaveGradesAsync());
        Check("Notes : une valeur supérieure au maximum n'est pas envoyée", server.Writes.Count == 1);

        var releaseCourse = Signal();
        var courseA = new CourseDto(Guid.NewGuid(), Guid.NewGuid(), "INF1", 1, "Cours A", 1, 30, 20, null, null, true, 1);
        var courseB = courseA with { Id = Guid.NewGuid(), Name = "Cours B" };
        server.Reply = async request =>
        {
            if (request.Url!.AbsolutePath.Contains(courseA.Id.ToString(), StringComparison.Ordinal)) { await releaseCourse.Task; return new[] { a }; }
            return new[] { b };
        };
        grades.Course = Course(courseA);
        grades.Course = Course(courseB);
        Until(() => grades.Assessments.Count == 1);
        releaseCourse.SetResult();
        Pump();
        Check("Cours : seule la dernière sélection fournit les évaluations", grades.Assessments.Count == 1 && grades.Assessments[0].Id == b.Id && grades.NoAssessment);

        var releaseMark = Signal();
        var markPromotion = Guid.NewGuid();
        var source = new DeliberationCourseDto(courseId, 1, "Cours", "Annuel", 20, null, 1, 0, 0, 0, false, false);
        // Les sélections de la recette proviennent des mêmes listes autorisées que l'interface.
        object? MarkContext(HttpListenerRequest request) => request.Url!.AbsolutePath switch
        {
            "/api/etablissement/promotions" => new[] { new PromotionDto(markPromotion, Guid.NewGuid(), "INF1", "Infirmière 1", null, null, 1, null, true, null, 0, 0, 1, []) },
            "/api/deliberation/reglages" => new DeliberationSettingsDto(true, true, true, 60, true, true),
            "/api/deliberation/cours" => new[] { source },
            "/api/deliberation/mes-cours" => new[] { new TeacherCourseDto(markPromotion, "INF1", source) },
            "/api/deliberation/annonces" => Array.Empty<AnnouncementDto>(),
            _ => null,
        };
        server.Reply = async request =>
        {
            if (MarkContext(request) is { } data) return data;
            var kind = request.QueryString["nature"] ?? "S1";
            if (kind == "S1") await releaseMark.Task;
            return new MarkSheetDto(courseId, "Cours", "Annuel", 20, kind, false, false, true,
                [new(enrollment, "CODE", null, "Anonyme", kind == "S1" ? 4 : 18, null, null, false)]);
        };
        var marks = new MarksPage(shell, markPromotion, courseId, "S1");
        var loadingMarks = marks.LoadAsync();
        Until(() => server.Reads.Any(path => path.Contains("/api/deliberation/feuille", StringComparison.Ordinal)
            && path.Contains("nature=S1", StringComparison.Ordinal)));
        Check("Cotes : la liste autorisée contient le cours demandé", marks.Course?.Id == courseId);
        marks.Kind = marks.Kinds.Single(k => k.Value == "S2");
        Until(() => marks.Rows.Count == 1 && marks.Rows[0].Value == "18");
        releaseMark.SetResult();
        Wait(loadingMarks);
        Pump();
        Check("Cotes : une ancienne feuille de S1 ne remplace pas S2", marks.Rows.Count == 1 && marks.Rows[0].Value == "18");

        var releaseBulkSave = Signal();
        server.Reply = async request => { await releaseBulkSave.Task; return new { }; };
        marks.Rows[0].Value = "13";
        var bulkWrites = server.Writes.Count;
        var savingMarks = ((AsyncCommand)marks.Actions.Single(a => a.Label == "Enregistrer les cotes").Command).ExecuteAsync();
        Until(() => server.Writes.Count > bulkWrites);
        marks.Rows[0].Value = "14";
        releaseBulkSave.SetResult();
        Wait(savingMarks);
        Check("Cotes : une modification pendant l'envoi reste affichée", marks.Rows[0].Value == "14" && marks.Rows[0].Original == "13");
        var bulkWrite = server.Writes.Last();
        using var markPayload = JsonDocument.Parse(bulkWrite.Body);
        Check("Cotes : le semestre envoyé correspond à la feuille modifiée", bulkWrite.Path.Contains("nature=S2", StringComparison.Ordinal)
            && markPayload.RootElement[0].GetProperty("value").GetDecimal() == 13);
        marks.Rows[0].Value = "13";
        Wait(((AsyncCommand)marks.Actions.Single(a => a.Label == "Enregistrer les cotes").Command).ExecuteAsync());
        Check("Cotes : une valeur déjà enregistrée n'est pas renvoyée", server.Writes.Count == bulkWrites + 1);

        Role("Enseignant");
        var releaseCode = Signal();
        server.Reply = async request =>
        {
            if (MarkContext(request) is { } data) return data;
            if (request.Url!.AbsolutePath.Contains("verifier-promotion", StringComparison.Ordinal))
            { await releaseCode.Task; return new CodeInCourseDto("ANCIEN", true, "Valide"); }
            return new MarkSheetDto(courseId, "Cours", "Annuel", 20, "S1", true, false, true, []);
        };
        var teacher = new MarksPage(shell, markPromotion, courseId, "S1");
        Wait(teacher.LoadAsync());
        Check("Enseignant : cours autorisé sélectionné après chargement", teacher.Course?.Id == courseId);
        var authorizedCourse = teacher.Course;
        teacher.Course = new(Guid.NewGuid(), "2", "Cours non attribué", "Annuel", "20", "", source);
        Check("Enseignant : une sélection hors liste ne remplace pas le cours autorisé", teacher.Course == authorizedCourse);
        teacher.CodeQuery = "ANCIEN";
        var checking = teacher.CheckCode.ExecuteAsync();
        Until(() => server.Reads.Any(r => r.Contains("verifier-promotion", StringComparison.Ordinal)));
        teacher.CodeQuery = "NOUVEAU";
        releaseCode.SetResult();
        Wait(checking);
        Check("Code anonyme : une vérification ancienne ne valide pas un nouveau code", teacher.CodeQuery == "NOUVEAU" && !teacher.ShowScoreInput);

        var releaseCodeSave = Signal();
        server.Reply = async request =>
        {
            if (MarkContext(request) is { } data) return data;
            if (request.HttpMethod == "POST") { await releaseCodeSave.Task; return new MarkByCodeResult("CODE", "Cours", "S1", 10, null, 0); }
            return new MarkSheetDto(courseId, "Cours", "Annuel", 20, request.QueryString["nature"] ?? "S1", true, false, true,
                [new(enrollment, "CODE", null, null, null, null, null, false)]);
        };
        var nextTeacher = new MarksPage(shell, markPromotion, courseId, "S1");
        Wait(nextTeacher.LoadAsync());
        Until(() => nextTeacher.Rows.Count == 1);
        nextTeacher.CodeQuery = "CODE";
        Wait(nextTeacher.CheckCode.ExecuteAsync());
        nextTeacher.ScoreText = "10";
        var priorWrites = server.Writes.Count;
        var saveCode = nextTeacher.SaveCode.ExecuteAsync();
        Until(() => server.Writes.Count > priorWrites);
        nextTeacher.CodeQuery = "COPIE-SUIVANTE";
        releaseCodeSave.SetResult();
        Wait(saveCode);
        Check("Enseignant : enregistrer une cote ne supprime pas la copie suivante", nextTeacher.CodeQuery == "COPIE-SUIVANTE" && !nextTeacher.ShowScoreInput);

        priorWrites = server.Writes.Count;
        var submitting = ((AsyncCommand)nextTeacher.Actions.Single(a => a.Label == "Remettre les cotes").Command).ExecuteAsync();
        Until(() => shell.Dialog is FormViewModel);
        var confirmation = (FormViewModel)shell.Dialog!;
        nextTeacher.Kind = nextTeacher.Kinds.Single(k => k.Value == "S2");
        confirmation.Close(true);
        Wait(submitting);
        Check("Remise : une confirmation ancienne ne fige pas une autre feuille", server.Writes.Count == priorWrites);
        Until(() => nextTeacher.Rows.Count == 1);

        var picked = new TaskCompletionSource<PickedFile?>(TaskCreationOptions.RunContinuationsAsynchronously);
        shell.PickFileHandler = _ => picked.Task;
        var importing = ((AsyncCommand)nextTeacher.Actions.Single(a => a.Label == "Reprendre des cotes (fichier)").Command).ExecuteAsync();
        nextTeacher.Kind = nextTeacher.Kinds.Single(k => k.Value == "S1");
        picked.SetResult(new PickedFile("notes.csv", Encoding.UTF8.GetBytes("CODE;10")));
        Wait(importing);
        Check("Import : un fichier choisi pour une ancienne feuille n'est pas envoyé au nouveau cours", server.Writes.Count == priorWrites);
        shell.PickFileHandler = null;
        Until(() => nextTeacher.Rows.Count == 1);

        // Le secrétariat ouvre précisément la feuille S2 reçue et retrouve les deux apprenants distincts.
        Role("Secretariat", Perm.DeliberationManage, Perm.AcademicsRead);
        var receivedPromotion = Guid.NewGuid();
        var receivedCourse = Guid.NewGuid();
        var firstLearner = Guid.NewGuid();
        var secondLearner = Guid.NewGuid();
        var receivedAt = DateTime.UtcNow;
        var receivedSource = new DeliberationCourseDto(receivedCourse, 2, "Soins", "Annuel", 20, "Professeur test", 2,
            1, 2, 0, false, false, false, true);
        server.Reply = request =>
        {
            object response = request.Url!.AbsolutePath switch
            {
                "/api/etablissement/promotions" => new[] { new PromotionDto(receivedPromotion, Guid.NewGuid(), "INF1", "Infirmière 1", null, null, 1, null, true, null, 0, 0, 2, []) },
                "/api/deliberation/reglages" => new DeliberationSettingsDto(true, true, true, 60, true, true),
                "/api/deliberation/cours" => new[] { receivedSource },
                "/api/deliberation/suivi" => new EncodingProgressDto("2026-2027", "Toute l’année", 2, 1, 2, 0, 4, 3, 75,
                    [new(receivedCourse, receivedPromotion, "INF1", 2, "Soins", "Annuel", "S1", "Professeur test", 2, 1, 50, 0, 10, receivedAt, "enseignant.test", false, "Remis · incomplet"),
                     new(receivedCourse, receivedPromotion, "INF1", 2, "Soins", "Annuel", "S2", "Professeur test", 2, 2, 100, 1, 9, receivedAt, "enseignant.test", false, "Remis")]),
                "/api/deliberation/feuille" => new MarkSheetDto(receivedCourse, "Soins", "Annuel", 20, request.QueryString["nature"] ?? "S1", false, false, true,
                    [new(firstLearner, "ANON-A", "FICTIF1", "Premier apprenant test", 15, null, 15, false),
                     new(secondLearner, "ANON-B", "FICTIF2", "Deuxième apprenant test", 3, null, 3, true)], receivedAt, "enseignant.test", 1, 9),
                _ => new { },
            };
            return Task.FromResult(response);
        };
        var progressPage = new EncodingProgressPage(shell);
        Wait(progressPage.LoadAsync());
        progressPage.ReceiptFilter = progressPage.ReceiptFilters.Single(f => f.Value == "late");
        Check("Réception : une feuille remise mais incomplète reste à revoir", progressPage.Items.Count == 1
            && progressPage.Items[0].KindValue == "S1" && progressPage.Items[0].Received);
        progressPage.ReceiptFilter = progressPage.ReceiptFilters.Single(f => f.Value == "received");
        Check("Réception : les accusés des deux semestres sont visibles", progressPage.Items.Count == 2
            && progressPage.Items.All(r => r.Receipt.Contains("enseignant.test", StringComparison.Ordinal)));
        progressPage.Selected = progressPage.Items.Single(r => r.KindValue == "S2");
        Wait(((AsyncCommand)progressPage.OpenSelected).ExecuteAsync());
        Check("Réception : ouvrir S2 conserve la promotion, le cours et le semestre exacts", shell.Current is MarksPage opened
            && opened.Promotion?.Value == receivedPromotion.ToString() && opened.Course?.Id == receivedCourse && opened.Kind?.Value == "S2");
        var adminMarks = (MarksPage)shell.Current!;
        Check("Réception : codes, identités et cotes correspondent aux mêmes apprenants",
            adminMarks.Rows.Single(r => r.EnrollmentId == firstLearner).FullName == "Premier apprenant test"
            && adminMarks.Rows.Single(r => r.EnrollmentId == firstLearner).Code == "ANON-A"
            && adminMarks.Rows.Single(r => r.EnrollmentId == firstLearner).Value == "15"
            && adminMarks.Rows.Single(r => r.EnrollmentId == secondLearner).FullName == "Deuxième apprenant test"
            && adminMarks.Rows.Single(r => r.EnrollmentId == secondLearner).Code == "ANON-B"
            && adminMarks.Rows.Single(r => r.EnrollmentId == secondLearner).Value == "3"
            && adminMarks.ReceiptStatus.Contains("Remise reçue", StringComparison.Ordinal));

        Role("Secretariat");
        var promotion = Guid.NewGuid();
        var elementA = Guid.NewGuid();
        var elementB = Guid.NewGuid();
        var releaseElement = Signal();
        server.Reply = async request =>
        {
            var path = request.Url!.AbsolutePath;
            if (path == "/api/etablissement/promotions") return new[] { new { id = promotion, code = "L1", name = "L1" } };
            if (path.EndsWith("/programme", StringComparison.Ordinal)) return new[] {
                new { id = elementA, kind = "TeachingElement", code = "A", name = "EC A", semester = "S1" },
                new { id = elementB, kind = "TeachingElement", code = "B", name = "EC B", semester = "S1" } };
            var first = path.Contains(elementA.ToString(), StringComparison.Ordinal);
            if (first) await releaseElement.Task;
            return new LmdMarkSheetDto(first ? elementA : elementB, first ? "A" : "B", "EC", "UE", "S1", 1, 20, true, null,
                [new(enrollment, "CODE", "Étudiant", first ? 5 : 16, true)]);
        };
        var lmd = new LmdMarksPage(shell);
        var loading = lmd.LoadAsync();
        Until(() => lmd.Elements.Count == 2);
        lmd.Element = lmd.Elements[1];
        Until(() => lmd.Items.Count == 1 && lmd.Items[0].Score == "16");
        releaseElement.SetResult();
        Wait(loading);
        Check("LMD : les réponses d'EC différents ne se mélangent pas", lmd.Items.Count == 1 && lmd.Items[0].Score == "16");

        var releaseLmdSave = Signal();
        server.Reply = async request => { await releaseLmdSave.Task; return new { }; };
        lmd.Items[0].Score = "17";
        var lmdWrites = server.Writes.Count;
        var savingLmd = ((AsyncCommand)lmd.Actions.Single(a => a.Label == "Enregistrer les notes").Command).ExecuteAsync();
        Until(() => server.Writes.Count > lmdWrites);
        lmd.Items[0].Score = "18";
        releaseLmdSave.SetResult();
        Wait(savingLmd);
        Check("LMD : une modification pendant l'envoi reste affichée", lmd.Items[0].Score == "18" && lmd.Items[0].Original == 17);
        var lmdWrite = server.Writes.Last();
        using var lmdPayload = JsonDocument.Parse(lmdWrite.Body);
        Check("LMD : l'envoi conserve l'EC, la session et les valeurs choisis", lmdWrite.Path.Contains(elementB.ToString(), StringComparison.Ordinal)
            && lmdPayload.RootElement.GetProperty("session").GetInt32() == 1
            && lmdPayload.RootElement.GetProperty("lines")[0].GetProperty("score").GetDecimal() == 17);
        lmd.Items[0].Score = "17";
        Wait(((AsyncCommand)lmd.Actions.Single(a => a.Label == "Enregistrer les notes").Command).ExecuteAsync());
        Check("LMD : une valeur déjà enregistrée n'est pas renvoyée", server.Writes.Count == lmdWrites + 1);

        server.Reply = request =>
        {
            if (request.Url!.AbsolutePath.EndsWith("categories", StringComparison.Ordinal)) return Task.FromResult<object>(new[] { "Transport" });
            var filtered = request.QueryString["categorie"] == "Transport";
            var page = int.TryParse(request.QueryString["page"], out var number) ? number : 1;
            var total = filtered ? 1 : 401;
            var items = Enumerable.Range((page - 1) * 200, Math.Min(200, Math.Max(0, total - (page - 1) * 200)))
                .Select(i => new { id = Guid.NewGuid(), number = $"DP-{i}", date = DateOnly.FromDateTime(DateTime.Today), category = "Transport", beneficiary = "Test", description = "Test", amount = 10, method = "Especes", status = "Valide", recordedBy = "Test" }).ToArray();
            return Task.FromResult<object>(new { items, total, page, pageSize = 200, sum = total * 10 });
        };
        var expenses = new ExpensesPage(shell);
        Wait(expenses.LoadAsync());
        Check("Dépenses : le total comprend toutes les pages", expenses.Subtitle.Contains(Format.Money(4010, "FC"), StringComparison.Ordinal));
        Wait(expenses.NextPage.ExecuteAsync());
        Check("Dépenses : les lignes au-delà de 200 sont accessibles", expenses.Items.Count == 200 && expenses.Items[0].Number == "DP-200" && expenses.CanPrevious);
        Wait(expenses.NextPage.ExecuteAsync());
        Check("Dépenses : dernière page et limite de navigation correctes", expenses.Items.Count == 1 && !expenses.CanNext);
        expenses.Category = expenses.Categories[1];
        Until(() => expenses.Items.Count == 1 && !expenses.HasPages);
        Check("Dépenses : un filtre revient à la première page", expenses.Items[0].Number == "DP-0" && !expenses.CanPrevious);

        var about = new AboutViewModel(shell);
        shell.CopyHandler = null;
        Wait(about.CopyContacts.ExecuteAsync());
        Check("À propos : aucune fausse confirmation si la copie est indisponible", shell.Notice?.Contains("indisponible", StringComparison.Ordinal) == true);
        shell.CopyHandler = _ => throw new IOException("Presse-papiers indisponible pour le test.");
        Wait(about.CopyContacts.ExecuteAsync());
        Check("À propos : une erreur du presse-papiers ne ferme pas l'application", shell.Notice?.Contains("Impossible", StringComparison.Ordinal) == true);
        var copied = string.Empty;
        shell.CopyHandler = text => { copied = text; return Task.CompletedTask; };
        Wait(about.CopyContacts.ExecuteAsync());
        Check("À propos : les coordonnées copiées sont complètes", copied.Contains(AboutInfo.Developer, StringComparison.Ordinal)
            && copied.Contains(AboutInfo.Phone, StringComparison.Ordinal) && copied.Contains(AboutInfo.Email, StringComparison.Ordinal) && copied.Contains(AboutInfo.Website, StringComparison.Ordinal));
        var detachedView = new Scolia.Bureau.Views.MainView { DataContext = shell };
        Wait(about.CopyContacts.ExecuteAsync());
        Check("Presse-papiers natif : une fenêtre détachée ne confirme pas une copie fictive", shell.Notice?.Contains("Impossible", StringComparison.Ordinal) == true);
        detachedView.DataContext = null;
        var sectionA = Guid.NewGuid();
        var sectionB = Guid.NewGuid();
        var promotionA = Guid.NewGuid();
        var promotionB = Guid.NewGuid();
        server.Reply = _ => Task.FromResult<object>(new DashboardFilterOptions(
            [new(sectionA, "Informatique"), new(sectionB, "Commerce")],
            [new(promotionA, "INF1", "Première année informatique", sectionA), new(promotionB, "COM1", "Première année commerce", sectionB)], Version: 1));
        var filters = new DashboardFiltersVm();
        Wait(filters.EnsureAsync(api, false));
        Check("Tableau de bord : les filtres sont proposés par le serveur", filters.Supported && filters.Sections.Count == 3 && filters.Promotions.Count == 3);
        filters.Section = filters.Sections[1];
        Check("Tableau de bord : la section limite les promotions disponibles", filters.Promotions.Count == 2 && filters.Promotions[1].Value == promotionA.ToString());
        filters.Promotion = filters.Promotions[1];
        filters.Gender = filters.Genders[2];
        filters.State = filters.States[2];
        filters.Sort = filters.Sorts[3];
        Check("Tableau de bord : une seule sélection alimente la requête", filters.Query.Contains("gender=F", StringComparison.Ordinal)
            && filters.Query.Contains("sort=collected", StringComparison.Ordinal) && filters.Query.Contains(promotionA.ToString(), StringComparison.Ordinal));
        filters.Section = filters.Sections[2];
        Check("Tableau de bord : une promotion d'une autre section est retirée", filters.Promotion?.Value == "" && filters.Promotions[1].Value == promotionB.ToString());
        var changed = 0;
        filters.Changed += () => changed++;
        filters.Reset.Execute(null);
        Check("Tableau de bord : Réinitialiser ne recharge qu'une fois", changed == 1 && !filters.HasSelection && !filters.HasScope && filters.Search == "");
        filters.Search = "ancienne";
        filters.Search = "nouvelle";
        Until(() => changed == 2);
        Pump();
        Check("Tableau de bord : une frappe rapide regroupe les recherches", changed == 2 && filters.Query.Contains("nouvelle", StringComparison.Ordinal));
        filters.Search = "annulée";
        filters.Reset.Execute(null);
        Pump();
        Check("Tableau de bord : Réinitialiser annule aussi la recherche différée", changed == 3 && !filters.HasSelection);
        var selectionGate = Signal();
        var refreshes = 0;
        var currentSelection = false;
        async Task RefreshSelection()
        {
            refreshes++;
            if (refreshes == 1) await selectionGate.Task;
            else currentSelection = true;
        }
        var slowSelection = filters.RefreshLatestAsync(RefreshSelection, () => currentSelection);
        for (var i = 0; i < 12; i++) Wait(filters.RefreshLatestAsync(RefreshSelection, () => currentSelection));
        selectionGate.SetResult();
        Wait(slowSelection);
        Check("Tableau de bord : une rafale de sélections ne produit qu'un dernier chargement", refreshes == 2 && currentSelection);
        filters.Reset.Execute(null);
        filters.Section = filters.Sections[1];
        filters.Promotion = filters.Promotions[1];
        var beforeMetadata = changed;
        Wait(filters.EnsureAsync(api, false));
        Check("Filtres : actualiser conserve les choix valides sans recharge supplémentaire", filters.Promotion?.Value == promotionA.ToString() && changed == beforeMetadata);
        server.Reply = _ => Task.FromResult<object>(new DashboardFilterOptions(
            [new(sectionA, "Informatique renommée")],
            [new(promotionB, "INF2", "Deuxième année", sectionA)], Version: 1));
        Wait(filters.EnsureAsync(api, false));
        Check("Filtres : une promotion retirée disparaît au rechargement", filters.Promotion?.Value == "" && filters.Promotions.Count == 2
            && filters.Promotions[1].Value == promotionB.ToString() && filters.Section?.Label == "Informatique renommée" && changed == beforeMetadata);
        var dashboardData = new DashboardDto("2026-2027", 1, 0, 36.75m, 36.75m, 36.75m, 100m, 63.25m, 63.25m,
            36.75m, 0, 1, 0, [], [], [], [], 0, 1, PayingStudents: 1, SelectionKey: "test-selection");
        var promoterData = new PromoterDashboardDto("2026-2027", DateOnly.FromDateTime(DateTime.Today), 1, 1, 1,
            36.75m, 36.75m, 36.75m, 63.25m, 63.25m,
            [new(promotionB, "INF2", "Deuxième année", 1, 1, 1, 36.75m, 36.75m, 36.75m, 63.25m, 63.25m, [])],
            PayingStudents: 1, SelectionKey: "test-selection");
        server.Reply = request => Task.FromResult<object>(request.Url!.AbsolutePath switch
        {
            var path when path.EndsWith("/filtres", StringComparison.Ordinal) => new DashboardFilterOptions([], [], Version: 1),
            "/api/rapports/aujourdhui" => new TodayDto(DateOnly.FromDateTime(DateTime.Today), 1, 36.75m, 0, false, 0, 0, [], []),
            "/api/pilotage/synthese" => promoterData,
            _ => dashboardData
        });
        var dashboard = new DashboardPage(shell);
        Wait(dashboard.RefreshAsync());
        Check("Finances : le tableau de bord affiche les centimes", dashboard.SelectionTotal.Contains("36,75", StringComparison.Ordinal) && dashboard.HasToday);
        server.StatusCode = 500;
        Wait(dashboard.RefreshAsync());
        Check("Tableau de bord : une erreur retire les chiffres et repères périmés", dashboard.Kpis.Count == 0 && dashboard.GenderText == ""
            && !dashboard.HasToday && dashboard.SelectionTotal.Contains("Actualiser", StringComparison.Ordinal));
        Wait(((AsyncCommand)dashboard.Actions.Single(action => action.Label == "Exporter la sélection").Command).ExecuteAsync());
        Check("Tableau de bord : aucun export après un chargement échoué", shell.Dialog is null && shell.Notice?.Contains("chargement", StringComparison.Ordinal) == true);
        server.StatusCode = 200;
        Wait(dashboard.RefreshAsync());
        Check("Tableau de bord : Actualiser rétablit les chiffres après une erreur", dashboard.Kpis.Count > 0 && dashboard.SelectionTotal.Contains("36,75", StringComparison.Ordinal));
        Role("Promoteur", Perm.PilotageRead);
        var promoterDashboard = new PromoterDashboardPage(shell);
        Wait(promoterDashboard.RefreshAsync());
        Check("Promoteur : les centimes sont visibles dans les cartes", promoterDashboard.Kpis.Any(kpi => kpi.Value.Contains("36,75", StringComparison.Ordinal)) && promoterDashboard.HasAttention);
        server.StatusCode = 500;
        Wait(promoterDashboard.RefreshAsync());
        Check("Promoteur : une erreur retire les alertes et dates périmées", promoterDashboard.Kpis.Count == 0 && !promoterDashboard.HasAttention
            && promoterDashboard.AsOf == "" && promoterDashboard.SelectionTotal.Contains("Actualiser", StringComparison.Ordinal));
        server.StatusCode = 200;
        Wait(promoterDashboard.RefreshAsync());
        Check("Promoteur : le rechargement rétablit les cartes", promoterDashboard.Kpis.Count > 0 && promoterDashboard.HasAttention);
        Role("Secretariat");
        server.Reply = _ => Task.FromResult<object>(new { });
        var category = new FeeCategoryDto(Guid.NewGuid(), "Frais précis", 36.75m, null, true, 1, 0);
        var beforeFeeCalendar = server.Reads.Count(p => p.Contains("/api/etablissement/annees", StringComparison.Ordinal));
        var editingFee = SettingsPage.CategoryFormAsync(shell, category);
        Until(() => shell.Dialog is FormViewModel);
        Check("Frais fixes : ouvrir Modifier ne dépend pas du calendrier réseau", server.Reads.Count(p =>
            p.Contains("/api/etablissement/annees", StringComparison.Ordinal)) == beforeFeeCalendar);
        var feeForm = (FormViewModel)shell.Dialog!;
        Check("Frais : ouvrir Modifier conserve les centimes", feeForm.Amount("montant") == 36.75m);
        var feeWrites = server.Writes.Count;
        Wait(feeForm.Submit.ExecuteAsync());
        Wait(editingFee);
        using var feePayload = JsonDocument.Parse(server.Writes.Skip(feeWrites).Single().Body);
        Check("Frais : enregistrer sans retoucher le montant conserve sa valeur", feePayload.RootElement.GetProperty("amount").GetDecimal() == 36.75m);
        var scheduleEdit = SettingsPage.CategoryFormAsync(shell, category);
        Until(() => shell.Dialog is FormViewModel);
        var scheduleForm = (FormViewModel)shell.Dialog!;
        var frequency = scheduleForm.Find("frequence");
        frequency.Choice = frequency.Options.Single(x => x.Value == "Monthly");
        Check("Frais annuels : masquer seulement les champs d’échéances fixes", !scheduleForm.Fields.Any(f => f.Key is "nombre" or "echeance"));
        var beforeScheduleWrites = server.Writes.Count;
        Wait(scheduleForm.Submit.ExecuteAsync());
        Check("Ancien serveur : aucun échéancier non reconnu écrit", server.Writes.Count == beforeScheduleWrites && ReferenceEquals(shell.Dialog, scheduleForm));
        scheduleForm.Cancel.Execute(null);
        Wait(scheduleEdit);
        server.StatusCode = 404;
        var legacyFilters = new DashboardFiltersVm();
        Wait(legacyFilters.EnsureAsync(api, true));
        Check("Ancien serveur : aucun filtre ignoré silencieusement", !legacyFilters.Supported && legacyFilters.Query == "" && legacyFilters.SupportMessage.Contains("mise à jour", StringComparison.Ordinal));
        // Les anciens serveurs reconnaissent « parametres » comme un nom de fichier invalide (HTTP 400).
        server.StatusCode = 400;
        var oldSchedule = DataPage.ReadScheduleAsync(shell);
        Wait(oldSchedule);
        Check("Ancien serveur : l'écran Sauvegardes reste accessible", !oldSchedule.Result.Supported);
        server.StatusCode = 200;

        var previousServer = Environment.GetEnvironmentVariable("SCOLIA_SERVEUR");
        try
        {
            Environment.SetEnvironmentVariable("SCOLIA_SERVEUR", server.Address.AbsoluteUri);
            server.Reply = request => Task.FromResult<object>(request.Url!.AbsolutePath == "/api/installation"
                ? new SetupStatusDto(false, null) : new { statut = "OK", label = "2026-2027" });
            using var startApi = new ScoliaClient(server.Address);
            var startShell = new ShellViewModel(startApi, new Preferences { Animations = true });
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var startup = startShell.StartAsync(null);
            Until(() => server.Reads.Any(p => p == "/api/installation"));
            Check("Ouverture : le serveur est interrogé pendant l'animation", !startup.IsCompleted && startShell.ShowStartup && !startShell.ShowSetup && !startShell.ShowLogin && !startShell.ShowOpening);
            Wait(startup);
            Check("Ouverture : le logo reste quelques secondes avant l'installation", watch.Elapsed >= ShellViewModel.LaunchIntroDuration && startShell.ShowSetup && !startShell.ShowStartup);
            watch.Restart();
            Wait(startShell.StartAsync(null));
            Check("Ouverture : la connexion ne rejoue pas l'introduction", watch.Elapsed < TimeSpan.FromSeconds(2));
            using var immediateApi = new ScoliaClient(server.Address);
            var immediateShell = new ShellViewModel(immediateApi, new Preferences { Animations = false });
            watch.Restart();
            Wait(immediateShell.StartAsync(null));
            Check("Ouverture : désactiver les animations supprime l'attente décorative", watch.Elapsed < TimeSpan.FromSeconds(2) && immediateShell.ShowSetup);
            startShell.Sync.Stop(); immediateShell.Sync.Stop();
        }
        finally { Environment.SetEnvironmentVariable("SCOLIA_SERVEUR", previousServer); }
        Role("Secretariat", Perm.SettingsWrite);
        server.StatusCode = 200;
        server.Reply = _ => Task.FromResult<object>(new ManagementModeStatusDto("Mixte", 0, 1));
        var management = new ManagementModePage(shell);
        Wait(management.RefreshAsync());
        management.SelectedMode = "Separee";
        Check("Gestion séparée : un compte comptable actif est requis", management.Supported && management.NeedsAccountant && !management.CanApply);
        Check("Compte : le secrétariat retrouve le type de gestion", shell.Backstage.Items.Any(item => item.Value == "gestion"));
        server.Reply = _ => Task.FromResult<object>(new ManagementModeStatusDto("Mixte", 1, 1));
        Wait(management.RefreshAsync());
        management.SelectedMode = "Separee";
        var modeWrites = server.Writes.Count;
        var choosingMode = management.Apply.ExecuteAsync();
        Until(() => shell.Dialog is FormViewModel);
        var codeDialog = (FormViewModel)shell.Dialog!;
        Check("Type de gestion : le choix seul n'envoie aucune modification", server.Writes.Count == modeWrites && codeDialog.Find("code")?.Kind == FieldKind.Secret);
        codeDialog.Cancel.Execute(null);
        Wait(choosingMode);
        Check("Type de gestion : annuler conserve le mode du serveur", server.Writes.Count == modeWrites);
        Role("Comptabilite");
        Check("Compte : la comptabilité ne modifie pas l'organisation", !ManagementModePage.CanAccess(shell) && !shell.Backstage.Items.Any(item => item.Value == "gestion"));
        Role("Secretariat", Perm.SettingsWrite);
        server.StatusCode = 404;
        var oldManagement = new ManagementModePage(shell);
        Wait(oldManagement.RefreshAsync());
        Check("Type de gestion : un ancien serveur est expliqué", !oldManagement.Supported && !oldManagement.CanApply && oldManagement.Notice.Contains("Mettez à jour", StringComparison.Ordinal));
        var restricted = shell.Session! with { Permissions = [Perm.StaffManage, Perm.StudentsWrite, Perm.PaymentsRead], PermissionPolicyVersion = 2 };
        typeof(ShellViewModel).GetField("session", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(shell, restricted);
        Check("Droits récents : aucun privilège comptable n'est déduit de l'administration", !shell.Can(Perm.PayrollManage) && !shell.Can(Perm.SponsorshipManage));
        typeof(ShellViewModel).GetField("session", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(shell, restricted with { PermissionPolicyVersion = 0 });
        Check("Ancien serveur mixte : les fonctions historiques restent accessibles", shell.Can(Perm.StudentFinanceRead) && shell.Can(Perm.PayrollManage) && shell.Can(Perm.SponsorshipManage));
        Role("Secretariat", Perm.SettingsWrite);
        server.StatusCode = 200;
        var cacheRoot = Path.Combine(Path.GetTempPath(), "scolia-mode-cache-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new OfflineStore(server.Address, cacheRoot) { User = "test" };
            api.Offline = store;
            store.SavePage("api/paiements", "{\"items\":[]}");
            store.Enqueue(new OutboxItem { User = "test", Key = Guid.NewGuid().ToString("N"), Path = "api/paiements", Label = "Opération à conserver" });
            store.SaveCredential("test", "Code2026!", shell.Session!);
            var oldRead = Signal();
            server.Reply = async _ => { await oldRead.Task; return new { items = Array.Empty<object>() }; };
            var readCount = server.Reads.Count;
            var readingOldRights = api.GetAsync<JsonElement>("api/rapports/tableau-de-bord?lecture=ancienne");
            Until(() => server.Reads.Count > readCount);
            store.InvalidateReadSnapshotsFor("test");
            oldRead.SetResult();
            var staleReadRejected = false;
            try { Wait(readingOldRights); }
            catch (OfflineException) { staleReadRejected = true; }
            Check("Droits : une réponse ancienne ne peut plus être affichée après révocation", staleReadRejected);
            Check("Droits : une réponse ancienne ne recrée pas les copies retirées", store.ReadPage("api/paiements") is null
                && store.ReadPage("api/rapports/tableau-de-bord?lecture=ancienne") is null);
            Check("Droits : les opérations à synchroniser restent conservées", store.Outbox().Count == 1 && store.HasCredential);
        }
        finally
        {
            api.Offline = null;
            try { Directory.Delete(cacheRoot, recursive: true); } catch (IOException) { }
        }
        Role("Secretariat", Perm.StudentsRead);
        var slowSearch = Signal();
        server.Reply = async request =>
        {
            if (request.Url!.AbsolutePath != "/api/recherche") return new { };
            if (request.QueryString["q"] == "police")
            {
                await slowSearch.Task;
                return new[] { new SearchHitDto("Apprenant", "Ancien résultat", "", "/apprenants/ancien") };
            }
            return new[]
            {
                new SearchHitDto("Apprenant", "Résultat actuel", "", "/apprenants/actuel"),
                new SearchHitDto("Reçu", "Résultat réservé", "", "/paiements/recus/test"),
            };
        };
        var finder = new SearchViewModel(shell) { Query = "police" };
        Check("Recherche : les réglages sont visibles sans attendre le serveur", finder.Results.Any(row => row.Title == "Texte et polices"));
        Until(() => server.Reads.Any(path => path.Contains("/api/recherche?q=police", StringComparison.Ordinal)));
        var previousSearch = finder.SearchAsync();
        finder.Query = "kabeya";
        Wait(finder.SearchAsync());
        Wait(previousSearch);
        slowSearch.SetResult();
        Pump();
        Check("Recherche : une ancienne réponse et les reçus non autorisés restent hors des résultats",
            finder.Results.Count == 1 && finder.Results[0].Title == "Résultat actuel");
        Role("Secretariat", Perm.UsersManage, Perm.StaffManage);
        server.StatusCode = 200;
        var staffRows = new List<StaffDto>();
        var newStaffId = Guid.NewGuid();
        server.Reply = request =>
        {
            object result = request.Url!.AbsolutePath switch
            {
                "/api/personnel" => staffRows.ToArray(),
                "/api/utilisateurs" when request.HttpMethod == "GET" => Array.Empty<UserDto>(),
                "/api/comptes-enseignants/nouvel-enseignant" => AddTeacher(),
                _ => new { },
            };
            return Task.FromResult(result);
        };
        NewTeacherResult AddTeacher()
        {
            staffRows.Add(new StaffDto(newStaffId, "ENS-TEST", "TEST", "", "Alice", "F", "Enseignant",
                null, null, new DateOnly(2040, 1, 1), null, 0m, true));
            return new NewTeacherResult(newStaffId, "ENS-TEST", "TEST Alice", null);
        }
        var openingUser = UsersPage.NewUserAsync(shell);
        Until(() => shell.Dialog is FormViewModel { Title: "Nouvel utilisateur" });
        var userForm = (FormViewModel)shell.Dialog!;
        var staffField = userForm.Find("enseignant");
        Check("Compte : fiche enseignant et jury absents pour le secrétariat",
            !staffField.Visible && !userForm.Find("jury").Visible);
        userForm.Find("nom").Text = "Alice Test";
        userForm.Find("identifiant").Text = "alice.test";
        userForm.Find("motDePasse").Text = "Exemple2026!";
        userForm.Find("role").Choice = userForm.Find("role").Options.Single(x => x.Value == "Enseignant");
        Until(() => staffField.Hint?.StartsWith("Aucune fiche", StringComparison.Ordinal) == true);
        Check("Compte enseignant : liste vide expliquée, sélection obligatoire et création de fiche disponible",
            staffField.Visible && staffField.Required && !staffField.HasOptions && staffField.CanCreateChoice && !userForm.Validate());
        var creatingStaff = staffField.ChoiceCreate!.ExecuteAsync();
        Until(() => shell.Dialog is FormViewModel { Title: "Créer une fiche enseignant" });
        var childForm = (FormViewModel)shell.Dialog!;
        childForm.Find("nom").Text = "TEST";
        childForm.Find("prenom").Text = "Alice";
        childForm.Find("sexe").Choice = childForm.Find("sexe").Options.First();
        Wait(childForm.Submit.ExecuteAsync());
        Wait(creatingStaff);
        Check("Compte enseignant : la fiche créée est sélectionnée sans perdre l'identifiant ni le code",
            ReferenceEquals(shell.Dialog, userForm) && staffField.Choice?.Value == newStaffId.ToString()
            && userForm.Text("identifiant") == "alice.test" && userForm.Text("motDePasse") == "Exemple2026!");
        // Matérialiser le vrai contrôle Avalonia sur un petit écran : le champ n'est ni vide ni désactivé.
        var userView = new FormView { DataContext = userForm };
        var userWindow = new Window { Width = 360, Height = 740, Content = userView };
        try
        {
            userWindow.Show();
            Pump();
            var selector = userView.GetVisualDescendants().OfType<ComboBox>()
                .FirstOrDefault(x => AutomationProperties.GetName(x) == staffField.Caption);
            Check("Compte enseignant : le vrai sélecteur natif contient la fiche et reste interactif",
                selector is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true }
                && selector.ItemCount == 1 && selector.SelectedItem is ChoiceItem selectedTeacher
                && selectedTeacher.Value == newStaffId.ToString());
        }
        finally { userWindow.Close(); }
        Wait(userForm.Submit.ExecuteAsync());
        Wait(openingUser);
        var userWrite = server.Writes.Last(w => w.Path == "/api/utilisateurs");
        using var userPayload = JsonDocument.Parse(userWrite.Body);
        Check("Compte enseignant : seul l'identifiant réel de la fiche est transmis au serveur",
            userPayload.RootElement.GetProperty("staffMemberId").GetGuid() == newStaffId
            && !userPayload.RootElement.GetProperty("juryAccess").GetBoolean());
        // Une longue liste est filtrée localement ; une sélection masquée ne doit pas produire d'association.
        for (var i = 1; i <= 7; i++)
            staffRows.Add(new StaffDto(Guid.NewGuid(), $"ENS-{i}", "RECETTE", "", $"Personne {i}", "F", "Enseignant",
                null, null, new DateOnly(2025, 1, 1), null, 0m, true));
        var openingSearchAccount = UsersPage.NewUserAsync(shell);
        Until(() => shell.Dialog is FormViewModel { Title: "Nouvel utilisateur" });
        var searchAccount = (FormViewModel)shell.Dialog!;
        searchAccount.Find("role").Choice = searchAccount.Find("role").Options.Single(x => x.Value == "Enseignant");
        var searchTeacher = searchAccount.Find("rechercheEnseignant");
        var searchSelector = searchAccount.Find("enseignant");
        Until(() => searchTeacher.Visible && searchSelector.Options.Count == 8);
        searchAccount.Find("nom").Text = "Test recherche";
        searchAccount.Find("identifiant").Text = "test.recherche";
        searchAccount.Find("motDePasse").Text = "Exemple2026!";
        var priorReads = server.Reads.Count(path => path is "/api/personnel" or "/api/utilisateurs");
        searchTeacher.Text = "ens-3";
        Check("Compte enseignant : le filtre local trouve la fiche par numéro sans nouvelle lecture",
            searchSelector.Options.Count == 1 && server.Reads.Count(path => path is "/api/personnel" or "/api/utilisateurs") == priorReads);
        searchSelector.Choice = searchSelector.Options.Single();
        searchTeacher.Text = "aucun résultat";
        Check("Compte enseignant : une ancienne sélection masquée ne peut pas être enregistrée",
            !searchSelector.HasOptions && searchSelector.Choice is null && !searchAccount.Validate());
        searchTeacher.Text = "";
        Check("Compte enseignant : effacer le filtre rétablit la liste", searchSelector.Options.Count == 8);
        searchAccount.Cancel.Execute(null);
        Wait(openingSearchAccount);
        CheckMobileResume(server, Check);
        File.WriteAllLines(Path.Combine(output, "fonctionnement-verifie.txt"), report);
        Console.WriteLine(string.Join(Environment.NewLine, report));
    }

    private static void CheckMobileResume(ScenarioServer server, Action<string, bool> check)
    {
        var foreground = true;
        var previousForeground = Platform.IsInForeground;
        var previousMobile = Platform.IsMobile;
        using var api = new ScoliaClient(server.Address);
        var shell = new ShellViewModel(api, new Preferences { Animations = false, LockMinutes = 5 });
        var view = new MainView { DataContext = shell };
        var window = new Window { Width = 360, Height = 760, Content = view };
        Platform.IsInForeground = () => foreground;
        Platform.IsMobile = true;
        try
        {
            shell.Login.OpenSharedSchool.Execute(null);
            var login = shell.SharedSchool!;
            login.School = "test";
            shell.CheckIdle(DateTime.UtcNow.AddMinutes(20));
            check("Veille : le formulaire central non connecté conserve la saisie", ReferenceEquals(shell.SharedSchool, login) && login.School == "test");
            login.Close.Execute(null);

            var flags = BindingFlags.NonPublic | BindingFlags.Instance;
            var activity = typeof(ShellViewModel).GetField("lastActivity", flags)!;
            typeof(ShellViewModel).GetField("session", flags)!.SetValue(shell,
                new SessionDto(Guid.NewGuid(), "test", "Test", "Secretariat", "Secrétariat",
                    [Perm.PaymentsCreate], false, "Démonstration", "TEST", "2026-2027", "FC", "243"));
            var page = new ResumeProbe(shell);
            Wait(shell.Open(() => page));
            window.Show();
            foreground = false;
            Wait(shell.RefreshQuietlyAsync());
            check("Reprise : une synchronisation en arrière-plan laisse la page intacte", page.Loads == 1 && shell.RemoteWaiting);
            foreground = true;
            Platform.NotifyAppResumed();
            Wait(shell.RefreshQuietlyAsync());
            check("Retour court : la page reste affichée et une actualisation attend le prochain geste",
                !shell.IsLocked && ReferenceEquals(shell.Current, page) && page.Loads == 1 && shell.RemoteWaiting);
            var scrollRestored = false;
            shell.KeepScrollPosition = () => () => scrollRestored = true;
            var operation = Signal();
            var running = shell.Run(() => operation.Task);
            Until(() => shell.Working);
            foreground = false;
            activity.SetValue(shell, DateTime.UtcNow.AddMinutes(-6));
            shell.NoteActivity();
            foreground = true;
            Platform.NotifyAppResumed();
            check("Reprise : verrou immédiat après le délai, au-dessus du traitement", shell.ShowLockScreen && !shell.Working);
            Pump();
            check("Veille : le déverrouillage reste interactif, les commandes derrière sont désactivées",
                view.FindControl<ContentControl>("LockHost") is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true }
                && view.FindControl<Grid>("WorkArea") is { IsEffectivelyEnabled: false });
            Wait(shell.RefreshQuietlyAsync());
            check("Veille : la page ne se recharge pas derrière le verrou", page.Loads == 1 && shell.RemoteWaiting);

            shell.Unlock();
            check("Déverrouillage : la même page reprend et conserve la position", ReferenceEquals(shell.Current, page) && scrollRestored);
            operation.SetResult();
            Wait(running);
            var form = new FormViewModel("Confirmation de recette");
            form.Add("montant", "Montant", value: "12500");
            var confirming = shell.Ask(form);
            Wait(shell.RefreshQuietlyAsync());
            shell.LockNow();
            shell.Unlock();
            check("Reprise : le formulaire d'encaissement garde sa saisie", ReferenceEquals(shell.Dialog, form) && form.Text("montant") == "12500" && page.Loads == 1);
            form.Cancel.Execute(null);
            Wait(confirming);
            Wait(shell.ApplyRemoteCommand.ExecuteAsync());
            check("Reprise : les données en attente restent actualisables", page.Loads > 1 && !shell.RemoteWaiting);
        }
        finally
        {
            window.Close();
            Platform.IsInForeground = previousForeground;
            Platform.IsMobile = previousMobile;
            Wait(shell.DisposeAsync().AsTask());
        }
    }

    private sealed class ResumeProbe(ShellViewModel shell) : PageViewModel(shell)
    {
        public override string Title => "Opération de recette";
        public int Loads { get; private set; }
        public override Task LoadAsync()
        {
            Loads++;
            return Task.CompletedTask;
        }
    }

    private static AssessmentRowVm Row(AssessmentDto a) => new(a.Id, a.Title, a.Kind, "1", "", "20", "1", "0", a);
    private static CourseRowVm Course(CourseDto c) => new(c.Id, "1", c.Name, "1", "30", "20", "", 1, c);
    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static void Until(Func<bool> predicate)
    {
        var limit = DateTime.UtcNow.AddSeconds(15);
        while (!predicate()) { if (DateTime.UtcNow > limit) throw new TimeoutException("Le scénario fonctionnel ne se termine pas."); Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
        Dispatcher.UIThread.RunJobs();
    }
    private static void Wait(Task task) { Until(() => task.IsCompleted); task.GetAwaiter().GetResult(); }
    private static void Pump() { for (var i = 0; i < 40; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); } }
}

internal sealed class ScenarioServer : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly HttpListener listener = new();
    public Uri Address { get; }
    public int StatusCode { get; set; } = 200;
    public Func<HttpListenerRequest, Task<object>> Reply { get; set; } = _ => Task.FromResult<object>(new { revision = 0 });
    public ConcurrentQueue<string> Reads { get; } = new();
    public ConcurrentQueue<(string Path, string Body)> Writes { get; } = new();
    public ScenarioServer()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start(); var port = ((IPEndPoint)probe.LocalEndpoint).Port; probe.Stop();
        Address = new Uri($"http://127.0.0.1:{port}/"); listener.Prefixes.Add(Address.AbsoluteUri); listener.Start(); _ = Serve();
    }
    private async Task Serve()
    {
        while (listener.IsListening)
        {
            HttpListenerContext context;
            try { context = await listener.GetContextAsync(); }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException) { return; }
            _ = Respond(context);
        }
    }
    private async Task Respond(HttpListenerContext context)
    {
        try
        {
            if (context.Request.HttpMethod == "GET") Reads.Enqueue(context.Request.RawUrl!);
            else { using var reader = new StreamReader(context.Request.InputStream); Writes.Enqueue((context.Request.RawUrl!, await reader.ReadToEndAsync())); }
            var reply = await Reply(context.Request);
            context.Response.StatusCode = StatusCode;
            var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(reply, JsonOptions));
            context.Response.ContentType = "application/json"; context.Response.ContentLength64 = bytes.Length;
            await context.Response.OutputStream.WriteAsync(bytes); context.Response.Close();
        }
        catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or IOException) { }
    }
    public void Dispose() => listener.Close();
}
