using System.Globalization;
using Scolia.Application.Abstractions;
using Scolia.Domain.Students;

namespace Scolia.Infrastructure.Documents;

/// <summary>
/// Dessin commun des cartes d'accès (PDF de l'ordinateur, PDF du téléphone, Word) : mêmes mesures, mêmes couleurs,
/// mêmes textes. Modèle « porte-badge universitaire » : en-tête centré (logo, nom de l'établissement en capitales
/// à empattements, service, filet, contacts), « Session AAAA » en grand, souligné, matricule, noms et promotion
/// en capitales espacées, logo de l'établissement en haut à gauche et en bas à droite, bande de couleur de la filière
/// en bas. Le cachet n'est pas imprimé : l'établissement appose son cachet original à la main après l'impression.
/// Toutes les mentions viennent de l'établissement configuré.
/// Les mesures sont en millimètres depuis le coin supérieur gauche de la carte (85,60 × 53,98 mm).
/// </summary>
public static class CardDesign
{
    // ---------- Couleurs ----------
    public const string Paper = "#FFFFFF";
    public const string Frame = "#C9CFD8";
    public const string HeaderInk = "#2B2F36";
    public const string HeaderMuted = "#4A5058";
    public const string SessionInk = "#6A6FB8";
    public const string IdentityInk = "#4B525C";

    // ---------- Polices ----------
    public const string SerifFamily = "Liberation Serif";
    public const string SansFamily = "Montserrat";

    // ---------- En-tête ----------
    public const float LogoMm = 11f;
    public const float HeaderGapMm = 1.8f;
    public const float HeaderTextMm = 41f;
    public const float HeaderTopMm = 2.9f;
    public const float HeaderHeightMm = 13.2f;
    public static float HeaderLeftMm => (StudentCardRules.CardWidthMm - (LogoMm + HeaderGapMm + HeaderTextMm)) / 2f;
    public static float HeaderTextLeftMm => HeaderLeftMm + LogoMm + HeaderGapMm;
    public const float DepartmentPt = 3.5f;
    public const float ContactPt = 3.1f;

    // ---------- QR de contrôle (coin supérieur droit, discret) ----------
    public const float QrMm = 9.4f;
    public const float QrMarginMm = 2.1f;
    public static float QrLeftMm => StudentCardRules.CardWidthMm - QrMarginMm - QrMm;

    // ---------- Session ----------
    public const float SessionTopMm = 17.6f;
    public const float SessionPt = 15.5f;

    // ---------- Identité ----------
    public const float IdentityLeftMm = 9.5f;
    public const float IdentityTopMm = 28.3f;
    public const float IdentityStepMm = 4.75f;
    public const float IdentityMaxPt = 7.3f;
    public const float IdentityMinPt = 4.2f;
    /// <summary>Hauteur d'une ligne d'identité : une seule ligne y tient, un texte trop long est réduit, jamais renvoyé à la ligne.</summary>
    public const float IdentityLineMm = 3.4f;
    public const float IdentityTracking = 0.06f;
    public static float IdentityWidthMm => StudentCardRules.CardWidthMm - IdentityLeftMm - 2.2f;
    public static float IdentityWidthForLine(int index) => index == 2 ? BottomLogoLeftMm - IdentityLeftMm - 1.2f : IdentityWidthMm;

    // ---------- Pied : second logo et bande de filière ----------
    /// <summary>Bande de couleur en bas de la carte : une couleur par filière.</summary>
    public const float BandMm = 3.4f;
    /// <summary>Second logo de l'établissement, en bas à droite, au-dessus de la bande.</summary>
    public const float BottomLogoMm = 10f;
    public const float BottomLogoRightMm = 2.6f;
    public const float BottomLogoGapMm = 1.3f;
    public static float BottomLogoLeftMm => StudentCardRules.CardWidthMm - BottomLogoRightMm - BottomLogoMm;
    public static float BottomLogoTopMm => StudentCardRules.CardHeightMm - BandMm - BottomLogoGapMm - BottomLogoMm;
    public static float BandTopMm => StudentCardRules.CardHeightMm - BandMm;

    private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");

    // ---------- Textes ----------

    /// <summary>Nom de l'établissement, en capitales : la première ligne de l'en-tête.</summary>
    public static string SchoolName(SchoolCardHeader header) => header.Institute.Trim().ToUpper(Fr);

    /// <summary>Taille du nom : deux lignes au plus dans la largeur de l'en-tête, plus petit quand il est long.</summary>
    public static float SchoolNamePt(string name) => name.Length switch
    {
        <= 46 => 6.7f,
        <= 60 => 5.9f,
        <= 78 => 5.1f,
        _ => 4.4f,
    };

    /// <summary>Service ou tutelle, sous le nom : direction et division, sinon le ministère.</summary>
    public static string? Department(SchoolCardHeader header)
    {
        var service = Join(" · ", header.Direction, header.Division);
        return (service ?? Clean(header.Ministry))?.ToUpper(Fr);
    }

    /// <summary>Contacts sous le filet : téléphone, courriel et site, puis adresse, ville et pays.</summary>
    public static IReadOnlyList<string> Contacts(SchoolCardHeader header)
    {
        var lines = new List<string>();
        var phone = Clean(header.Phone);
        if (Join("  ·  ", phone is null ? null : "Tél. " + phone, header.Email, header.Website) is { } first) lines.Add(first);
        if (Join(", ", header.Address, header.CityZone, header.Country) is { } second) lines.Add(second);
        return lines;
    }

    /// <summary>Titre de la carte : « Session 2026 ».</summary>
    public static string SessionTitle(string session) => "Session " + StudentCardRules.SessionYear(session);

    /// <summary>Noms comme sur la carte modèle : nom et post-nom en capitales, prénom tel qu'écrit (« MUKENDI TSHIDIBI Danny »).</summary>
    public static string DisplayName(CardItem card)
    {
        var family = string.Join(' ', new[] { card.LastName, card.MiddleName }.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v.Trim().ToUpper(Fr)));
        var first = card.FirstName.Trim();
        if (first.Length > 0 && first == first.ToUpper(Fr))
            first = Fr.TextInfo.ToTitleCase(first.ToLower(Fr));
        return string.Join(' ', new[] { family, first }.Where(v => v.Length > 0));
    }

    /// <summary>Les trois lignes d'identité, libellé et valeur.</summary>
    public static IReadOnlyList<(string Label, string Value)> Identity(CardItem card) =>
    [
        ("MATRICULE", card.Matricule.Trim().ToUpper(Fr)),
        ("NOMS", DisplayName(card)),
        ("PROMOTION", card.Classe.Trim().ToUpper(Fr)),
    ];

    /// <summary>
    /// Taille commune des trois lignes d'identité : la plus longue tient dans la largeur, les trois restent de même corps,
    /// comme sur la carte modèle.
    /// </summary>
    public static float IdentityPt(CardItem card)
    {
        var fit = Identity(card).Select((line, index) =>
            IdentityWidthForLine(index) / (Ems(line.Label + " : " + line.Value, IdentityTracking) * 1.08f * PtToMm)).Min();
        return Math.Min(fit, IdentityMaxPt);
    }

    /// <summary>Un point typographique en millimètres.</summary>
    public const float PtToMm = 25.4f / 72f;

    /// <summary>Largeur approchée d'un texte en cadratins (Montserrat), espacement compris.</summary>
    public static float Ems(string text, float tracking = 0) => text.Sum(c => Weight(c) + tracking);

    private static float Weight(char c) => c switch
    {
        ' ' => 0.28f,
        '•' or '·' or '.' or ',' or ':' or '\'' => 0.32f,
        'I' or 'l' or 'i' or 'j' or '1' => 0.34f,
        'M' or 'W' or 'm' or 'w' => 0.88f,
        _ when char.IsUpper(c) => 0.70f,
        _ when char.IsDigit(c) => 0.64f,
        _ => 0.58f,
    };


    public enum HeaderKind { Name, Department, Contact }

    public sealed record HeaderPlan(IReadOnlyList<string> Name, IReadOnlyList<string> Department,
        IReadOnlyList<string> Contacts, float NamePt, float DepartmentPt, float ContactPt)
    {
        public float NameStep => NamePt * 1.28f;
        public float DepartmentStep => DepartmentPt * 1.28f;
        public float ContactStep => ContactPt * 1.28f;
        public float HeightPt => Name.Count * NameStep + Department.Count * DepartmentStep +
            (Contacts.Count == 0 ? 0 : HeaderRuleGapPt + Contacts.Count * ContactStep);
    }

    public const float HeaderRuleGapPt = 0.9f / PtToMm;
    // Marge interne à droite : le texte n'arrive jamais au QR ni au bord de la carte.
    public static float HeaderUsableWidthPt => Math.Min(HeaderTextMm - 0.6f,
        QrLeftMm - HeaderTextLeftMm - 1.2f) / PtToMm;
    public static float HeaderUsableHeightPt => HeaderHeightMm / PtToMm - 0.8f;

    /// <summary>En-tête sans perte de texte. Retour à la ligne à la largeur disponible, puis réduction
    /// proportionnelle seulement si le bloc complet n'entre pas entre le bord et la session.
    /// Le mobile fournit la mesure Skia précise ; Word et QuestPDF utilisent une marge conservatrice.</summary>
    public static HeaderPlan FitHeader(SchoolCardHeader header, Func<HeaderKind, string, float, float, float>? measure = null)
    {
        measure ??= (_, text, size, tracking) => Ems(text, tracking) * size * 1.16f;
        var name = SchoolName(header);
        var department = Department(header);
        var contacts = Contacts(header);
        for (var scale = 1f; scale >= 0.12f; scale *= 0.94f)
        {
            var namePt = SchoolNamePt(name) * scale;
            var departmentPt = DepartmentPt * scale;
            var contactPt = ContactPt * scale;
            var plan = new HeaderPlan(
                WrapHeader(name, s => measure(HeaderKind.Name, s, namePt, 0.02f)),
                department is null ? [] : WrapHeader(department, s => measure(HeaderKind.Department, s, departmentPt, 0.08f)),
                contacts.SelectMany(c => WrapHeader(c, s => measure(HeaderKind.Contact, s, contactPt, 0))).ToList(),
                namePt, departmentPt, contactPt);
            if (plan.HeightPt <= HeaderUsableHeightPt) return plan;
        }
        throw new InvalidOperationException("Les mentions de l'établissement sont trop longues pour l'en-tête des cartes. Veuillez les raccourcir.");
    }

    private static IReadOnlyList<string> WrapHeader(string text, Func<string, float> width)
    {
        var lines = new List<string>();
        var current = string.Empty;
        foreach (var word in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = current.Length == 0 ? word : current + " " + word;
            if (width(candidate) <= HeaderUsableWidthPt) { current = candidate; continue; }
            if (current.Length > 0) lines.Add(current);
            current = string.Empty;
            // Adresses, liens et mots sans espace : coupure aux éléments Unicode, jamais au milieu d'un accent.
            foreach (var element in TextElements(word))
            {
                if (current.Length > 0 && width(current + element) > HeaderUsableWidthPt)
                {
                    lines.Add(current);
                    current = string.Empty;
                }
                current += element;
            }
        }
        if (current.Length > 0) lines.Add(current);
        return lines;
    }

    public static IEnumerable<string> TextElements(string text)
    {
        var elements = StringInfo.GetTextElementEnumerator(text);
        while (elements.MoveNext()) yield return elements.GetTextElement();
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? Join(string separator, params string?[] values)
    {
        var parts = values.Select(Clean).Where(v => v is not null).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return parts.Count == 0 ? null : string.Join(separator, parts);
    }

    /// <summary>Couleur avec transparence au format #AARRGGBB.</summary>
    public static string WithAlpha(string color, byte alpha) => $"#{alpha:X2}{color.TrimStart('#')}";
}
