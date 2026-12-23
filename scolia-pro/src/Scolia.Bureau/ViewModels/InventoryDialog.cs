using System.Globalization;
using Scolia.Bureau.Api;
using Scolia.Bureau.Infrastructure;

namespace Scolia.Bureau.ViewModels;

internal sealed record InventoryArticle(Guid Id, string Code, string Name, string Unit, int Balance);
internal sealed record InventorySearch(bool CanEdit, DateOnly Today, IReadOnlyList<InventoryArticle> Items, bool More);
internal sealed record InventoryMovement(DateOnly Date, string Kind, int Delta, int BalanceAfter, string Reason, string? CreatedBy);
internal sealed record InventoryHistory(InventoryArticle Item, IReadOnlyList<InventoryMovement> Movements, bool More);

internal static class InventoryDialog
{
    public static async Task OpenAsync(ShellViewModel shell)
    {
        var account = shell.Session;
        var scope = shell.Api.Offline;
        bool Current() => ReferenceEquals(account, shell.Session) && ReferenceEquals(scope, shell.Api.Offline);
        string q = "";
        while (Current())
        {
            var report = await shell.Api.GetFreshAsync<InventorySearch>("api/depenses/inventaire" + ScoliaClient.Query(("q", q)));
            if (!Current()) return;
            string? operation = null;
            Guid? articleId = null;
            var form = new FormViewModel("Inventaire du matériel",
                "Stock indépendant de la caisse. " + (report.More ? "Plus de 50 articles : affinez la recherche." : $"{report.Items.Count} article(s)."), f =>
            {
                operation = f.ChoiceValue("operation");
                q = f.OptionalText("q") ?? "";
                if (f.Find("article").Visible && Guid.TryParse(f.ChoiceValue("article"), out var id)) articleId = id;
                return Task.FromResult(true);
            }) { SubmitText = "Continuer" };
            var ops = new List<ChoiceItem> { new("search", "Rechercher"), new("history", "Historique de l'article") };
            if (report.CanEdit) { ops.Add(new("create", "Nouvel article")); ops.Add(new("move", "Enregistrer un mouvement")); }
            ConfigureSelection(form, q, ops, report.Items.Select(x => new ChoiceItem(x.Id.ToString(),
                $"{x.Code} · {x.Name} · {x.Balance} {x.Unit}")).ToList());
            if (!await shell.Ask(form) || !Current()) return;
            if (operation == "search") continue;
            if (operation == "create" && report.CanEdit)
            {
                await CreateAsync(shell, Current);
                continue;
            }
            if (report.Items.SingleOrDefault(x => x.Id == articleId) is not { } article)
            { shell.Notify("Sélectionnez un article."); continue; }
            if (operation == "history")
            {
                var history = await shell.Api.GetFreshAsync<InventoryHistory>($"api/depenses/inventaire/{article.Id}/mouvements");
                if (!Current()) return;
                var rows = history.Movements.Select(m => $"{Format.Date(m.Date)} · {m.Kind} {m.Delta:+0;-0} · solde {m.BalanceAfter} · {m.Reason}").ToList();
                await shell.Confirm("Historique : " + article.Name,
                    $"Stock actuel : {history.Item.Balance} {history.Item.Unit}\n" +
                    (rows.Count == 0 ? "Aucun mouvement." : string.Join(Environment.NewLine, rows)) +
                    (history.More ? "\n100 derniers mouvements affichés." : ""), "Fermer");
            }
            if (operation == "move" && report.CanEdit) await MoveAsync(shell, article, report.Today, Current);
        }
    }

    // Le champ article n’est utile que pour une consultation ou une opération sur un stock existant.
    internal static void ConfigureSelection(FormViewModel form, string q, IReadOnlyList<ChoiceItem> operations, IReadOnlyList<ChoiceItem> articles)
    {
        var action = form.AddChoice("operation", "Que souhaitez-vous faire ?", operations, "search", required: true);
        var search = form.Add("q", "Recherche par code ou désignation", value: q,
            hint: "Laissez vide pour afficher tous les articles.");
        var article = form.AddChoice("article", "Article", articles, required: true);
        void Refresh()
        {
            var needsArticle = action.Choice?.Value is "history" or "move";
            article.Visible = needsArticle;
            article.Required = needsArticle;
            search.Visible = action.Choice?.Value == "search";
        }
        form.Changed = field => { if (field == action) Refresh(); };
        Refresh();
    }

    private static async Task CreateAsync(ShellViewModel shell, Func<bool> current)
    {
        var id = Guid.NewGuid();
        var form = new FormViewModel("Nouvel article", "La quantité initiale est zéro. Enregistrez ensuite une entrée justifiée.", async f =>
        {
            if (!current()) return false;
            await shell.Api.SendAsync(HttpMethod.Post, "api/depenses/inventaire",
                new { requestId = id, code = f.Text("code"), name = f.Text("name"), unit = f.Text("unit") });
            shell.Notify("Article créé.");
            return true;
        }) { SubmitText = "Créer" };
        form.Add("code", "Code unique", required: true);
        form.Add("name", "Désignation", required: true);
        form.Add("unit", "Unité (pièce, boîte, paquet…)", required: true);
        await shell.Ask(form);
    }

    private static async Task MoveAsync(ShellViewModel shell, InventoryArticle article, DateOnly today, Func<bool> current)
    {
        var id = Guid.NewGuid();
        var form = new FormViewModel("Mouvement : " + article.Name,
            $"Stock affiché : {article.Balance} {article.Unit}. Date serveur : {Format.Date(today)}. Toute correction conserve l'historique.", async f =>
        {
            if (!current()) return false;
            if (!int.TryParse(f.Text("quantite"), NumberStyles.Integer, CultureInfo.CurrentCulture, out var count) || count <= 0)
            { f.Find("quantite").Error = "Saisissez une quantité entière positive."; return false; }
            var kind = f.ChoiceValue("kind");
            var delta = kind is "Sortie" or "Correction-" ? -count : count;
            await shell.Api.SendAsync(HttpMethod.Post, $"api/depenses/inventaire/{article.Id}/mouvements",
                new { requestId = id, date = today, kind = kind is "Correction+" or "Correction-" ? "Correction" : kind, delta, reason = f.Text("motif") });
            shell.Notify("Mouvement enregistré.");
            return true;
        }) { SubmitText = "Enregistrer" };
        form.AddChoice("kind", "Type", [new("Entree", "Entrée"), new("Sortie", "Sortie"), new("Correction+", "Correction positive"), new("Correction-", "Correction négative")], required: true);
        form.Add("quantite", "Quantité entière", required: true);
        form.Add("motif", "Motif obligatoire", FieldKind.Multiline, required: true);
        await shell.Ask(form);
    }
}
