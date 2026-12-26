using System.Collections.Concurrent;
using Avalonia;
using Avalonia.Data.Converters;
using Avalonia.Media;
using Material.Icons;

namespace Scolia.Bureau.Infrastructure;

/// <summary>Repères mobiles : symboles Material arrondis sur des tuiles chromatiques par famille métier, avec un relief discret.</summary>
public static partial class MobileArtwork
{
    private static readonly Dictionary<MaterialIconKind, string> Symbols = CreateSymbols();
    private static readonly HashSet<MaterialIconKind> Green = CreateGreen();
    private static readonly HashSet<MaterialIconKind> Orange = Kinds("Brightness6 Calendar CalendarSync CalendarCheck BellOutline VolumeHigh ProgressClock ClockCheck AnimationPlay");
    private static readonly HashSet<MaterialIconKind> Violet = Kinds("Palette FormatFont ViewGrid Translate GestureTap BookEducationOutline BookOpenVariant BookOpenVariantOutline Certificate CertificateOutline AccountSchool School SchoolOutline HumanMaleBoard");
    private static readonly HashSet<MaterialIconKind> Rose = Kinds("AccountCog AccountSwitch AccountTieVoiceOutline AccountGroup CardAccountDetails HandHeart");
    private static readonly HashSet<MaterialIconKind> Red = Kinds("AlertOctagon DeleteSweep Gavel LockOutline ShieldLockOutline AccountKey AccountKeyOutline Incognito");
    private static readonly HashSet<MaterialIconKind> Teal = Kinds("Lan LanConnect LanDisconnect CellphoneLink CloudSyncOutline DatabaseExport Web WindowMaximize");
    private static readonly HashSet<MaterialIconKind> Slate = Kinds("Cog Tune Monitor InformationOutline HelpCircleOutline OfficeBuilding");
    private static HashSet<MaterialIconKind> Kinds(string names) =>
        names.Split(' ').Select(n => Enum.TryParse<MaterialIconKind>(n, out var kind) ? (MaterialIconKind?)kind : null)
            .OfType<MaterialIconKind>().ToHashSet();

    // Tons saturés dans les deux thèmes. Les extrémités restent assez foncées
    // pour conserver un pictogramme blanc lisible, même après le léger reflet.
    public static (string Top, string Middle, string Bottom) ColorsFor(MaterialIconKind kind) =>
        Orange.Contains(kind) ? ("#A94E04", "#9B4000", "#843000") :
        Violet.Contains(kind) ? ("#8248AB", "#74439D", "#633289") :
        Rose.Contains(kind) ? ("#B72E5D", "#A72A57", "#86244A") :
        Red.Contains(kind) ? ("#AF362B", "#9A2A22", "#852018") :
        Teal.Contains(kind) ? ("#007481", "#006B7C", "#005968") :
        Slate.Contains(kind) ? ("#52697E", "#455C71", "#33465A") :
        (Green.Contains(kind) || kind == MaterialIconKind.TagMultipleOutline) ? ("#117D40", "#0B763A", "#08692F") :
        ("#0B68BA", "#0659B0", "#064799");

    private static readonly ConcurrentDictionary<MaterialIconKind, Geometry> Geometries = new();
    private static readonly ConcurrentDictionary<MaterialIconKind, IImage> Images = new();
    private static readonly ConcurrentDictionary<MaterialIconKind, IImage> MenuImages = new();
    private static readonly Lazy<Geometry> Tile = new(() => Geometry.Parse(
        "M10,0 H22 C28,0 32,4 32,10 V22 C32,28 28,32 22,32 H10 C4,32 0,28 0,22 V10 C0,4 4,0 10,0 Z"));

    // Les réglages Android de référence utilisent des tuiles lumineuses et
    // une silhouette nette. Cette palette est réservée aux petites icônes
    // Menu/Configuration : les cartes d'accueil déjà validées restent intactes.
    public static (string Top, string Middle, string Bottom) MenuColorsFor(MaterialIconKind kind) =>
        Orange.Contains(kind) ? ("#C6650D", "#B94C08", "#943600") :
        Violet.Contains(kind) ? ("#8955C3", "#7540B2", "#5A2D95") :
        Rose.Contains(kind) ? ("#C24279", "#AD2B69", "#8C2255") :
        Red.Contains(kind) ? ("#D1433D", "#B92B37", "#992433") :
        Teal.Contains(kind) ? ("#008892", "#00727F", "#005765") :
        Slate.Contains(kind) ? ("#637D92", "#526A81", "#3A5166") :
        (Green.Contains(kind) || kind == MaterialIconKind.TagMultipleOutline) ? ("#148C4B", "#08783D", "#05652D") :
        ("#147EC9", "#0872C4", "#04529D");

    public static IImage MenuFor(MaterialIconKind kind) => MenuImages.GetOrAdd(kind, CreateMenu);
    public static readonly IValueConverter MenuConverter =
        new FuncValueConverter<MaterialIconKind?, IImage?>(kind => kind is { } icon ? MenuFor(icon) : null);
    public static IImage AttendanceMenuIcon => MenuFor(MaterialIconKind.ClockCheckOutline);
    public static IImage LogoutMenuIcon => MenuFor(MaterialIconKind.Logout);

    private static IImage CreateMenu(MaterialIconKind kind)
    {
        var (top, middle, bottom) = MenuColorsFor(kind);
        // Un seul dessin vectoriel du pictogramme blanc : pas d'ombre
        // décalée d'une fraction de pixel, pas d'image matricielle redimensionnée.
        return new DrawingImage(new DrawingGroup
        {
            Children =
            {
                new GeometryDrawing
                {
                    Geometry = Tile.Value,
                    Brush = new LinearGradientBrush
                    {
                        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                        EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                        GradientStops =
                        [
                            new GradientStop(Color.Parse(top), 0),
                            new GradientStop(Color.Parse(middle), .55),
                            new GradientStop(Color.Parse(bottom), 1)
                        ]
                    }
                },
                new DrawingGroup
                {
                    Transform = new TranslateTransform(4, 4),
                    Children = { new GeometryDrawing { Geometry = Glyph(kind), Brush = Brushes.White } }
                }
            }
        });
    }

    public static bool HasSymbol(MaterialIconKind kind) => Symbols.ContainsKey(kind);
    public static IImage? ForDevice(MaterialIconKind kind) => Platform.IsMobile || PhoneLayout.Active ? For(kind) : null;
    public static IImage For(MaterialIconKind kind) => Images.GetOrAdd(kind, Create);

    public static Geometry Glyph(MaterialIconKind kind) => Geometries.GetOrAdd(kind, static icon =>
    {
        if (!Symbols.TryGetValue(icon, out var path)) return FluentGlyphs.For(icon);
        var geometry = Geometry.Parse(path);
        // Le SVG Google utilise une grille de 960 unités, avec son origine verticale à -960.
        geometry.Transform = new MatrixTransform(new Matrix(.025, 0, 0, .025, 0, 24));
        return geometry;
    });

    private static IImage Create(MaterialIconKind kind)
    {
        var (top, middle, bottom) = ColorsFor(kind);
        var fill = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
            GradientStops =
            [
                new GradientStop(Color.Parse(top), 0),
                new GradientStop(Color.Parse(middle), .55),
                new GradientStop(Color.Parse(bottom), 1)
            ]
        };
        var shine = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops =
            [
                new GradientStop(Color.FromArgb(12, 255, 255, 255), 0),
                new GradientStop(Color.FromArgb(0, 255, 255, 255), .4)
            ]
        };
        var glyph = Glyph(kind);
        return new DrawingImage(new DrawingGroup
        {
            Children =
            {
                new GeometryDrawing { Geometry = Tile.Value, Brush = fill },
                new GeometryDrawing { Geometry = Tile.Value, Brush = shine },
                new DrawingGroup
                {
                    Transform = new TranslateTransform(4, 4.3),
                    Children = { new GeometryDrawing { Geometry = glyph, Brush = new SolidColorBrush(Color.FromArgb(35, 0, 30, 70)) } }
                },
                new DrawingGroup
                {
                    Transform = new TranslateTransform(4, 4),
                    Children = { new GeometryDrawing { Geometry = glyph, Brush = new SolidColorBrush(Colors.White) } }
                }
            }
        });
    }
}
