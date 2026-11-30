using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Scolia.Updates;

namespace JPServices.Owner.Tests;

public sealed class OwnerUpdateTests
{
    private static string Entry(string tag, string file, string? hash = null, bool preview = false, string host = "github.com")
        => JsonSerializer.Serialize(new { tag_name = tag, draft = false, prerelease = preview,
            assets = new[] { new { name = file, size = 1024 * 1024,
                digest = "sha256:" + (hash ?? new string('a', 64)),
                browser_download_url = $"https://{host}/MPOLO-Jean-Paul/SCOLIA/releases/download/{tag}/{file}" } } });

    [Fact]
    public void Le_canal_console_ignore_le_client_et_les_preversions_et_choisit_la_plus_recente()
    {
        using var json = JsonDocument.Parse("[" + string.Join(",", new[] {
            Entry("scolia-pro-v9.0.0", "SCOLIA_Pro_9.0.0_Android.apk"),
            Entry("scolia-owner-v1.2.6", "SCOLIA_Console_1.2.6_Android.apk", preview: true),
            Entry("scolia-owner-v1.2.5", "SCOLIA_Console_1.2.5_Android.apk"),
            Entry("scolia-owner-v1.2.4", "SCOLIA_Console_1.2.4_Android.apk") }) + "]");
        var update = OfficialUpdateFeed.Select(json.RootElement, "scolia-owner-v", "SCOLIA_Console_", true, new Version(1, 2, 3));
        Assert.Equal(new Version(1, 2, 5), update!.Version);
        Assert.EndsWith("SCOLIA_Console_1.2.5_Android.apk", update.Url.AbsolutePath);
    }

    [Theory]
    [InlineData("SCOLIA_Console_1.2.5_Android_PREVIEW.apk", "github.com", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData("SCOLIA_Console_1.2.5_Android.apk", "example.org", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData("SCOLIA_Console_1.2.5_Android.apk", "github.com", "invalide")]
    public void Un_paquet_non_verifiable_est_signale_sans_redirection(string file, string host, string hash)
    {
        using var json = JsonDocument.Parse(Entry("scolia-owner-v1.2.5", file, hash, host: host));
        Assert.Throws<InvalidOperationException>(() => OfficialUpdateFeed.Select(json.RootElement, "scolia-owner-v", "SCOLIA_Console_", true, new Version(1, 2, 4)));
    }

    [Fact]
    public void Une_version_deja_installee_ne_propose_pas_de_telechargement()
    {
        using var json = JsonDocument.Parse(Entry("scolia-owner-v1.2.5", "SCOLIA_Console_1.2.5_Android.apk"));
        Assert.Null(OfficialUpdateFeed.Select(json.RootElement, "scolia-owner-v", "SCOLIA_Console_", true, new Version(1, 2, 5)));
    }

    private sealed class BinaryHandler(byte[] bytes) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Seul_un_installateur_complet_et_conforme_est_conserve(bool valid)
    {
        var bytes = new byte[1024 * 1024]; bytes[0] = (byte)'M'; bytes[1] = (byte)'Z';
        var hash = Convert.ToHexString(SHA256.HashData(bytes));
        var update = new OfficialUpdate(new Version(1,2,5), new Uri("https://github.com/MPOLO-Jean-Paul/SCOLIA/releases/download/scolia-owner-v1.2.5/SCOLIA_Console_Setup_1.2.5_Windows_x64.exe"), valid ? hash : new string('0',64), bytes.Length);
        var folder = Path.Combine(Path.GetTempPath(), "scolia-update-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var http = new HttpClient(new BinaryHandler(bytes));
            if (valid)
            {
                var file = await OwnerPackageDownloads.DownloadAsync(http, update, folder);
                Assert.Equal(bytes.Length, new FileInfo(file).Length);
            }
            else
            {
                await Assert.ThrowsAsync<IOException>(() => OwnerPackageDownloads.DownloadAsync(http, update, folder));
                Assert.Empty(Directory.GetFiles(folder));
            }
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }
}
