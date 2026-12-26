namespace Scolia.Bureau.Infrastructure;

internal sealed record ParentPreparationResult(string Status, string Notice);

/// <summary>Uniquement contact parent vérifié de RDC, jamais téléphone personnel de l'apprenant.</summary>
internal static class ParentWhatsApp
{
    internal static string? Digits(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var phone = raw.Trim();
        if (phone.StartsWith('+')) phone = phone[1..];
        if (phone.Length == 10 && phone[0] == '0') phone = "243" + phone[1..];
        if (phone.Length != 12 || !phone.StartsWith("243", StringComparison.Ordinal) || phone[3] == '0' || phone.Any(c => c < '0' || c > '9')) return null;
        return phone;
    }

    internal static string Link(string digits, string message)
    {
        if (Digits(digits) != digits) throw new ArgumentException("Numéro parent invalide.");
        return "https://wa.me/" + digits + "?text=" + Uri.EscapeDataString(message);
    }
}
