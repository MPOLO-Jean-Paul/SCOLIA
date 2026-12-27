using System.Collections.ObjectModel;
using System.Net.Http;
using Material.Icons;
using Scolia.Bureau.Api;
using Scolia.Bureau.Infrastructure;
using Scolia.Bureau.Ribbon;
using Scolia.Domain.School;

namespace Scolia.Bureau.ViewModels;

public sealed class ItmCatalogDraftVm : Observable
{
    private ChoiceItem? section;
    private ChoiceItem? approach;
    private bool included;
    private readonly Action changed;
    public PromotionDto Promotion { get; }
    public string Title => $"{Promotion.Code} · {Promotion.Name}";
    public string Details => $"Niveau {Promotion.Level} · Section historique : {Promotion.SectionName ?? "aucune"}" + (ValidLevel ? string.Empty : " · Niveau à vérifier");
    public bool CanEditSection => Promotion.ItmSectionCode is null;
    public bool CanEditApproach => Promotion.ItmApproach is null;
    public bool ValidLevel => Promotion.Level is >= 1 and <= 9;
    public IReadOnlyList<ChoiceItem> Sections { get; } = ItmConfiguration.Sections.Select(s => new ChoiceItem(s.Code, s.Label)).ToArray();
    public IReadOnlyList<ChoiceItem> Approaches { get; } = [new("APC", "APC · Compétences"), new("APO", "APO · Objectifs")];

    public ItmCatalogDraftVm(PromotionDto promotion, Action changed)
    {
        Promotion = promotion;
        this.changed = changed;
        section = Sections.FirstOrDefault(s => s.Value == promotion.ItmSectionCode);
        approach = Approaches.FirstOrDefault(s => s.Value == promotion.ItmApproach);
    }
    public bool Included { get => included; set { if (Set(ref included, value)) changed(); } }
    public ChoiceItem? Section { get => section; set { if (Set(ref section, value)) changed(); } }
    public ChoiceItem? Approach { get => approach; set { if (Set(ref approach, value)) changed(); } }
    public bool IsComplete => ValidLevel && Section is not null && Approach is not null;
    public ItmCatalogSelection Selection => new(Promotion.Id, Section!.Value, Approach!.Value);
}

public sealed class ItmCatalogPromotionVm(ItmCatalogPromotionPreview row)
{
    public string Title => $"{row.Code} · {row.Name}";
    public string Mapping => $"{ItmConfiguration.FindSection(row.SectionCode)?.Label} · {row.Approach} · Niveau {row.Level}";
    public string Summary => $"{row.Courses.Count(c => c.Status == "Ajouter")} à ajouter · {row.Courses.Count(c => c.Status == "Présent")} présents · {row.Courses.Count(c => c.Status is "Conflit" or "Bloqué")} à vérifier";
    public string? Warning => row.Warning;
    public bool HasWarning => row.Warning is not null;
    public string? Source => row.ProgramReference;
    public bool HasSource => row.ProgramReference is not null;
    public IReadOnlyList<ItmCatalogCoursePreview> Courses => row.Courses;
}

/// <summary>Assistant natif en deux étapes : sélection, puis aperçu serveur avant confirmation.</summary>
public sealed class ItmCatalogImportPage : PageViewModel
{
    private ItmCatalogPreview? plan;
    private string message = string.Empty;
    private string summary = string.Empty;
    private bool working;
    private readonly SessionDto? session;
    private ItmCatalogSelection[]? plannedSelections;
    private const string Endpoint = "api/etablissement/programmes-itm/";

    public static bool CanAccess(ShellViewModel shell) => shell.Can(Perm.SettingsWrite) && shell.Can(Perm.AcademicsWrite)
        && InstitutionProfiles.Canonicalize(shell.Session?.InstitutionType) == InstitutionProfiles.ItmIm;

    public ItmCatalogImportPage(ShellViewModel shell) : base(shell)
    {
        session = shell.Session;
        Preview = new AsyncCommand(() => Shell.Run(PreviewAsync));
        Confirm = new AsyncCommand(() => Shell.Run(ApplyAsync));
        Back = new RelayCommand(ClearPlan);
        ActionRefresh();
    }

    public override string Title => "Importer automatiquement les cours";
    public override string Subtitle => "Programmes officiels APC / APO";
    public override MaterialIconKind Glyph => MaterialIconKind.FileImportOutline;

    public ObservableCollection<ItmCatalogDraftVm> Drafts { get; } = [];
    public ObservableCollection<ItmCatalogPromotionVm> Results { get; } = [];
    public bool Choosing => plan is null;
    public bool Reviewing => plan is not null;
    public bool HasDrafts => Drafts.Count > 0;
    public bool Working { get => working; private set { if (Set(ref working, value)) Changed(); } }
    public bool CanPreview => !Working && Drafts.Any(r => r.Included) && Drafts.Where(r => r.Included).All(r => r.IsComplete);
    public bool CanApply => !Working && plan?.HasChanges == true;
    public string Message { get => message; private set => Set(ref message, value); }
    public string Summary { get => summary; private set => Set(ref summary, value); }
    public AsyncCommand Preview { get; }
    public AsyncCommand Confirm { get; }
    public RelayCommand Back { get; }

    private bool CurrentSession => ReferenceEquals(Shell.Session, session) && !Shell.IsLocked && CanAccess(Shell);
    private void Changed()
    {
        Raise(nameof(CanPreview));
        Raise(nameof(CanApply));
        Raise(nameof(HasDrafts));
    }

    public override async Task LoadAsync()
    {
        if (!CurrentSession || Reviewing || Working) return;
        // Réseau obligatoire : un ancien cache ne peut pas être utilisé comme base de l'importation.
        var promotions = await Shell.Api.GetFreshAsync<List<PromotionDto>>("api/etablissement/promotions");
        if (!CurrentSession) return;
        var drafts = Drafts.ToDictionary(r => r.Promotion.Id);
        Drafts.Clear();
        foreach (var p in promotions.Where(p => p.IsActive).OrderBy(p => p.Code))
        {
            var row = new ItmCatalogDraftVm(p, Changed);
            if (drafts.TryGetValue(p.Id, out var previous))
            {
                if (row.CanEditSection && previous.Section is { } section)
                    row.Section = row.Sections.FirstOrDefault(s => s.Value == section.Value);
                if (row.CanEditApproach && previous.Approach is { } approach)
                    row.Approach = row.Approaches.FirstOrDefault(s => s.Value == approach.Value);
                row.Included = previous.Included && row.ValidLevel;
            }
            Drafts.Add(row);
        }
        Message = !HasDrafts ? "Aucune promotion active pour cette année." : "Cochez les promotions à traiter et choisissez exactement leur section et leur approche.";
        Changed();
    }

    private async Task PreviewAsync()
    {
        if (!CurrentSession || !CanPreview || Reviewing) return;
        Working = true;
        try
        {
            var selected = Drafts.Where(r => r.Included).Select(r => r.Selection).ToArray();
            var response = await Shell.Api.SendAsync<ItmCatalogPreview>(HttpMethod.Post, Endpoint + "apercu", new ItmCatalogRequest(selected));
            if (!CurrentSession || !ReferenceEquals(Shell.Current, this)) return;
            plannedSelections = selected;
            plan = response;
            Results.Clear();
            foreach (var row in response.Promotions) Results.Add(new(row));
            Summary = $"{response.Year} : {response.NewCourses} cours à ajouter, {response.Existing} déjà présents, {response.Conflicts} à vérifier. {response.Classifications} classification(s) à enregistrer.";
            Message = response.HasChanges ? "Vérifiez les détails. Les cours en conflit et les délibérations protégées ne seront jamais modifiés." : "Aucune modification possible ou nécessaire pour cette sélection.";
            Raise(nameof(Choosing)); Raise(nameof(Reviewing));
        }
        finally { Working = false; }
    }

    private async Task ApplyAsync()
    {
        if (!CurrentSession || !CanApply || plan is null || plannedSelections is null || !ReferenceEquals(Shell.Current, this)) return;
        Working = true;
        var reviewed = plan;
        var selection = plannedSelections;
        try
        {
            var result = await Shell.Api.SendAsync<ItmCatalogPreview>(HttpMethod.Post, Endpoint + "importer", new ItmCatalogRequest(selection, reviewed.Token));
            if (!CurrentSession || !ReferenceEquals(Shell.Current, this)) return;
            ClearPlan();
            Drafts.Clear();
            Working = false;
            await LoadAsync();
            Message = $"Importation confirmée par le serveur : {result.NewCourses} cours ajoutés, {result.Classifications} classification(s). {result.Conflicts} ligne(s) restent à vérifier.";
            Shell.Notify(Message);
        }
        finally { Working = false; }
    }

    private void ClearPlan()
    {
        plan = null; plannedSelections = null;
        Results.Clear();
        Message = "Choisissez les promotions et demandez un nouvel aperçu.";
        Raise(nameof(Choosing)); Raise(nameof(Reviewing)); Changed();
    }
}
