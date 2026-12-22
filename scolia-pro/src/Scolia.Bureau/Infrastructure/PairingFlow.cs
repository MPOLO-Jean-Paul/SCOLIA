using Scolia.Bureau.ViewModels;

namespace Scolia.Bureau.Infrastructure;

/// <summary>
/// Liaison par code QR, côté appareil qui rejoint : lire le code (appareil photo du téléphone, image ou texte collé
/// sur l'ordinateur), puis essayer le réseau local et, si disponible, le relais Render.
/// </summary>
public static class PairingFlow
{
    private static readonly TimeSpan ProbeDelay = TimeSpan.FromSeconds(4);

    /// <summary>Vrai sur un appareil qui a un appareil photo pour scanner ; sinon, une image du code est demandée.</summary>
    public static bool HasCamera => Platform.ScanQrAsync is not null || Platform.CaptureImageAsync is not null;

    /// <summary>
    /// Texte du code lu dans une photo ou dans une image choisie. Null si l'utilisateur annule ;
    /// une explication dans <paramref name="problem"/> si l'image ne montre pas de code lisible.
    /// </summary>
    public static async Task<(string? Text, string? Problem)> CaptureAsync(ShellViewModel shell, bool fromPhoto = false)
    {
        // En priorité : viseur Android en direct, sans photographier manuellement le QR.
        // La fonction native gère un recours local à l'appareil photo si le module manque.
        if (!fromPhoto && Platform.ScanQrAsync is { } liveScan)
        {
            var detected = await liveScan();
            if (string.IsNullOrWhiteSpace(detected)) return (null, null);
            return PairingCode.TryParse(detected, out _, out var problem)
                ? (detected, null) : (null, problem);
        }

        byte[]? image;
        if (fromPhoto && Platform.PickQrImageAsync is { } androidPicker)
            image = await androidPicker();
        else if (!fromPhoto && Platform.CaptureImageAsync is { } camera)
            image = await camera();
        else if (shell.PickFileHandler is { } pick)
            image = (await pick([".png", ".jpg", ".jpeg", ".bmp", ".webp"]))?.Data;
        else return (null, "Aucun appareil photo ni sélecteur d'image sur cet appareil. Collez le code de liaison.");

        if (image is null || image.Length == 0) return (null, null);
        if (image.Length > 12 * 1024 * 1024)
            return (null, "Cette photo est trop volumineuse (maximum 12 Mo). Recadrez le QR ou faites une capture d'écran.");
        string? text;
        try { text = await Task.Run(() => QrCodes.Read(image)); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException)
        { return (null, "Cette image n'est pas lisible. Importez une photo JPG ou PNG contenant le QR SCOLIA."); }
        if (text is null)
            return (null, "Aucun QR lisible : rapprochez-vous du code affiché, évitez les reflets ou importez une capture d'écran nette.");
        if (!PairingCode.TryParse(text, out _, out var error)) return (null, error);
        return (text, null);
    }

    /// <summary>
    /// Relie cet appareil au serveur du code. Rend le message à afficher : la réussite est suivie de la page de
    /// connexion du compte, l'échec dit quelle voie vérifier.
    /// </summary>
    public static Task<string> JoinAsync(ShellViewModel shell, string text, Action<string>? progress = null) =>
        JoinAsync(shell, text, progress, static address => new Api.ScoliaClient(address));

    internal static async Task<string> JoinAsync(ShellViewModel shell, string text, Action<string>? progress,
        Func<Uri, Api.ScoliaClient> clientFactory)
    {
        if (!PairingCode.TryParse(text, out var code, out var error) || code is null) return error;

        // Un simple lien sans autorisation ne doit jamais remplacer l'établissement déjà connecté.
        if (string.IsNullOrWhiteSpace(code.AccessTicket))
            return "Ce code ne contient aucune autorisation. Demandez un nouveau QR au responsable de l'établissement.";

        // Ne jamais transformer un ancien QR HTTPS privé en liaison HTTP locale.
        // Ces QR historiques peuvent être rejumelés par Render, sinon le
        // responsable génère un nouveau code dans la version actuelle.
        if (code.TailnetAddresses.Any(address => address.Scheme == Uri.UriSchemeHttps))
        {
            var secureInternet = await TryInternetAsync(shell, code, progress, clientFactory);
            return secureInternet ?? "Ce code QR utilise une ancienne connexion privée. Générez un nouveau code QR sur le serveur, avec l'accès par Internet actif.";
        }

        progress?.Invoke("Recherche sur le réseau local…");
        var lan = await CheckRoutesAsync(code.LanAddresses, code, clientFactory);
        if (lan is { } local)
        {
            progress?.Invoke("Serveur local reconnu : vérification de l'invitation…");
            using var probe = clientFactory(local.Address);
            return await ActivateAsync(shell, code, local.School, probe,
                _ => shell.JoinAsync(new DiscoveredServer(local.Address.Host, local.School,
                    Machine(code, local.Address), string.Empty, local.Address)), progress);
        }

        var internet = await TryInternetAsync(shell, code, progress, clientFactory);
        if (internet is not null) return internet;

        return code.HasInvitation
            ? $"Le serveur de {code.School} ne répond pas. Vérifiez sa connexion Internet et son accès par Internet, ou rejoignez le même Wi-Fi."
            : $"Le serveur de {code.School} ne répond pas sur ce réseau local. Vérifiez que les appareils sont sur le même Wi-Fi.";
    }

    private static async Task<string?> TryInternetAsync(
        ShellViewModel shell, PairingCode code, Action<string>? progress, Func<Uri, Api.ScoliaClient> clientFactory)
    {
        if (!code.HasInvitation) return null;
        progress?.Invoke("Connexion Internet chiffrée…");
        try
        {
            var link = Scolia.Transport.RemoteLink.Parse(code.Invitation!);
            using var probe = clientFactory(link.VirtualServer);
            probe.UseRemote(link);
            // Un relais gratuit endormi et un réseau mobile lent demandent bien plus que quelques secondes :
            // jusqu'à une minute d'essais, en disant ce qui se passe.
            if (!await ReachInternetAsync(probe, progress)) return null;
            return await ActivateAsync(shell, code, code.School, probe,
                linked => shell.JoinInternetAsync(link, linked.SchoolName), progress);
        }
        catch (FormatException ex) { return ex.Message; }
        catch (Exception ex) when (ex is HttpRequestException or Api.ApiException or TaskCanceledException or IOException)
        { return null; }
    }

    private sealed record AvailableRoute(Uri Address, string School);

    private static async Task<AvailableRoute?> CheckRoutesAsync(
        IEnumerable<Uri> addresses, PairingCode code, Func<Uri, Api.ScoliaClient> clientFactory)
    {
        var candidates = addresses.Take(6).ToArray();
        if (candidates.Length == 0) return null;
        var probes = candidates.Select(async (address, priority) =>
        {
            var school = await RespondsAsync(address, clientFactory);
            // Ne jamais jumeler un autre établissement trouvé sur la même plage réseau.
            if (school is null || (code.School != "Établissement" &&
                !string.Equals(school.Trim(), code.School.Trim(), StringComparison.OrdinalIgnoreCase)))
                return (priority, route: (AvailableRoute?)null);
            return (priority, route: new AvailableRoute(address, school));
        });
        var results = await Task.WhenAll(probes);
        return results.OrderBy(x => x.priority).Select(x => x.route).FirstOrDefault(x => x is not null);
    }

    /// <summary>Accepter le ticket sur le client isolé AVANT de modifier la connexion du poste.
    /// Une invitation invalide ne peut ainsi ni fermer sa session ni arrêter son serveur.</summary>
    public static async Task<T> ValidateBeforeSwitchAsync<T>(Func<Task<Api.ScoliaClient.PairedDevice>> accept,
        Func<Api.ScoliaClient.PairedDevice, Task<T>> switchConnection)
    {
        var linked = await accept();
        return await switchConnection(linked);
    }

    private static async Task<string> ActivateAsync(ShellViewModel shell, PairingCode code, string school,
        Api.ScoliaClient probe, Func<Api.ScoliaClient.PairedDevice, Task> switchConnection, Action<string>? progress)
    {
        if (string.IsNullOrWhiteSpace(code.AccessTicket))
            return "Ce code ne contient aucune autorisation. Demandez au serveur un nouveau QR.";
        var accepted = false;
        try
        {
            progress?.Invoke("Vérification de l'autorisation de cet appareil…");
            var message = await ValidateBeforeSwitchAsync(
                () => probe.AcceptDeviceInvitationAsync(code.AccessTicket), async linked =>
                {
                    accepted = true;
                    if (school != "Établissement" &&
                        !string.Equals(school.Trim(), linked.SchoolName.Trim(), StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("L'établissement confirmé ne correspond pas au QR.");
                    await switchConnection(linked);
                    return shell.CompleteDeviceInvitation(linked);
                });
            // Seul le QR émis par le serveur contient la route WSS et le ticket
            // qui vient d'être accepté. Ce même appareil peut désormais retrouver
            // le serveur sur Render sans nouveau QR lorsqu'il quitte le Wi-Fi.
            if (code.HasInvitation && !shell.IsServerComputer)
            {
                try
                {
                    var link = Scolia.Transport.RemoteLink.Parse(code.Invitation!);
                    if (DevicePairingStore.CopyForTrustedRoute(shell.Api.Server, link.VirtualServer))
                        RemoteConnection.Save(new RemoteConfiguration(link, false, school));
                }
                catch (Exception ex) when (ex is FormatException or IOException or UnauthorizedAccessException or
                    System.Security.Cryptography.CryptographicException)
                {
                    message += " Le secours Internet n'a pas été mémorisé ; vérifiez le stockage sécurisé de cet appareil.";
                }
            }
            shell.Notify(message);
            return message;
        }
        catch (Api.ApiException ex) when (ex.Status is 401 or 403 or 429)
        {
            return accepted
                ? "Invitation acceptée, mais le changement de serveur n’a pas abouti. Vérifiez la connexion et réessayez."
                : "L'invitation est expirée, déjà utilisée ou non autorisée. Votre connexion actuelle est conservée. Demandez au serveur un nouveau QR.";
        }
        catch (InvalidOperationException ex)
        {
            return ex.Message;
        }
        catch (Exception ex) when (ex is Api.OfflineException or HttpRequestException or TaskCanceledException or IOException)
        {
            return "Le jumelage n'a pas pu être terminé. Vérifiez le Wi-Fi ou Internet et demandez un nouveau QR si nécessaire.";
        }
    }

    /// <summary>Nom de l'établissement si SCOLIA répond à cette adresse dans le délai, sinon null.</summary>
    private static async Task<string?> RespondsAsync(Uri address, Func<Uri, Api.ScoliaClient> clientFactory)
    {
        try
        {
            using var probe = clientFactory(address);
            if (!await WithinAsync(probe.IsRunningAsync())) return null;
            var status = await probe.GetAsync<Api.SetupStatusDto>("api/installation").WaitAsync(ProbeDelay);
            return status.SchoolName ?? "Établissement";
        }
        catch (Exception ex) when (ex is HttpRequestException or Api.ApiException or TaskCanceledException or IOException or TimeoutException) { return null; }
    }

    public static readonly TimeSpan InternetWait = TimeSpan.FromSeconds(60);

    private static async Task<bool> ReachInternetAsync(Api.ScoliaClient probe, Action<string>? progress)
    {
        var started = DateTime.UtcNow;
        for (var attempt = 1; DateTime.UtcNow - started < InternetWait; attempt++)
        {
            if (await probe.IsRunningAsync()) return true;
            progress?.Invoke(attempt == 1
                ? "Réveil du relais Internet et recherche du serveur… (jusqu'à une minute)"
                : $"Le serveur ne répond pas encore par Internet, nouvel essai ({attempt})…");
            await Task.Delay(TimeSpan.FromSeconds(3));
        }
        return false;
    }

    private static async Task<bool> WithinAsync(Task<bool> check)
    {
        var done = await Task.WhenAny(check, Task.Delay(ProbeDelay));
        return done == check && await check;
    }

    private static string Machine(PairingCode code, Uri address) => code.Machine.Length > 0 ? code.Machine : address.Host;
}
