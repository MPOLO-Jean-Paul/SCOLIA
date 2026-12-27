using System.Collections.ObjectModel;
using System.Windows.Input;
using Material.Icons;
using Scolia.Bureau.Api;
using Scolia.Bureau.Infrastructure;

namespace Scolia.Bureau.ViewModels;

/// <summary>
/// Bouton d'en-tête de page : Nouveau, Actualiser, Exporter. Une action de ligne agit sur la ligne choisie du tableau :
/// elle apparaît aussi au clic droit sur cette ligne, et l'action par défaut part d'un double-clic.
/// </summary>
public sealed record ActionVm(string Label, MaterialIconKind Icon, ICommand Command, bool Primary = false, bool Danger = false,
    bool Row = false, bool Default = false, bool MenuOnly = false)
{
    /// <summary>Bouton bleu : action principale qui n'est pas destructrice.</summary>
    public bool IsPrimary => Primary && !Danger;

    /// <summary>Info-bulle : ce que fait l'action, sur quoi elle agit, et ce qui protège une action définitive.</summary>
    public string Hint => Label switch
    {
        "Actualiser" => "Recharge les données de la page depuis le serveur.",
        "Tout cocher" => "Coche toutes les lignes affichées.",
        "Tout décocher" => "Décoche toutes les lignes.",
        "Excel" => "Enregistre la liste affichée en Excel dans Téléchargements.",
        "PDF" => "Enregistre la liste affichée en PDF dans Téléchargements.",
        "Imprimer" => "Prépare le document de la page pour l'impression.",
        _ => Row
            ? $"{Label} : agit sur la ligne choisie du tableau. Même commande au clic droit sur la ligne{(Default ? ", ou double-clic" : string.Empty)}."
            : Danger ? $"{Label} : action définitive. Un récapitulatif demande votre confirmation."
            : $"{Label}.",
    };
}

/// <summary>Écran de l'application. Chaque écran charge ses données et publie ses actions dans l'en-tête.</summary>
/// <summary>
/// Barre d'action fixe en bas de l'écran : le total et le bouton qui valide restent toujours visibles,
/// même quand le formulaire est long (encaisser, lot, appel). Le cadre du téléphone et la fenêtre de
/// l'ordinateur la dessinent hors de la zone qui défile.
/// </summary>
public sealed class StickyBarVm(string label, ICommand command) : Observable
{
    private bool visible;
    private bool canRun;
    private string title = string.Empty;
    private string value = string.Empty;
    private string detail = string.Empty;

    public string Label { get; } = label;
    public ICommand Command { get; } = command;
    public bool IsVisible { get => visible; set => Set(ref visible, value); }
    public bool CanRun { get => canRun; set => Set(ref canRun, value); }
    /// <summary>Petit libellé au-dessus du montant, par exemple « Total à encaisser ».</summary>
    public string Title { get => title; set => Set(ref title, value); }
    /// <summary>Montant ou nombre principal, en gras.</summary>
    public string Value { get => value; set => Set(ref this.value, value); }
    /// <summary>Précision sous le montant, ou ce qu'il reste à faire pour pouvoir valider.</summary>
    public string Detail { get => detail; set { if (Set(ref detail, value)) Raise(nameof(HasDetail)); } }
    public bool HasDetail => detail.Length > 0;
}

public abstract class PageViewModel : Observable
{
    /// <summary>Barre d'action fixe de l'écran, ou rien.</summary>
    public StickyBarVm? Sticky { get; protected init; }

    /// <summary>Boutons visibles au plus dans l'en-tête : l'action principale et une autre, le reste dans « Plus ».</summary>
    private const int MaxVisible = 2;
    /// <summary>Nombre de boutons fixé par la largeur de la fenêtre ; -1 tant qu'elle ne l'a pas mesuré.</summary>
    private int visibleCount = -1;
    private IReadOnlyList<ActionVm>? headerActions;
    private IReadOnlyList<ActionVm>? visibleActions;
    private IReadOnlyList<ActionVm>? moreActions;
    private bool busy;
    private bool lastLoadSucceeded;
    private TaskCompletionSource? refreshCompletion;

    protected PageViewModel(ShellViewModel shell)
    {
        Shell = shell;
        Actions.CollectionChanged += (_, _) =>
        {
            headerActions = null;
            visibleActions = null;
            moreActions = null;
            Raise(nameof(HeaderActions));
            Raise(nameof(VisibleActions));
            Raise(nameof(MoreActions));
            Raise(nameof(HasMoreActions));
            Raise(nameof(HasHeaderActions));
            Raise(nameof(PrimaryAction));
            Raise(nameof(HasPrimaryAction));
        };
    }

    protected ShellViewModel Shell { get; }
    private GuidePanelVm? guidance;
    public GuidePanelVm Guidance => guidance ??= new GuidePanelVm(Shell, GetType());
    internal void RefreshGuidance() => guidance?.Refresh();

    public abstract string Title { get; }
    /// <summary>Titre affiché en tête de page : le titre de l'écran, sauf l'accueil qui salue l'utilisateur.</summary>
    public virtual string Heading => Title;
    public virtual string Subtitle => string.Empty;
    public virtual MaterialIconKind Glyph => MaterialIconKind.FileDocumentOutline;
    public MaterialIconKind FeatureGlyph => FeatureVisuals.ForPage(GetType(), Glyph);
    public ObservableCollection<ActionVm> Actions { get; } = [];
    /// <summary>L'action principale et les plus courantes, affichées en boutons.</summary>
    public IReadOnlyList<ActionVm> VisibleActions => visibleActions ??= Array.AsReadOnly(HeaderActions.Take(Shown).ToArray());
    /// <summary>Les autres actions, rangées dans le menu « Plus » pour garder un en-tête net.</summary>
    public IReadOnlyList<ActionVm> MoreActions => moreActions ??= Array.AsReadOnly(HeaderActions.Skip(Shown).ToArray());
    public bool HasMoreActions => Shown < HeaderActions.Count;

    /// <summary>Actions de l'en-tête : toutes, sauf celles réservées au clic droit sur une ligne.</summary>
    /// <remarks>L'action principale vient toujours en tête : en fenêtre étroite, c'est elle qui reste visible.</remarks>
    public IReadOnlyList<ActionVm> HeaderActions => headerActions ??=
        Array.AsReadOnly(Actions.Where(a => !a.MenuOnly).OrderByDescending(a => a.IsPrimary).ToArray());
    public bool HasHeaderActions => HeaderActions.Count > 0;

    /// <summary>
    /// Action principale de la page (« Nouvelle section », « Nouvelle inscription »…) : sur le téléphone, un bouton visible
    /// dans la barre, comme le bouton d'ajout de la barre de navigation d'iOS, au lieu d'être caché dans « ⋯ ».
    /// </summary>
    public ActionVm? PrimaryAction => Actions.FirstOrDefault(a => a.IsPrimary && !a.Row && !a.MenuOnly);
    public bool HasPrimaryAction => PrimaryAction is not null;

    /// <summary>Nombre de boutons affichés : la place mesurée, ou par défaut trois boutons et le menu pour les autres.</summary>
    private int Shown
    {
        get
        {
            var count = HeaderActions.Count;
            return visibleCount >= 0 ? Math.Min(visibleCount, count) : count <= MaxVisible + 1 ? count : MaxVisible;
        }
    }

    /// <summary>
    /// Fenêtre étroite : la fenêtre indique combien de boutons tiennent à côté du titre. Les autres passent dans
    /// le menu « Plus », sans jamais recouvrir le titre de la page.
    /// </summary>
    public void FitActions(int count)
    {
        count = Math.Clamp(count, 0, MaxVisible + 1);
        if (count == visibleCount) return;
        var previous = Shown;
        visibleCount = count;
        if (previous == Shown) return;
        visibleActions = null;
        moreActions = null;
        Raise(nameof(VisibleActions));
        Raise(nameof(MoreActions));
        Raise(nameof(HasMoreActions));
    }
    public bool Busy { get => busy; protected set => Set(ref busy, value); }

    private bool loadedOnce;
    private bool showSkeleton;
    /// <summary>Délai avant les silhouettes : une page rapide n'en montre jamais, donc aucun clignotement.</summary>
    public static readonly TimeSpan SkeletonDelay = TimeSpan.FromMilliseconds(150);
    /// <summary>Premier chargement un peu long : des cartes grises animées tiennent la place du contenu.</summary>
    public bool ShowSkeleton { get => showSkeleton; private set => Set(ref showSkeleton, value); }

    /// <summary>Écran de téléphone : certaines pages montrent alors une présentation en lignes au lieu d'un tableau large.</summary>
    public bool Phone => Shell.Phone;
    public bool NotPhone => !Shell.Phone;

    public void PhoneChanged()
    {
        Raise(nameof(Phone));
        Raise(nameof(NotPhone));
    }

    /// <summary>L'écran quitte l'affichage : il rend les actions qu'il avait réservées.</summary>
    public virtual void Left() { }

    /// <summary>L'écran revient à l'affichage, par exemple avec le bouton Retour.</summary>
    public virtual void Entered() { }

    /// <summary>
    /// Recharge après une écriture d'un autre poste : sans notification, et la ligne choisie reste choisie
    /// (retrouvée par son identifiant dans la nouvelle liste).
    /// </summary>
    public async Task RefreshQuietlyAsync()
    {
        // Une actualisation déjà couverte ne doit pas relancer la restauration de sélection.
        if (refreshCompletion is not null) return;
        var selected = GetType().GetProperty("Selected");
        var before = selected?.GetValue(this);
        var key = Identity(before);
        await RefreshCoreAsync(quiet: true);
        if (!lastLoadSucceeded || selected is not { CanWrite: true } || before is null || key is null) return;
        // Une autre ligne a été choisie pendant la requête : la décision du lecteur prime.
        if (selected.GetValue(this) is { } now && !ReferenceEquals(now, before)) return;
        foreach (var property in GetType().GetProperties())
        {
            if (property.PropertyType == typeof(string) || !typeof(System.Collections.IEnumerable).IsAssignableFrom(property.PropertyType) || property.GetIndexParameters().Length > 0) continue;
            if (property.GetValue(this) is not System.Collections.IEnumerable items) continue;
            var match = items.Cast<object?>().FirstOrDefault(o => o is not null && o.GetType() == before.GetType() && Identity(o) == key);
            if (match is null) continue;
            selected.SetValue(this, match);
            return;
        }
    }

    private static string? Identity(object? row)
    {
        if (row is null) return null;
        foreach (var name in new[] { "Id", "EnrollmentId", "StudentId", "Number", "Matricule", "Key" })
            if (row.GetType().GetProperty(name)?.GetValue(row) is { } value) return value.ToString();
        return null;
    }

    /// <summary>Charge les données depuis le serveur. Chaque écran le redéfinit.</summary>
    public virtual Task LoadAsync() => Task.CompletedTask;

    /// <summary>Recharge l'écran et signale les erreurs sans interrompre l'interface.</summary>
    public Task RefreshAsync() => RefreshCoreAsync(quiet: false);

    /// <summary>Un retour rapide vers un onglet déjà en cours de lecture réutilise la lecture existante.</summary>
    internal Task RefreshForPhoneTabAsync() => refreshCompletion?.Task ?? RefreshCoreAsync(quiet: false);

    private async Task RefreshCoreAsync(bool quiet)
    {
        // Les événements du direct et le contrôle périodique peuvent arriver ensemble.
        // Un seul chargement à la fois ; une mise à jour silencieuse déjà couverte n'en relance pas un autre.
        while (refreshCompletion is { } pending)
        {
            if (quiet) return;
            await pending.Task;
        }
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        refreshCompletion = completion;
        if (!quiet) Busy = true;
        using var skeletonCancellation = !quiet && !loadedOnce ? new CancellationTokenSource() : null;
        if (skeletonCancellation is not null)
            _ = ShowSkeletonAfterDelayAsync(completion, skeletonCancellation.Token);
        lastLoadSucceeded = false;
        try
        {
            await LoadAsync();
            lastLoadSucceeded = true;
        }
        catch (ApiException ex) { if (!quiet && IsDisplayed) Shell.Notify(ex.Message); }
        catch (HttpRequestException) { if (!quiet && IsDisplayed) Shell.Notify("Le serveur SCOLIA ne répond pas."); }
        catch (Exception ex) when (ex is not OperationCanceledException) { if (!quiet && IsDisplayed) Shell.Notify($"Erreur inattendue : {ex.Message}"); }
        finally
        {
            skeletonCancellation?.Cancel();
            if (!quiet) Busy = false;
            loadedOnce = true;
            ShowSkeleton = false;
            refreshCompletion = null;
            completion.TrySetResult();
        }
    }

    private async Task ShowSkeletonAfterDelayAsync(TaskCompletionSource completion, CancellationToken token)
    {
        try
        {
            await Task.Delay(SkeletonDelay, token);
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (!token.IsCancellationRequested && ReferenceEquals(refreshCompletion, completion) &&
                    Busy && !loadedOnce && ReferenceEquals(Shell.Current, this))
                    ShowSkeleton = true;
            });
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    /// <summary>Imprime le document affiché, quand l'écran en a un.</summary>
    public virtual Task PrintAsync()
    {
        Shell.Notify("Rien à imprimer sur cette page.");
        return Task.CompletedTask;
    }

    protected string Currency => Shell.Session?.CurrencySymbol ?? string.Empty;

    protected string Money(decimal value) => Format.Money(value, Currency);

    protected void Action(string label, MaterialIconKind icon, Func<Task> work, bool primary = false, bool danger = false, bool row = false, bool open = false) =>
        Actions.Add(new ActionVm(label, icon, new AsyncCommand(() => Shell.Run(row || open ? NeedsRow(label, work) : work)), primary, danger, row || open, open));

    /// <summary>Action de ligne proposée seulement au clic droit : elle n'encombre pas l'en-tête.</summary>
    protected void MenuAction(string label, MaterialIconKind icon, Func<Task> work, bool open = false, bool danger = false) =>
        Actions.Add(new ActionVm(label, icon, new AsyncCommand(() => Shell.Run(NeedsRow(label, work))), Danger: danger, Row: true, Default: open, MenuOnly: true));

    /// <summary>
    /// Ligne choisie dans le tableau de l'écran, ou null. Par défaut la propriété « Selected » de l'écran ;
    /// un écran à plusieurs tableaux indique celui de sa rubrique ouverte.
    /// </summary>
    public virtual object? SelectedRow => GetType().GetProperty("Selected")?.GetValue(this);

    /// <summary>Vrai quand l'écran a un tableau dont on choisit une ligne.</summary>
    protected virtual bool HasRows => GetType().GetProperty("Selected") is not null;

    /// <summary>
    /// Une action de ligne lancée sans ligne choisie l'explique, au lieu de ne rien faire :
    /// l'utilisateur sait qu'il doit d'abord cliquer sur une ligne.
    /// </summary>
    private Func<Task> NeedsRow(string label, Func<Task> work) => () =>
    {
        if (HasRows && SelectedRow is null)
        {
            Shell.Notify(PhoneLayout.Active
                ? $"« {label} » agit sur un élément : touchez « … » sur sa carte, ou appuyez longuement dessus."
                : $"Choisissez d'abord une ligne du tableau, puis « {label} ». Astuce : clic droit sur la ligne.", SoundKind.Error);
            return Task.CompletedTask;
        }
        return work();
    };

    /// <summary>Actions proposées au clic droit sur une ligne du tableau.</summary>
    public IReadOnlyList<ActionVm> RowActions => Actions.Where(a => a.Row).ToList();

    /// <summary>Actions de la page elle-même, proposées au clic droit hors des lignes.</summary>
    public IReadOnlyList<ActionVm> PageActions => Actions.Where(a => !a.Row).ToList();

    /// <summary>Action lancée par un double-clic sur une ligne : celle marquée « ouvrir », sinon la première action de ligne.</summary>
    public ActionVm? DefaultRowAction => Actions.FirstOrDefault(a => a.Default) ?? Actions.FirstOrDefault(a => a.Row);

    private bool IsDisplayed => ReferenceEquals(Shell.Current, this) && !Shell.IsLocked;
    private bool manualRefresh;

    /// <summary>Actualisation commune aux commandes de la barre et de la page.</summary>
    public async Task ReloadAsync()
    {
        if (manualRefresh || !IsDisplayed) return;
        manualRefresh = true;
        try
        {
            var restoreScroll = Shell.KeepScrollPosition?.Invoke();
            await RefreshAsync();
            restoreScroll?.Invoke();
            if (!lastLoadSucceeded || !IsDisplayed) return;
            Shell.Notify(Shell.Api.IsOnline
                ? $"{Title} : données à jour."
                : $"{Title} : dernière copie disponible sur cet appareil · hors ligne.");
        }
        finally { manualRefresh = false; }
    }

    protected void ActionRefresh() =>
        Actions.Add(new ActionVm("Actualiser", MaterialIconKind.Refresh, new AsyncCommand(ReloadAsync)));

    /// <summary>Date d'un sélecteur de calendrier, ou aujourd'hui.</summary>
    protected static DateOnly ToDay(DateTime? value) =>
        value is null ? DateOnly.FromDateTime(DateTime.Today) : DateOnly.FromDateTime(value.Value);

    protected static DateTime? ToCalendar(DateOnly? day) =>
        day is { } d ? d.ToDateTime(TimeOnly.MinValue) : null;

    /// <summary>Lit une liste de promotions de l'année courante, pour les filtres et les formulaires.</summary>
    protected async Task<List<PromotionDto>> PromotionsAsync() =>
        await Shell.Api.GetAsync<List<PromotionDto>>("api/etablissement/promotions");

    protected async Task<List<ChoiceItem>> PromotionChoicesAsync(bool withAll)
    {
        var promotions = await PromotionsAsync();
        var choices = promotions.Select(Choices.Promotion).ToList();
        if (withAll) choices.Insert(0, new ChoiceItem(string.Empty, "Toutes les promotions"));
        return choices;
    }
}

/// <summary>Listes de choix partagées par les écrans et les formulaires.</summary>
public static class Choices
{
    public static ChoiceItem Promotion(PromotionDto p) => new(p.Id.ToString(), $"{p.Code} · {p.Name}");

    public static ChoiceItem Student(StudentListItem s) =>
        new(s.EnrollmentId?.ToString() ?? string.Empty, Infrastructure.Format.CodeAndName(s.Matricule, Infrastructure.Format.FullName(s.LastName, s.MiddleName, s.FirstName)));

    public static IReadOnlyList<ChoiceItem> Categories(IEnumerable<string> names) =>
        names.Select(n => new ChoiceItem(n, n)).ToList();
}
