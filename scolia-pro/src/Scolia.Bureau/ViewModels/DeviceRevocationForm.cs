using Scolia.Bureau.Infrastructure;

namespace Scolia.Bureau.ViewModels;

/// <summary>Confirmation unique partagée par les deux entrées de gestion des appareils.</summary>
internal static class DeviceRevocationForm
{
    public static async Task<bool> AskAsync(ShellViewModel shell, Guid id, string name)
    {
        var session = shell.Session;
        if (session is null) return false;
        var form = new FormViewModel("Retirer cet appareil",
            $"« {name} » perdra son autorisation Wi-Fi et Internet. Les opérations déjà transmises sont conservées. Un nouveau QR sera nécessaire.", async f =>
        {
            if (!ReferenceEquals(shell.Session, session)) return false;
            var reason = f.Text("motif").Trim();
            if (reason.Length is < 5 or > 250)
            {
                f.Find("motif").Error = "Indiquez 5 à 250 caractères.";
                return false;
            }
            var password = f.Find("motDePasse");
            try
            {
                await shell.Api.SendAsync(HttpMethod.Post, $"api/jumelage/appareils/{id}/revoquer",
                    new { password = password.Text, reason });
                return true;
            }
            finally { password.Text = string.Empty; }
        }) { SubmitText = "Retirer l'accès" };
        form.Add("motif", "Motif du retrait", required: true);
        form.Add("motDePasse", "Votre mot de passe actuel", FieldKind.Secret, required: true);
        try { return await shell.Ask(form); }
        finally { form.Find("motDePasse").Text = string.Empty; }
    }
}
