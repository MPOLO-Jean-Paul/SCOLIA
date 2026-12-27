using Avalonia;
using Avalonia.Media;
using Material.Icons;

namespace Scolia.Bureau.Infrastructure;

/// <summary>Glyphes système de Windows 11, sans police redistribuée ni téléchargement.</summary>
internal static class WindowsFluentGlyphs
{
    internal const string SystemFamily = "Segoe Fluent Icons";

    // Correspondances sémantiques explicites du catalogue Microsoft :
    // https://learn.microsoft.com/windows/apps/design/iconography/segoe-fluent-icons-font
    // Les symboles métier spécifiques, les marques et les dessins composés restent les SVG Fluent MIT.
    internal static char? CodeFor(MaterialIconKind kind) => kind switch
    {
        MaterialIconKind.Home or MaterialIconKind.HomeOutline => '\uE80F', // Home
        MaterialIconKind.Cog or MaterialIconKind.CogOutline => '\uE713', // Settings
        MaterialIconKind.Magnify => '\uE721', // Search
        MaterialIconKind.Menu => '\uE700', // GlobalNavButton
        MaterialIconKind.ArrowLeft => '\uE72B', // Back
        MaterialIconKind.ArrowRight => '\uE72A', // Forward
        MaterialIconKind.ChevronLeft => '\uE76B',
        MaterialIconKind.ChevronRight => '\uE76C',
        MaterialIconKind.ChevronUp => '\uE70E',
        MaterialIconKind.ChevronDown => '\uE70D',
        MaterialIconKind.Close => '\uE711', // Cancel
        MaterialIconKind.Plus => '\uE710', // Add
        MaterialIconKind.Minus => '\uE738', // Remove
        MaterialIconKind.DotsHorizontal => '\uE712', // More
        MaterialIconKind.Pencil or MaterialIconKind.PencilOutline or MaterialIconKind.Pen => '\uE70F', // Edit
        MaterialIconKind.Delete or MaterialIconKind.TrashCanOutline => '\uE74D', // Delete
        MaterialIconKind.ContentSave or MaterialIconKind.ContentSaveOutline => '\uE74E', // Save
        MaterialIconKind.Printer => '\uE749', // Print
        MaterialIconKind.Refresh => '\uE72C', // Refresh
        MaterialIconKind.Sync => '\uE895', // Sync
        MaterialIconKind.Download or MaterialIconKind.DownloadOutline => '\uE896', // Download
        MaterialIconKind.Upload => '\uE898', // Upload
        MaterialIconKind.FolderPlus or MaterialIconKind.FolderPlusOutline => '\uE8F4', // NewFolder
        MaterialIconKind.ContentCopy => '\uE8C8', // Copy
        MaterialIconKind.EmailOutline => '\uE715', // Mail
        MaterialIconKind.Account or MaterialIconKind.AccountOutline => '\uE77B', // Contact
        MaterialIconKind.AccountGroup or MaterialIconKind.AccountGroupOutline or MaterialIconKind.AccountMultipleOutline => '\uE716', // People
        MaterialIconKind.AccountPlus or MaterialIconKind.AccountPlusOutline => '\uE8FA', // AddFriend
        MaterialIconKind.Calendar or MaterialIconKind.CalendarMonth or MaterialIconKind.CalendarMonthOutline => '\uE787', // Calendar
        MaterialIconKind.Lock or MaterialIconKind.LockOutline => '\uE72E', // Lock
        MaterialIconKind.LockOpenVariant or MaterialIconKind.LockOpenVariantOutline => '\uE785', // Unlock
        MaterialIconKind.Eye or MaterialIconKind.EyeOutline => '\uE890', // View
        MaterialIconKind.HelpCircleOutline => '\uE897', // Help
        MaterialIconKind.Information or MaterialIconKind.InformationOutline => '\uE946', // Info
        MaterialIconKind.Check => '\uE73E', // CheckMark
        MaterialIconKind.FileDocument or MaterialIconKind.FileDocumentOutline => '\uE8A5', // Document
        MaterialIconKind.FilePdfBox => '\uEA90', // PDF
        MaterialIconKind.FilterOutline or MaterialIconKind.FilterVariant => '\uE71C', // Filter
        MaterialIconKind.History => '\uE81C', // History
        MaterialIconKind.Web => '\uE774', // Globe
        MaterialIconKind.Wifi => '\uE701', // Wifi
        MaterialIconKind.Cloud or MaterialIconKind.CloudOutline => '\uE753', // Cloud
        MaterialIconKind.Image or MaterialIconKind.ImageOutline => '\uE91B', // Photo
        MaterialIconKind.Microphone or MaterialIconKind.MicrophoneOutline => '\uE720', // Microphone
        MaterialIconKind.Fingerprint => '\uE928', // Fingerprint
        MaterialIconKind.OpenInNew => '\uE8A7', // OpenInNewWindow
        _ => null
    };

    // Le contrôle n'active cette stratégie que sur le vrai bureau Windows 11. Ne pas
    // interroger les polices sur Android/iOS, Linux, Windows 10 ni dans un rendu mobile simulé.
    internal static bool UseSystemFont => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) && !Platform.IsMobile;

    private static readonly Lazy<GlyphTypeface?> Face = new(FindSystemFace);

    private static GlyphTypeface? FindSystemFace()
    {
        if (!FontManager.Current.TryGetGlyphTypeface(new Typeface(SystemFamily), out var face) || face is null)
            return null;
        // Le gestionnaire peut substituer une autre police : ne jamais dessiner son .notdef.
        return string.Equals(face.FamilyName, SystemFamily, StringComparison.OrdinalIgnoreCase) ? face : null;
    }

    internal static bool TryGetSystemGlyph(MaterialIconKind kind, out GlyphTypeface? face, out ushort glyph)
    {
        face = null;
        glyph = 0;
        if (!UseSystemFont || CodeFor(kind) is not { } code || Face.Value is not { } systemFace ||
            !systemFace.CharacterToGlyphMap.TryGetGlyph(code, out glyph) || glyph == 0)
            return false;
        face = systemFace;
        return true;
    }

    // Tailles optiques recommandées par Microsoft. Dans une case 18dp, le dessin
    // système utilise 16dp au centre ; aucun étirement vers une taille intermédiaire.
    internal static double OpticalSize(double bounds) => bounds switch
    {
        >= 64 => 64, >= 48 => 48, >= 40 => 40, >= 32 => 32, >= 24 => 24,
        >= 20 => 20, >= 16 => 16, _ => 0
    };

    internal static bool TryDraw(DrawingContext context, MaterialIconKind kind, IBrush foreground, Rect bounds)
    {
        var size = Math.Min(bounds.Width, bounds.Height);
        var em = OpticalSize(size);
        if (em == 0 || !TryGetSystemGlyph(kind, out var face, out var glyph) || face is null || CodeFor(kind) is not { } code)
            return false;
        // L'em système reste proportionnel ; l'encre est centrée, pas étirée. On réserve
        // une marge optique pour les glyphes dont les métriques dépassent exceptionnellement l'em.
        using var run = new GlyphRun(face, em, code.ToString().AsMemory(), new ushort[] { glyph }, new Point(0, 0));
        var ink = run.InkBounds;
        if (!double.IsFinite(ink.Width) || !double.IsFinite(ink.Height) || ink.Width <= 0 || ink.Height <= 0)
            return false;
        var scale = Math.Min(1d, (size - Math.Min(1d, size / 8)) / Math.Max(ink.Width, ink.Height));
        using var clip = context.PushClip(bounds);
        using var transform = context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(
            bounds.Center - ink.Center * scale));
        context.DrawGlyphRun(foreground, run);
        return true;
    }
}
