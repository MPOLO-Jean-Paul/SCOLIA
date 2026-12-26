using System.Text.Json;
using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;

namespace Scolia.Bureau.Infrastructure;

/// <summary>Préférences d'affichage, enregistrées par poste dans le dossier de l'utilisateur.</summary>
public sealed class Preferences : Observable
{
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SCOLIA", "bureau.json");
    private static readonly object FileGate = new();

    /// <summary>Facteurs de zoom proposés par la taille du texte.</summary>
    public static readonly IReadOnlyList<ChoiceItem> TextSizes =
    [
        new("0.9", "Petit"), new("1", "Normal"), new("1.15", "Grand"), new("1.3", "Très grand"),
    ];

    /// <summary>Fenêtre de référence et bornes de l'adaptation automatique de l'interface.</summary>
    private const double ReferenceWidth = 1280;
    private const double ReferenceHeight = 720;
    private const double MinFit = 0.8;
    private const double MaxFit = 1.3;

    public static readonly IReadOnlyList<ChoiceItem> Themes =
    [
        new("system", "Système"), new("light", "Clair"), new("dark", "Sombre"),
    ];

    /// <summary>Couleurs d'accent : boutons principaux, sélection, liens. Une teinte pour le clair, une pour le sombre.</summary>
    private static readonly (string Key, string Label, string Light, string Dark)[] AccentTable =
    [
        // Contraste élevé : en clair, le texte blanc des boutons dépasse 5:1 sur chaque accent.
        ("bleu", "Bleu", "#1D4ED8", "#78B9FF"), ("indigo", "Indigo", "#5856D6", "#B7B4FF"), ("violet", "Violet", "#8E44AD", "#D09BFF"),
        ("vert", "Vert", "#1F7A35", "#63E58A"), ("orange", "Orange", "#A84E00", "#FFB45E"), ("graphite", "Graphite", "#55555A", "#B8B8BE"),
    ];

    public static readonly IReadOnlyList<ChoiceItem> Accents = AccentTable.Select(a => new ChoiceItem(a.Key, a.Label)).ToList();

    /// <summary>Pastille de chaque couleur d'accent, pour la choisir d'un clic.</summary>
    public static IReadOnlyList<(string Key, string Label, Color Color)> AccentSwatches =>
        AccentTable.Select(a => (a.Key, a.Label, Color.Parse(a.Light))).ToList();

    private const string Bundled = "avares://SCOLIA/Assets/Fonts#";

    /// <summary>
    /// Kit typographique SCOLIA : chaque famille vient des ressources embarquées.
    /// Aucune sélection ne dépend d'une police installée sur Windows ou Android.
    /// Les anciennes clés restent reconnues pour conserver les préférences utilisateur.
    /// </summary>
    private static readonly (string Key, string Desktop, string Mobile, string Family, bool OnPhone)[] FontTable =
    [
        ("systeme", "SCOLIA par défaut (Inter)", "", $"{Bundled}Inter", false),
        ("android", "", "Roboto (SCOLIA)", $"{Bundled}Roboto", true),
        ("roboto", "Roboto", "", $"{Bundled}Roboto", false),
        ("inter", "Inter", "Inter", $"{Bundled}Inter", true),
        ("calibri", "Carlito (style Calibri)", "Carlito (style Calibri)", $"{Bundled}Carlito", true),
        ("arial", "Liberation Sans (style Arial)", "Liberation Sans (style Arial)", $"{Bundled}Liberation Sans", true),
        ("verdana", "DejaVu Sans (lecture confortable)", "DejaVu Sans (lecture confortable)", $"{Bundled}DejaVu Sans", true),
        ("tahoma", "DejaVu Sans (style Tahoma)", "", $"{Bundled}DejaVu Sans", false),
        ("serif", "Liberation Serif (style Times New Roman)", "Liberation Serif (style Times New Roman)", $"{Bundled}Liberation Serif", true),
    ];

    /// <summary>Polices proposées sur cet appareil.</summary>
    /// <remarks>La même liste est rendue à chaque lecture : une liste déroulante qui la relit garde ainsi sa sélection.</remarks>
    public static IReadOnlyList<ChoiceItem> Fonts => Platform.IsMobile ? (mobileFonts ??= FontsFor(true)) : (desktopFonts ??= FontsFor(false));
    private static IReadOnlyList<ChoiceItem>? mobileFonts, desktopFonts;
    private static List<ChoiceItem> FontsFor(bool mobile) => FontTable
        // Chaque appareil ne montre que les polices qui portent un nom chez lui : pas de ligne vide.
        .Where(f => mobile ? f.OnPhone && f.Mobile.Length > 0 : f.Desktop.Length > 0)
        .Select(f => new ChoiceItem(f.Key, mobile ? f.Mobile : f.Desktop)).ToList();

    /// <summary>Famille de caractères d'une police, pour l'appliquer ou la montrer dans un aperçu.</summary>
    public static FontFamily FamilyOf(string key) =>
        FontFamilies.GetOrAdd(FontTable.FirstOrDefault(f => f.Key == key).Family ?? $"{Bundled}Inter",
            static family => new FontFamily(family));

    // Les familles embarquées sont immuables : les mêmes références servent
    // à la mesure des titres, aux contrôles et à l'aperçu des réglages.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, FontFamily> FontFamilies = new(StringComparer.Ordinal);

    /// <summary>Police par défaut embarquée dans SCOLIA, sans dépendance au système.</summary>
    private static string DefaultFont => Platform.IsMobile ? "android" : "systeme";

    public static readonly IReadOnlyList<ChoiceItem> StartupModes =
    [
        new("normale", "Comme à la dernière fermeture"), new("agrandie", "Agrandie"), new("pleinecran", "Plein écran"),
    ];

    /// <summary>Vitesse des transitions : facteur appliqué à leur durée.</summary>
    public static readonly IReadOnlyList<ChoiceItem> Speeds =
    [
        new("rapide", "Rapide"), new("normale", "Normale"), new("douce", "Douce"),
    ];

    public static readonly IReadOnlyList<ChoiceItem> OpeningDurations =
    [
        new("1", "1 seconde"), new("2", "2 secondes"), new("3", "3 secondes"),
    ];

    public static readonly IReadOnlyList<ChoiceItem> SoundStyles =
    [
        new("doux", "Doux"), new("clair", "Clochette"), new("systeme", "Sons de Windows"),
    ];

    private static string DefaultTheme => Platform.IsMobile ? "system" : "light";
    private string theme = DefaultTheme;
    private string accent = "bleu";
    private double scale = 1.0;
    private double fit = 1.0;
    private bool compact;
    private bool statusBar = true;
    private bool tips = true;
    private bool grid = true;
    private bool animations = true;
    private bool ribbonCollapsed;
    private bool sidebar = true;
    private string font = Platform.IsMobile ? "android" : "systeme";
    private string startup = "normale";
    private string speed = "normale";
    private int openingSeconds = 2;
    private bool pageTransitions = true;
    private bool sounds = true;
    private int soundVolume = 60;
    private string soundStyle = "doux";
    private bool soundSuccess = true;
    private bool soundError = true;
    private bool soundNotify;
    private bool soundOpening = true;
    private bool alerts = true;
    private int lockMinutes = 5;
    private bool alertPayments = true;
    private bool alertBackups = true;
    private bool alertReports = true;
    private List<string> recentSearches = [];
    private Avalonia.Application? resourcesOwner;
    private string? resourcesAccent;

    public string Theme { get => theme; set { if (Set(ref theme, value)) Raise(nameof(IsDark)); } }
    public bool IsDark { get => theme == "dark"; set => Theme = value ? "dark" : "light"; }
    public string Accent { get => accent; set => Set(ref accent, AccentTable.Any(a => a.Key == value) ? value : "bleu"); }
    private double lineSpacing = 1;
    private double contentSpacing = 1;
    public const double MinimumLineSpacing = 1;
    public const double MaximumLineSpacing = 1.6;
    public const double MinimumContentSpacing = 0.75;
    public const double MaximumContentSpacing = 1.5;

    /// <summary>Interligne supplémentaire ; 1 conserve la hauteur naturelle des polices.</summary>
    public double LineSpacing
    {
        get => lineSpacing;
        set { if (Set(ref lineSpacing, ReadingValue(value, MinimumLineSpacing, MaximumLineSpacing))) Raise(nameof(LineSpacingLabel)); }
    }

    /// <summary>Distance entre les contenus, sans réduire les boutons ni déplacer leurs icônes.</summary>
    public double ContentSpacing
    {
        get => contentSpacing;
        set { if (Set(ref contentSpacing, ReadingValue(value, MinimumContentSpacing, MaximumContentSpacing))) Raise(nameof(ContentSpacingLabel)); }
    }

    private static double ReadingValue(double value, double minimum, double maximum) =>
        double.IsFinite(value) ? Math.Round(Math.Clamp(value, minimum, maximum), 2) : 1;

    public string LineSpacingLabel => $"{Math.Round(lineSpacing * 100):0} %";
    public string ContentSpacingLabel => $"{Math.Round(contentSpacing * 100):0} %";

    public void ResetReadingSpacing() { LineSpacing = 1; ContentSpacing = 1; }

    public const double MinimumTextScale = 0.8;
    public const double MaximumTextScale = 1.6;
    public double Scale { get => scale; set { if (Set(ref scale, Math.Clamp(Math.Round(value, 2), MinimumTextScale, MaximumTextScale))) Raise(nameof(ZoomLabel)); } }
    public string ZoomLabel => $"{Math.Round(scale * 100):0} %";
    /// <summary>Taille de texte choisie par l'utilisateur. L'adaptation à la fenêtre agit à part, sur toute l'interface.</summary>
    public double Factor => scale;

    /// <summary>
    /// Échelle de toute l'interface selon la fenêtre : texte, marges, icônes, champs et volet grandissent ou rapetissent
    /// ensemble, si bien qu'un petit écran affiche la même mise en page qu'un écran de 1280 × 720, en plus petit.
    /// </summary>
    public double LayoutScale => fit;

    /// <summary>Signalé quand l'échelle de l'interface change, sans enregistrer les préférences.</summary>
    public event Action<double>? LayoutScaleChanged;
    public bool Compact { get => compact; set => Set(ref compact, value); }
    public bool StatusBar { get => statusBar; set => Set(ref statusBar, value); }
    public bool Tips { get => tips; set => Set(ref tips, value); }
    public bool Grid { get => grid; set => Set(ref grid, value); }
    public bool Animations { get => animations; set { if (Set(ref animations, value)) Raise(nameof(EffectiveAnimations)); } }
    /// <summary>Le réglage système de réduction des mouvements prime sur la préférence enregistrée.</summary>
    public bool EffectiveAnimations => Animations && Platform.SystemAnimationsEnabled();
    public void RefreshEffectiveAnimations() => Raise(nameof(EffectiveAnimations));
    public bool RibbonCollapsed { get => ribbonCollapsed; set => Set(ref ribbonCollapsed, value); }

    /// <summary>Barre latérale de navigation affichée à gauche.</summary>
    public bool Sidebar { get => sidebar; set => Set(ref sidebar, value); }

    public string Font { get => font; set => Set(ref font, Fonts.Any(f => f.Value == value) ? value : DefaultFont); }
    /// <summary>Taille de la fenêtre au lancement, une fois connecté.</summary>
    /// <summary>Taille, position et état de la fenêtre Windows à la dernière fermeture (rien avant la première).</summary>
    public WindowPlacement? Window { get; set; }

    public string Startup { get => startup; set => Set(ref startup, value is "agrandie" or "pleinecran" ? value : "normale"); }
    public string Speed { get => speed; set { if (Set(ref speed, value is "rapide" or "douce" ? value : "normale")) Raise(nameof(SpeedFactor)); } }
    public double SpeedFactor => speed switch { "rapide" => 0.6, "douce" => 1.5, _ => 1.0 };
    /// <summary>Durée de l'écran d'ouverture, entre la connexion et l'accueil.</summary>
    public int OpeningSeconds { get => openingSeconds; set => Set(ref openingSeconds, Math.Clamp(value, 1, 3)); }
    /// <summary>Fondu entre deux pages.</summary>
    public bool PageTransitions { get => pageTransitions; set => Set(ref pageTransitions, value); }
    public bool Sounds { get => sounds; set => Set(ref sounds, value); }
    public int SoundVolume { get => soundVolume; set { if (Set(ref soundVolume, Math.Clamp(value, 0, 100))) Raise(nameof(VolumeLabel)); } }
    public string VolumeLabel => $"{soundVolume} %";
    public string SoundStyle { get => soundStyle; set => Set(ref soundStyle, value is "clair" or "systeme" ? value : "doux"); }
    public bool SoundSuccess { get => soundSuccess; set => Set(ref soundSuccess, value); }
    public bool SoundError { get => soundError; set => Set(ref soundError, value); }
    public bool SoundNotify { get => soundNotify; set => Set(ref soundNotify, value); }
    public bool SoundOpening { get => soundOpening; set => Set(ref soundOpening, value); }

    /// <summary>Délais de mise en veille proposés, en minutes ; 0 : jamais.</summary>
    public static readonly int[] LockDelays = [0, 1, 2, 5, 10, 15, 30];

    /// <summary>
    /// Mise en veille : sans toucher ni frappe pendant ce délai (ou après autant de temps en arrière-plan), SCOLIA se
    /// verrouille et redemande le code ou l'empreinte. 0 : jamais.
    /// </summary>
    public int LockMinutes { get => lockMinutes; set => Set(ref lockMinutes, LockDelays.Contains(value) ? value : 5); }

    /// <summary>Bannières et notifications du téléphone pour ce qui se passe sur les autres postes.</summary>
    public bool Alerts { get => alerts; set => Set(ref alerts, value); }
    /// <summary>Nouvel encaissement enregistré sur un autre poste.</summary>
    public bool AlertPayments { get => alertPayments; set => Set(ref alertPayments, value); }
    /// <summary>Nouvelle sauvegarde faite sur un autre poste.</summary>
    public bool AlertBackups { get => alertBackups; set => Set(ref alertBackups, value); }
    /// <summary>Rapport journalier prêt sur l'ordinateur principal.</summary>
    public bool AlertReports { get => alertReports; set => Set(ref alertReports, value); }

    /// <summary>Dernières recherches, la plus récente en tête (six au plus), comme le Play Store.</summary>
    public IReadOnlyList<string> RecentSearches => recentSearches;

    public void RememberSearch(string query)
    {
        var text = query.Trim();
        if (text.Length < 2) return;
        recentSearches.RemoveAll(q => string.Equals(q, text, StringComparison.OrdinalIgnoreCase));
        recentSearches.Insert(0, text);
        if (recentSearches.Count > 6) recentSearches.RemoveRange(6, recentSearches.Count - 6);
        Raise(nameof(RecentSearches));
        Save();
    }

    public void ForgetSearch(string query)
    {
        if (recentSearches.RemoveAll(q => string.Equals(q, query, StringComparison.OrdinalIgnoreCase)) == 0) return;
        Raise(nameof(RecentSearches));
        Save();
    }

    public bool SoundFor(SoundKind kind) => kind switch
    {
        SoundKind.Success => soundSuccess,
        SoundKind.Error => soundError,
        SoundKind.Opening => soundOpening,
        _ => soundNotify,
    };

    /// <summary>Remet tous les réglages de ce poste à leur valeur d'origine.</summary>
    public void Reset() => new Stored().ApplyTo(this);

    public static Preferences Load()
    {
        var prefs = new Preferences();
        lock (FileGate)
        {
            // Si la dernière écriture a été interrompue, revenir à une copie
            // valide plutôt qu'effacer silencieusement toutes les préférences.
            foreach (var path in new[] { FilePath, FilePath + ".bak" })
            {
                try
                {
                    if (!File.Exists(path)) continue;
                    var data = JsonSerializer.Deserialize<Stored>(File.ReadAllText(path));
                    if (data is null) continue;
                    data.ApplyTo(prefs);
                    break;
                }
                catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
                {
                    // Lire la copie de secours si le fichier principal est illisible.
                }
            }
        }
        return prefs;
    }

    public void Save()
    {
        lock (FileGate)
        {
            var temporary = FilePath + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                File.WriteAllText(temporary, JsonSerializer.Serialize(Stored.From(this)));
                // Ne jamais écraser une copie de secours valide avec un fichier
                // potentiellement endommagé.
                if (File.Exists(FilePath))
                {
                    try
                    {
                        if (JsonSerializer.Deserialize<Stored>(File.ReadAllText(FilePath)) is not null)
                            File.Copy(FilePath, FilePath + ".bak", overwrite: true);
                    }
                    catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
                    {
                        // Garder l'ancienne sauvegarde intacte.
                    }
                }
                File.Move(temporary, FilePath, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            finally
            {
                try { if (File.Exists(temporary)) File.Delete(temporary); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    /// <summary>
    /// Adapte toute l'interface à la taille de la fenêtre : 1 à 1280 × 720, plus grand sur un grand écran,
    /// plus petit sur un écran réduit. Les valeurs sont arrondies au vingtième pour éviter les recalculs continus pendant un redimensionnement.
    /// </summary>
    /// <summary>
    /// Téléphone : l'interface garde sa taille réelle au lieu d'être réduite à la mise en page de 1280 points ;
    /// ce sont les blocs qui se rangent l'un sous l'autre. Fixé par l'application Android.
    /// </summary>
    public static bool MobileLayout { get; set; }

    public void Fit(double width, double height)
    {
        if (MobileLayout)
        {
            if (fit == 1) return;
            fit = 1;
            LayoutScaleChanged?.Invoke(fit);
            return;
        }
        var next = Math.Round(Math.Clamp(Math.Min(width / ReferenceWidth, height / ReferenceHeight), MinFit, MaxFit) * 20) / 20;
        if (next == fit) return;
        fit = next;
        LayoutScaleChanged?.Invoke(fit);
    }

    /// <summary>Applique les préférences à toute l'interface : thème, taille, densité.</summary>
    public void Apply()
    {
        var app = Avalonia.Application.Current;
        if (app is null) return;
        var requested = theme switch
        {
            "dark" => ThemeVariant.Dark,
            "light" => ThemeVariant.Light,
            _ => ThemeVariant.Default,
        };
        if (app.RequestedThemeVariant != requested) app.RequestedThemeVariant = requested;
        var r = app.Resources;
        // Ne pas notifier les ressources dynamiques quand leur valeur est identique.
        void Resource(string key, object value)
        {
            if (!r.TryGetValue(key, out var current) || !Equals(current, value))
                r[key] = value;
        }
        // Les deux palettes sont déjà installées : ne pas les recréer pour un
        // changement de police, de zoom ou de densité. Cela évite les
        // invalidations visuelles sur l'ensemble des pages et des tableaux.
        if (resourcesOwner != app || resourcesAccent != accent)
        {
            ApplyAccent(r);
            resourcesOwner = app;
            resourcesAccent = accent;
        }
        Resource("UiFont", FamilyOf(font));
        var k = Factor;
        GridPriority.SetTextFactor(k);
        if (MobileLayout)
        {
            // Une même échelle pour tous les métiers : corps, précision, section et titre.
            Resource("FsBase", 15.0 * k);
            Resource("FsSmall", 13.0 * k);
            Resource("FsCaption", 12.0 * k);
            Resource("FsHeading", 17.0 * k);
            Resource("FsTitle", 24.0 * k);
            Resource("FsDisplay", 28.0 * k);
        }
        else
        {
            // Ordinateur : échelle typographique de Windows 11 (Caption 12, Body 14, Body Large 18,
            // Subtitle 20, Title 28). Les titres de bloc prennent 16 : entre Body et Body Large.
            Resource("FsBase", 14.0 * k);
            Resource("FsSmall", 12.0 * k);
            Resource("FsCaption", 12.0 * k);
            Resource("FsHeading", 16.0 * k);
            Resource("FsTitle", 24.0 * k);
            Resource("FsDisplay", 28.0 * k);
        }
        Resource("FsPageHeading", (MobileLayout ? 20.0 : 17.0) * k);
        Resource("FsPhoneMetric", 22.0 * k);
        // LineSpacing ajoute de l'air entre les lignes, sans imposer la hauteur
        // d'un petit texte aux titres et sans toucher aux zones de saisie.
        Resource("ReadingLineSpacing", 14.0 * k * (lineSpacing - 1));
        for (var gap = 1; gap <= 32; gap++)
            Resource($"ContentGap{gap}", Math.Round(gap * contentSpacing, 2));
        Resource("LhPhoneBody", 22.0 * k);
        Resource("LhPhoneDetail", 18.0 * k);
        Resource("LhPhoneHeading", 26.0 * k);
        Resource("LhPhoneDisplay", 33.0 * k);
        Resource("FsStickyValue", 20.0 * k);
        Resource("RowHeight", (compact ? 28.0 : 36.0) * k);
        Resource("CtlHeight", (compact ? 26.0 : 30.0) * k);
        Resource("GridLines", grid ? Avalonia.Controls.DataGridGridLinesVisibility.Horizontal : Avalonia.Controls.DataGridGridLinesVisibility.None);
        Resource("TextControlPlaceholderOpacity", 1d);
        ThemeBrush.Refresh();
    }

    /// <summary>
    /// Couleur d'accent : elle remplace celle de la palette dans le clair et le sombre, avec sa teinte de survol
    /// et sa teinte douce pour les sélections. Les contrôles standard la reprennent aussi.
    /// </summary>
    private void ApplyAccent(Avalonia.Controls.IResourceDictionary resources)
    {
        var a = AccentTable.First(x => x.Key == accent);
        resources.ThemeDictionaries[ThemeVariant.Light] = AccentDictionary(Color.Parse(a.Light), Colors.White, dark: false);
        resources.ThemeDictionaries[ThemeVariant.Dark] = AccentDictionary(Color.Parse(a.Dark), Color.Parse("#212126"), dark: true);
    }

    private static Avalonia.Controls.ResourceDictionary AccentDictionary(Color color, Color background, bool dark)
    {
        static Color Mix(Color a, Color b, double t) => Color.FromRgb(
            (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
        var hover = dark ? Mix(color, Colors.White, 0.2) : Mix(color, Colors.Black, 0.15);
        var soft = Mix(background, color, dark ? 0.16 : 0.15);
        return new Avalonia.Controls.ResourceDictionary
        {
            ["AccentBrush"] = new SolidColorBrush(color),
            ["AccentHoverBrush"] = new SolidColorBrush(hover),
            ["OnAccentBrush"] = new SolidColorBrush(dark ? ThemeContrast.OnAccent(color, hover) : Colors.White),
            ["AccentSoftBrush"] = new SolidColorBrush(soft),
            ["PhoneQuickLeadSurface"] = new SolidColorBrush(dark ? Color.Parse("#22262B") : color),
            ["PhoneQuickLeadInk"] = new SolidColorBrush(dark ? Color.Parse("#F1F4F8") : Colors.White),
            // Volet de navigation : fond discret de Windows 11 sur l'ordinateur (SubtleFillColorSecondary),
            // teinte d'accent sur le téléphone.
            ["NavSelectedBrush"] = new SolidColorBrush(MobileLayout ? soft
                : dark ? Color.FromArgb(0x0F, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x0A, 0x00, 0x00, 0x00)),
            ["AccentColor"] = color,
            ["SystemAccentColor"] = color,
            ["SystemAccentColorDark1"] = hover,
            ["SystemAccentColorLight1"] = hover,
        };
    }

    /// <summary>Forme enregistrée : seules les valeurs simples sont conservées.</summary>
    private sealed class Stored
    {
        public string? Theme { get; set; }
        public string? Accent { get; set; }
        public double Scale { get; set; } = 1.0;
        public double LineSpacing { get; set; } = 1.0;
        public double ContentSpacing { get; set; } = 1.0;
        public bool Compact { get; set; }
        public bool StatusBar { get; set; } = true;
        public bool Tips { get; set; } = true;
        public bool Grid { get; set; } = true;
        public bool Animations { get; set; } = true;
        public bool RibbonCollapsed { get; set; }
        public bool Sidebar { get; set; } = true;
        public string? Font { get; set; }
        public string? Startup { get; set; }
        public string? Speed { get; set; }
        public int OpeningSeconds { get; set; } = 2;
        public bool PageTransitions { get; set; } = true;
        public bool Sounds { get; set; } = true;
        public int SoundVolume { get; set; } = 60;
        public string? SoundStyle { get; set; }
        public bool SoundSuccess { get; set; } = true;
        public bool SoundError { get; set; } = true;
        public bool SoundNotify { get; set; }
        public bool SoundOpening { get; set; } = true;
        public bool Alerts { get; set; } = true;
        public int LockMinutes { get; set; } = 5;
        public bool AlertPayments { get; set; } = true;
        public bool AlertBackups { get; set; } = true;
        public bool AlertReports { get; set; } = true;
        public List<string>? RecentSearches { get; set; }
        public WindowPlacement? Window { get; set; }

        public static Stored From(Preferences p) => new()
        {
            Theme = p.theme, Accent = p.accent, Scale = p.scale, Compact = p.compact, StatusBar = p.statusBar, Tips = p.tips,
            LineSpacing = p.lineSpacing, ContentSpacing = p.contentSpacing,
            Grid = p.grid, Animations = p.animations, RibbonCollapsed = p.ribbonCollapsed, Sidebar = p.sidebar,
            Font = p.font, Startup = p.startup, Speed = p.speed, OpeningSeconds = p.openingSeconds, PageTransitions = p.pageTransitions,
            Sounds = p.sounds, SoundVolume = p.soundVolume, SoundStyle = p.soundStyle, SoundSuccess = p.soundSuccess,
            SoundError = p.soundError, SoundNotify = p.soundNotify, SoundOpening = p.soundOpening,
            Alerts = p.alerts, LockMinutes = p.lockMinutes, AlertPayments = p.alertPayments, AlertBackups = p.alertBackups, AlertReports = p.alertReports, RecentSearches = [.. p.recentSearches],
            Window = p.Window,
        };

        public void ApplyTo(Preferences p)
        {
            p.Theme = Theme is "light" or "dark" or "system" ? Theme : DefaultTheme;
            p.Accent = Accent ?? "bleu";
            p.Scale = Scale;
            p.LineSpacing = LineSpacing;
            p.ContentSpacing = ContentSpacing;
            p.Compact = Compact;
            p.StatusBar = StatusBar;
            p.Tips = Tips;
            p.Grid = Grid;
            p.Animations = Animations;
            p.RibbonCollapsed = RibbonCollapsed;
            p.Sidebar = Sidebar;
            p.Font = Font ?? DefaultFont;
            p.Startup = Startup ?? "normale";
            p.Window = Window is { Width: >= 200 and <= 20000, Height: >= 200 and <= 20000 } ? Window : null;
            p.Speed = Speed ?? "normale";
            p.OpeningSeconds = OpeningSeconds;
            p.PageTransitions = PageTransitions;
            p.Sounds = Sounds;
            p.SoundVolume = SoundVolume;
            p.SoundStyle = SoundStyle ?? "doux";
            p.SoundSuccess = SoundSuccess;
            p.SoundError = SoundError;
            p.SoundNotify = SoundNotify;
            p.SoundOpening = SoundOpening;
            p.Alerts = Alerts;
            p.LockMinutes = LockMinutes;
            p.AlertPayments = AlertPayments;
            p.AlertBackups = AlertBackups;
            p.AlertReports = AlertReports;
            p.recentSearches = (RecentSearches ?? []).Where(q => !string.IsNullOrWhiteSpace(q)).Take(6).ToList();
        }
    }
}

/// <summary>Position et taille de la fenêtre « normale » (non agrandie), en pixels logiques, et son état.</summary>
public sealed record WindowPlacement(int X, int Y, double Width, double Height, bool Maximized);
