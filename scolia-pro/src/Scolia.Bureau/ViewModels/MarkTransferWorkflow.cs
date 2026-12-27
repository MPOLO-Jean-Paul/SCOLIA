using System.Globalization;
using System.Xml;
using Scolia.Bureau.Api;
using Scolia.Bureau.Infrastructure;
using Scolia.Bureau.Ribbon;

namespace Scolia.Bureau.ViewModels;

internal static class MarkTransferWorkflow
{
    private const string Endpoint = "api/deliberation/cotes/transfert";

    public static async Task ExportAsync(ShellViewModel shell)
    {
        var account = shell.Session;
        if (!shell.TeacherOnly || account is null || account.MustChangePassword || string.IsNullOrWhiteSpace(account.CurrentYear))
        { shell.Notify("Ouvrez votre session enseignant et choisissez votre code d'accès définitif."); return; }
        var store = shell.Api.Offline;
        var generation = store?.ReadGeneration;
        bool Current() => ReferenceEquals(shell.Session, account) && ReferenceEquals(shell.Api.Offline, store)
            && store?.ReadGeneration == generation && shell.IsLoggedIn && !shell.IsLocked;
        if (shell.SaveWorkbookHandler is not { } save)
        { shell.Notify("Enregistrement Excel indisponible sur cet appareil."); return; }
        var settings = await shell.Api.GetAsync<DeliberationSettingsDto>("api/deliberation/reglages");
        if (!Current()) return;
        if (!settings.TeacherDownloads)
        { shell.Notify("Le téléchargement de cotes n'est pas autorisé par le secrétariat."); return; }
        var courses = await shell.Api.GetAsync<List<TeacherCourseDto>>("api/deliberation/mes-cours");
        if (!Current()) return;
        var pendingBefore = store?.Outbox() ?? [];
        var rejected = store?.Conflicts().Count(p => p.Path == "api/deliberation/cotes-par-code") ?? 0;
        var rows = new List<MarkTransferRow>();
        var missing = new List<string>();
        foreach (var assignment in courses)
        {
            foreach (var kind in TeacherMarkTransfer.Kinds(assignment.Course.Semester))
            {
                if (!Current()) return;
                var path = "api/deliberation/feuille" + ScoliaClient.Query(
                    ("coursId", assignment.Course.Id), ("nature", kind), ("anonyme", "true"));
                MarkSheetDto sheet;
                try { sheet = await shell.Api.GetAsync<MarkSheetDto>(path); }
                catch (OfflineException)
                {
                    missing.Add($"{assignment.Promotion} · {assignment.Course.Name} · {kind}");
                    continue;
                }
                if (!Current()) return;
                // Pas de noms, de matricules ou de valeurs calculées automatiquement dans le fichier.
                rows.AddRange(TeacherMarkTransfer.Graded(assignment, kind, sheet));
                if (rows.Count > MarkTransferWorkbook.MaxRows)
                    throw new InvalidDataException("Le nombre de cotes dépasse la capacité du transfert (30 000).");
            }
        }
        if (!Current()) return;
        // Enregistrements durables encore en attente d'envoi, notamment après redémarrage.
        // Les opérations nouvelles prennent priorité sur l'instantané de départ.
        var pending = pendingBefore.Concat(store?.Outbox() ?? []).DistinctBy(p => p.Id).ToArray();
        TeacherMarkTransfer.RequirePendingIncluded(pending, rows);
        if (rows.Count == 0)
        {
            shell.Notify(missing.Count > 0 ? "Aucune cote disponible. Certaines feuilles n'ont pas encore été téléchargées."
                : "Aucune cote enregistrée à exporter.");
            return;
        }
        var sorted = rows.OrderBy(r => r.Promotion, StringComparer.CurrentCulture).ThenBy(r => r.Course, StringComparer.CurrentCulture)
            .ThenBy(r => r.Code, StringComparer.Ordinal).ThenBy(r => r.Kind, StringComparer.Ordinal).ToArray();
        var promotions = sorted.Select(r => r.PromotionId).Distinct().Count();
        var courseCount = sorted.Select(r => r.CourseId).Distinct().Count();
        var message = $"{sorted.Length} cote(s) réelles · {promotions} promotion(s) · {courseCount} cours. Aucun nom et aucune cote vide dans le fichier."
            + "\nLe secrétariat contrôlera le classeur avant importation. Enregistrer le classeur ne remet pas officiellement les feuilles."
            + (rejected > 0 ? $"\n{rejected} opération(s) refusée(s) par le serveur sont à résoudre dans la synchronisation ; elles ne sont pas assimilées à des cotes validées." : "")
            + (missing.Count == 0 ? "" : $"\n\nAttention : {missing.Count} feuille(s) n'ont pas été copiées sur cet appareil. Export partiel des cotes disponibles :\n"
                + string.Join("\n", missing.Take(6)) + (missing.Count > 6 ? "\n…" : ""));
        if (!await shell.Confirm(missing.Count == 0 ? "Exporter toutes mes cotes" : "Exporter les cotes disponibles", message, "Enregistrer Excel")) return;
        if (!Current()) return;
        var request = new MarkTransferRequest(1, account.CurrentYear!, account.Id, sorted);
        var bytes = await Task.Run(() => MarkTransferWorkbook.Write(request));
        if (!Current()) return;
        var pathSaved = await save($"cotes-anonymes-{DateTime.Now:yyyyMMdd-HHmmss}.xlsx", bytes, Current, CancellationToken.None);
        if (pathSaved is not null && Current())
            shell.Notify($"Classeur { (missing.Count > 0 ? "partiel" : "de transfert") } enregistré : {sorted.Length} cote(s).");
    }

    public static async Task<bool> ImportAsync(ShellViewModel shell)
    {
        var account = shell.Session;
        if (account is null || !shell.Can(Perm.DeliberationManage) || !shell.Can(Perm.AcademicsWrite))
        { shell.Notify("Le transfert est réservé au secrétariat autorisé."); return false; }
        if (!shell.Api.IsOnline) { shell.Notify("Reconnectez-vous au serveur pour vérifier et importer les cotes. Aucun import hors ligne."); return false; }
        var store = shell.Api.Offline;
        var generation = store?.ReadGeneration;
        bool Current() => ReferenceEquals(shell.Session, account) && ReferenceEquals(shell.Api.Offline, store)
            && store?.ReadGeneration == generation && shell.IsLoggedIn && !shell.IsLocked;
        if (shell.PickFileHandler is not { } pick) { shell.Notify("Sélection de fichier indisponible."); return false; }
        var picked = await pick([".xlsx"]);
        if (picked is null || !Current()) return false;
        MarkTransferRequest request;
        try { request = await Task.Run(() => MarkTransferWorkbook.Read(picked.Data)); }
        catch (Exception ex) when (ex is InvalidDataException or XmlException or InvalidOperationException or IOException)
        { shell.Notify($"Classeur non importé : {ex.Message}"); return false; }
        if (!Current()) return false;
        if (!string.Equals(request.AcademicYear, account.CurrentYear, StringComparison.Ordinal))
        { shell.Notify("Ce classeur appartient à une autre année scolaire."); return false; }
        var preview = await shell.Api.SendAsync<MarkTransferResult>(HttpMethod.Post, Endpoint, request);
        if (!Current()) return false;
        if (preview is null || !Matches(request, preview) || preview.Applied || preview.Saved != 0)
        { shell.Notify("Le serveur n'a pas fourni un aperçu complet. Aucun import effectué."); return false; }
        var problems = DescribeProblems(preview);
        var summary = $"{request.Rows.Count} cote(s) dans le classeur · {request.Rows.Select(r => r.PromotionId).Distinct().Count()} promotion(s) · "
            + $"{request.Rows.Select(r => r.CourseId).Distinct().Count()} cours.\n"
            + $"{preview.Ready} à enregistrer · {preview.Unchanged} identique(s) · {preview.Problems} anomalie(s).";
        if (preview.Problems > 0)
        {
            await shell.Confirm("Import bloqué — aucune cote modifiée", summary + "\n\n" + problems
                + "\n\nRéglez les anomalies à la source, puis choisissez à nouveau le classeur.", "Fermer");
            return false;
        }
        if (preview.Ready == 0)
        { await shell.Confirm("Cotes déjà présentes", summary + "\nAucune écriture nécessaire.", "Fermer"); return false; }
        if (!await shell.Confirm("Importer les cotes vérifiées", summary
            + "\nLes cotes déjà présentes sont conservées. Le serveur contrôlera de nouveau toutes les lignes avant l'enregistrement.", "Importer")) return false;
        if (!Current() || !shell.Api.IsOnline) return false;
        var result = await shell.Api.SendAsync<MarkTransferResult>(HttpMethod.Post, Endpoint, request with { Apply = true });
        if (!Current()) return false;
        if (result is null || !Matches(request, result) || !result.Applied || result.Problems > 0 || result.Saved + result.Unchanged != request.Rows.Count)
        {
            await shell.Confirm("Import non confirmé", "Aucune cote restaurée confirmée. Relancez l'aperçu.\n" + (result is null ? "" : DescribeProblems(result)), "Fermer");
            return false;
        }
        shell.Notify($"{result.Saved} cote(s) restaurées · {result.Unchanged} inchangée(s).");
        return true;
    }

    private static bool Matches(MarkTransferRequest request, MarkTransferResult result) =>
        result.Lines is not null && result.Lines.Count == request.Rows.Count &&
        result.Ready + result.Unchanged + result.Problems == request.Rows.Count &&
        result.Lines.Select((line, i) => line.Line == i + 2 && line.CourseId == request.Rows[i].CourseId
            && line.Kind == request.Rows[i].Kind && line.Code == request.Rows[i].Code
            && line.Value == request.Rows[i].Value).All(x => x);

    private static string DescribeProblems(MarkTransferResult result) => string.Join("\n",
        result.Lines.Where(l => l.Status is not ("À enregistrer" or "Inchangée")).Take(12)
            .Select(l => $"Ligne {l.Line} · {l.Code} · {l.Kind} · {l.Value.ToString(CultureInfo.CurrentCulture)} : {l.Message ?? l.Status}"))
        + (result.Problems > 12 ? $"\n… {result.Problems - 12} autre(s) anomalie(s)." : "");
}
