using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using Scolia.Bureau.Api;
using Scolia.Bureau.Infrastructure;
using Scolia.Bureau.Ribbon;
using Scolia.Bureau.ViewModels;

namespace Scolia.Bureau.Tests;

public sealed class ClientInvitationTests
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task Invitation_accessible_au_responsable_meme_si_enregistrement_automatique_en_attente(bool responsible, bool editable)
    {
        using var api = new ScoliaClient(new Uri("http://127.0.0.1:5080/"));
        var handler = new LicenseHandler();
        var field = typeof(ScoliaClient).GetField("http", BindingFlags.NonPublic | BindingFlags.Instance)!;
        ((HttpClient)field.GetValue(api)!).Dispose();
        field.SetValue(api, new HttpClient(handler) { BaseAddress = api.Server });
        var shell = new ShellViewModel(api, new Preferences());
        typeof(ShellViewModel).GetField("session", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(shell,
            new SessionDto(Guid.NewGuid(), "test", "Compte de test", "Secretariat", "Secrétariat",
                responsible ? [Perm.SettingsWrite] : [], false, "École de test", "TEST", "2026-2027", "FC", "243"));
        await shell.License.RefreshAsync();
        Assert.Equal(editable, shell.License.InvitationEditable);
        shell.License.Invitation = "invitation-fictive-de-32-caracteres";
        Assert.False(shell.License.CanSubmitInvitation);
        shell.License.Consent = true;
        Assert.Equal(editable, shell.License.CanSubmitInvitation);
        if (!responsible) return;
        await shell.License.Enroll.ExecuteAsync();
        Assert.Equal(1, handler.Enrollments);
        Assert.Contains("Invitation invalide", shell.License.Message);
        Assert.Equal("invitation-fictive-de-32-caracteres", shell.License.Invitation);
        Assert.False(shell.License.Loading);
        Assert.True(shell.License.CanSubmitInvitation);
    }

    private sealed class LicenseHandler : HttpMessageHandler
    {
        public int Enrollments { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Post)
            {
                Enrollments++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)
                { Content = JsonContent.Create(new { title = "Invitation invalide : demandez un nouveau code." }) });
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            { Content = JsonContent.Create(new SchoolLicenseStatus(false, true, false, "unregistered", null, null,
                "Enregistrement automatique en attente", false, null, true, true)) });
        }
    }
}
