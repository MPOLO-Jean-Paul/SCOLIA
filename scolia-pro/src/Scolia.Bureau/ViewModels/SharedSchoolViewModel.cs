using System.Net.Http;
using System.Text.Json;
using Scolia.Bureau.Api;
using Scolia.Bureau.Infrastructure;

namespace Scolia.Bureau.ViewModels;

public sealed class SharedSchoolViewModel : Observable, IAsyncDisposable
{
    private readonly CancellationTokenSource lifetime = new();
    private SharedSchoolClient? client;
    private bool closed;
    private bool signedIn;
    private string school = string.Empty;
    private string email = string.Empty;
    private string password = string.Empty;
    private string query = string.Empty;
    private string message = string.Empty;
    private string? lastSearch;
    private IReadOnlyList<SharedLearner> results = [];

    internal SharedSchoolViewModel(Action close)
    {
        SignIn = new AsyncCommand(SignInAsync);
        Search = new AsyncCommand(SearchAsync);
        Close = new RelayCommand(close);
    }

    public RelayCommand Close { get; }
    public AsyncCommand SignIn { get; }
    public AsyncCommand Search { get; }
    public string School { get => school; set => Set(ref school, value); }
    public string Email { get => email; set => Set(ref email, value); }
    public string Password { get => password; set => Set(ref password, value); }
    public string Query { get => query; set => Set(ref query, value); }
    public string Message { get => message; private set => Set(ref message, value); }
    public IReadOnlyList<SharedLearner> Results { get => results; private set => Set(ref results, value); }
    public bool SignedIn
    {
        get => signedIn;
        private set { if (Set(ref signedIn, value)) Raise(nameof(SignInRequired)); }
    }
    public bool SignInRequired => !SignedIn;

    private async Task SignInAsync()
    {
        if (closed || SignedIn) return;
        var accountSchool = School.Trim();
        var accountEmail = Email.Trim();
        var secret = Password;
        Password = string.Empty;
        Results = [];
        lastSearch = null;
        if (accountSchool.Length is < 1 or > 60 || accountEmail.Length is < 1 or > 254 ||
            secret.Length is < 1 or > 128)
        {
            Message = "Renseignez l’identifiant de l’établissement, votre e-mail et votre mot de passe SCOLIA Web.";
            return;
        }
        Message = "Connexion au service central…";
        var pending = new SharedSchoolClient();
        try
        {
            await pending.SignInAsync(accountSchool, accountEmail, secret, lifetime.Token);
            if (closed) return;
            client = pending;
            SignedIn = true;
            Message = "Recherchez un apprenant par son nom, son code ou son matricule.";
        }
        catch (Exception ex) when (ex is ApiException or HttpRequestException or OperationCanceledException)
        {
            if (!closed) Message = ex is ApiException ? ex.Message : "La connexion au service central est indisponible.";
        }
        finally
        {
            if (!ReferenceEquals(client, pending)) pending.Dispose();
        }
    }

    private async Task SearchAsync()
    {
        var term = Query.Trim();
        var session = client;
        if (session is null) return;
        if (term.Length is < 2 or > 100)
        {
            Message = "Saisissez entre 2 et 100 caractères.";
            return;
        }
        Message = "Recherche dans le registre central…";
        try
        {
            var page = await session.SearchAsync(term, lifetime.Token);
            if (closed || !ReferenceEquals(client, session)) return;
            Results = page.Items;
            lastSearch = term;
            Message = page.More ? "50 premiers dossiers. Précisez la recherche pour affiner." :
                Results.Count == 0 ? "Aucun dossier trouvé." : $"{Results.Count} dossier(s) trouvé(s).";
        }
        catch (Exception ex) when (ex is ApiException or HttpRequestException or OperationCanceledException or JsonException)
        {
            if (closed) return;
            if (ex is ApiException { Status: 401 or 403 or 423 })
            {
                Results = [];
                lastSearch = null;
                if (ex is ApiException { Status: 401 })
                {
                    client = null;
                    session.Dispose();
                    SignedIn = false;
                }
            }
            Message = ex switch
            {
                ApiException => ex.Message,
                _ when lastSearch is not null => "Connexion indisponible. La liste affiche la dernière recherche de cette session.",
                _ => "La connexion au service central est indisponible.",
            };
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (closed) return;
        closed = true;
        await lifetime.CancelAsync();
        lifetime.Dispose();
        Results = [];
        Password = string.Empty;
        Query = string.Empty;
        if (client is not { } session) return;
        client = null;
        using (session)
        using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
        {
            try { await session.SignOutAsync(timeout.Token); }
            catch (Exception ex) when (ex is ApiException or HttpRequestException or OperationCanceledException)
            {
                // Le jeton local est abandonné même lorsque le service est indisponible.
            }
        }
    }
}
