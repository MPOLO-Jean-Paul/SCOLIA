using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Media;
using Scolia.Updates;

namespace JPServices.Owner;

internal static class OwnerPackageDownloads
{
    internal static async Task<string> DownloadAsync(HttpClient http, OfficialUpdate update, string folder,
        Action<long>? progress = null, CancellationToken cancellation = default)
    {
        Directory.CreateDirectory(folder);
        var target = Path.Combine(folder, Path.GetFileName(update.Url.AbsolutePath));
        async Task<bool> Valid(string file)
        {
            if (!File.Exists(file)) return false;
            await using var input = File.OpenRead(file);
            if (input.Length != update.Size) return false;
            var magic = new byte[2];
            if (await input.ReadAsync(magic, cancellation) != 2 || magic[0] != 'M' || magic[1] != 'Z') return false;
            input.Position = 0;
            return Convert.ToHexString(await SHA256.HashDataAsync(input, cancellation)).Equals(update.Sha256, StringComparison.OrdinalIgnoreCase);
        }
        if (await Valid(target)) return target;
        var partial = target + ".part";
        try
        {
            using var response = await http.GetAsync(update.Url, HttpCompletionOption.ResponseHeadersRead, cancellation);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength is long size && size != update.Size)
                throw new IOException("La taille du programme ne correspond pas à la version officielle.");
            await using (var input = await response.Content.ReadAsStreamAsync(cancellation))
            await using (var output = File.Create(partial))
            {
                var buffer = new byte[128 * 1024];
                long received = 0;
                int count;
                while ((count = await input.ReadAsync(buffer, cancellation)) > 0)
                {
                    received += count;
                    if (received > update.Size) throw new IOException("Le téléchargement dépasse la taille attendue.");
                    await output.WriteAsync(buffer.AsMemory(0, count), cancellation);
                    progress?.Invoke(received);
                }
            }
            if (!await Valid(partial)) throw new IOException("L'intégrité du programme n'a pas pu être confirmée. Relancez le téléchargement.");
            File.Move(partial, target, overwrite: true);
            return target;
        }
        finally { if (File.Exists(partial)) File.Delete(partial); }
    }
}

internal static class OwnerDesktopUpdates
{
    private static readonly HttpClient Http = CreateClient();
    private static int running;
    private static DateTimeOffset checkedAt;
    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(35) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("SCOLIA-Console-Updater/" + OwnerInfo.Version);
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    internal static async Task<string> CheckAsync(Window owner, bool manual)
    {
        if (Interlocked.Exchange(ref running, 1) != 0) return "Une vérification est déjà en cours.";
        try
        {
            if (!manual && DateTimeOffset.UtcNow - checkedAt < TimeSpan.FromHours(6)) return "";
            checkedAt = DateTimeOffset.UtcNow;
            using var response = await Http.GetAsync("https://api.github.com/repos/MPOLO-Jean-Paul/SCOLIA/releases?per_page=50");
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var update = OfficialUpdateFeed.Select(json.RootElement, "scolia-owner-v", "SCOLIA_Console_Setup_", false, new Version(OwnerInfo.Version));
            if (update is null) return "SCOLIA Console est à jour.";
            if (!await Ask(owner, "SCOLIA Console " + update.Version,
                $"Une mise à jour est disponible ({update.Size / 1048576d:F1} Mo). Téléchargez-la ici, puis ouvrez l'assistant Windows. Vos accès et vos réglages sont conservés.", "Télécharger"))
                return "Mise à jour disponible : " + update.Version;
            using var cancellation = new CancellationTokenSource();
            var dialog = Dialog("Téléchargement de la console", out var body);
            var status = new TextBlock { Text = "Connexion au service de mise à jour…", TextWrapping = TextWrapping.Wrap };
            var bar = new ProgressBar { Minimum = 0, Maximum = 100, Height = 8 };
            body.Children.Add(status); body.Children.Add(bar);
            var cancel = ActionButton("Annuler", () => cancellation.Cancel(), false);
            body.Children.Add(cancel);
            dialog.Closed += (_, _) => cancellation.Cancel();
            dialog.Show(owner);
            string path;
            try
            {
                path = await OwnerPackageDownloads.DownloadAsync(Http, update,
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "JP-Services", "SCOLIA Console", "MisesAJour"),
                    received => { bar.Value = received * 100d / update.Size; status.Text = $"{received / 1048576d:F1} / {update.Size / 1048576d:F1} Mo"; }, cancellation.Token);
            }
            finally { dialog.Close(); }
            if (!await Ask(owner, "Mise à jour prête", "L’intégrité du programme a été vérifiée (SHA-256). Sa signature Windows sera contrôlée avant l’ouverture de l’assistant.", "Installer"))
                return "Mise à jour téléchargée. Relancez la recherche pour l'installer.";
            await EnsureTrustedInstallerAsync(path);
            using var process = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })
                ?? throw new IOException("Windows n'a pas pu ouvrir le programme d'installation.");
            if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop) desktop.Shutdown();
            return "Installation démarrée.";
        }
        catch (OperationCanceledException) { return "Téléchargement annulé. Vous pouvez le relancer ici."; }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        { return "Mise à jour indisponible. Vérifiez Internet puis réessayez. " + (ex is IOException ? ex.Message : ""); }
        finally { Interlocked.Exchange(ref running, 0); }
    }

    internal static async Task EnsureTrustedInstallerAsync(string path)
    {
        if (!OperatingSystem.IsWindows()) throw new IOException("La signature de cet installateur doit être vérifiée sous Windows.");
        // Utiliser uniquement Windows PowerShell fourni par le système, jamais le PATH.
        var executable = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");
        var info = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-Command",
            "$ErrorActionPreference = 'Stop'; $s = Get-AuthenticodeSignature -LiteralPath $env:SCOLIA_UPDATE_PATH; if ($s.Status -eq 'Valid' -and $null -ne $s.SignerCertificate) { exit 0 }; exit 1" })
            info.ArgumentList.Add(argument);
        info.Environment["SCOLIA_UPDATE_PATH"] = Path.GetFullPath(path);
        using var process = Process.Start(info) ?? throw new IOException("Impossible de vérifier la signature Windows.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(); } catch (InvalidOperationException) { }
            throw new IOException("La vérification de la signature Windows a expiré. Installation refusée.");
        }
        if (process.ExitCode != 0) throw new IOException("La signature Authenticode de l’installateur n’est pas approuvée par Windows. Installation refusée.");
    }

    private static Button ActionButton(string label, Action action, bool primary)
    {
        var button = new Button { Content = label, HorizontalAlignment = HorizontalAlignment.Stretch, MinHeight = 44,
            Background = primary ? OwnerPalette.Blue : OwnerPalette.BlueWash,
            Foreground = primary ? OwnerPalette.OnBlue : OwnerPalette.Ink };
        button.Classes.Add("ownercmd"); button.Classes.Add(primary ? "ownerprimary" : "ownersecondary");
        button.Click += (_, _) => action();
        return button;
    }
    private static Window Dialog(string title, out StackPanel body)
    {
        body = new StackPanel { Spacing = 16, Margin = new Thickness(24) };
        Scolia.Bureau.Infrastructure.TouchFeedback.Attach(body,
            () => OwnerShell.SystemAnimationsEnabled() && (OwnerVault.Current?.LoadTransitions() ?? true));
        body.Children.Add(new TextBlock { Text = title, FontSize = 20, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
        return new Window { Title = title, Content = body, Width = 480, SizeToContent = SizeToContent.Height,
            CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = OwnerPalette.Paper };
    }
    private static Task<bool> Ask(Window owner, string title, string message, string accept)
    {
        var dialog = Dialog(title, out var body);
        body.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap });
        body.Children.Add(ActionButton(accept, () => dialog.Close(true), true));
        body.Children.Add(ActionButton("Plus tard", () => dialog.Close(false), false));
        return dialog.ShowDialog<bool>(owner);
    }
}
