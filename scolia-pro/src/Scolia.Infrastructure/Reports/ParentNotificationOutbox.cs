using Microsoft.Data.Sqlite;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;

namespace Scolia.Infrastructure.Reports;

// Provider-independent durable metadata only. No phone number, names, grades, message body, token or PDF is written here.
// Intended for a private school-local DB. Currently not started by a hosted worker or exposed by an API.
public sealed record ParentNotice(string Key, Guid SchoolId, Guid EnrollmentId, string Purpose, string Revision, string ConsentRevision, string ContactProof);
public sealed record ParentNoticeDelivery(string ContactProof, string Digits, byte[]? Pdf)
{
    public override string ToString() => "ParentNoticeDelivery [confidentiel]";
}
public interface IParentNoticeTransport
{
    bool Enabled { get; }
    Task<string> SendAsync(ParentNotice notice, ParentNoticeDelivery delivery, CancellationToken ct);
}

public sealed class ParentNotificationOutbox : IDisposable
{
    private readonly string connectionString;
    private readonly SemaphoreSlim dispatch = new(1);
    public ParentNotificationOutbox(string connectionString)
    {
        this.connectionString = connectionString;
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS parent_consent (
              school TEXT NOT NULL, enrollment TEXT NOT NULL, revision TEXT NOT NULL, proof TEXT NOT NULL,
              PRIMARY KEY(school,enrollment)
            );
            CREATE TABLE IF NOT EXISTS parent_auto_consent (
              school TEXT NOT NULL, enrollment TEXT NOT NULL, purpose TEXT NOT NULL, proof TEXT NOT NULL, granted INTEGER NOT NULL,
              PRIMARY KEY(school,enrollment,purpose)
            );
            CREATE TABLE IF NOT EXISTS parent_notice (
              key TEXT PRIMARY KEY, school TEXT NOT NULL, enrollment TEXT NOT NULL,
              purpose TEXT NOT NULL, revision TEXT NOT NULL, consent TEXT NOT NULL, proof TEXT NOT NULL,
              state TEXT NOT NULL DEFAULT 'pending', provider_id TEXT NULL,
              UNIQUE(school,enrollment,purpose,revision)
            );
            """;
        command.ExecuteNonQuery();
    }

    public void Dispose() => dispatch.Dispose();

    private SqliteConnection Open()
    {
        var db = new SqliteConnection(connectionString);
        db.Open();
        return db;
    }

    private static void ValidateProof(string proof)
    {
        if (proof.Length != 64 || !proof.All(Uri.IsHexDigit))
            throw new ArgumentException("Une preuve HMAC du contact est obligatoire.");
    }

    public static string ContactProof(byte[] privateKey, Guid school, Guid enrollment, string digits)
    {
        if (privateKey.Length < 32 || string.IsNullOrWhiteSpace(digits) || digits.Any(c => c < '0' || c > '9'))
            throw new ArgumentException("Contact invalide.");
        return Convert.ToHexString(HMACSHA256.HashData(privateKey,
            System.Text.Encoding.UTF8.GetBytes($"{school:N}:{enrollment:N}:{digits}")));
    }

    /// <summary>Un renouvellement du consentement annule toute préparation non envoyée du contact précédent.</summary>
    public void Grant(Guid school, Guid enrollment, string proof)
    {
        ValidateProof(proof);
        using var db = Open();
        using var tx = db.BeginTransaction();
        using var replace = db.CreateCommand();
        replace.Transaction = tx;
        replace.CommandText = """
            INSERT INTO parent_consent(school,enrollment,revision,proof) VALUES($school,$id,$revision,$proof)
            ON CONFLICT(school,enrollment) DO UPDATE SET revision=excluded.revision,proof=excluded.proof;
            DELETE FROM parent_auto_consent WHERE school=$school AND enrollment=$id;
            UPDATE parent_notice SET state='cancelled' WHERE school=$school AND enrollment=$id AND state='pending';
            """;
        replace.Parameters.AddWithValue("$school", school.ToString("N"));
        replace.Parameters.AddWithValue("$id", enrollment.ToString("N"));
        replace.Parameters.AddWithValue("$revision", Guid.NewGuid().ToString("N"));
        replace.Parameters.AddWithValue("$proof", proof);
        replace.ExecuteNonQuery();
        tx.Commit();
    }

    public bool HasConsent(Guid school, Guid enrollment, string proof)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT count(*) FROM parent_consent WHERE school=$school AND enrollment=$id AND proof=$proof";
        cmd.Parameters.AddWithValue("$school",school.ToString("N"));
        cmd.Parameters.AddWithValue("$id",enrollment.ToString("N"));
        cmd.Parameters.AddWithValue("$proof",proof);
        return Convert.ToInt64(cmd.ExecuteScalar()) == 1;
    }

    /// <summary>Manual handoff explicitly distinguished from network acceptance or delivery.</summary>
    public bool MarkPrepared(Guid school, Guid enrollment, string purpose, string revision)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            UPDATE parent_notice SET state='manual-prepared' WHERE school=$school AND enrollment=$id AND purpose=$purpose AND revision=$revision
            AND state='pending' AND EXISTS(SELECT 1 FROM parent_consent c WHERE c.school=parent_notice.school AND c.enrollment=parent_notice.enrollment
            AND c.revision=parent_notice.consent AND c.proof=parent_notice.proof);
            """;
        cmd.Parameters.AddWithValue("$school",school.ToString("N"));
        cmd.Parameters.AddWithValue("$id",enrollment.ToString("N"));
        cmd.Parameters.AddWithValue("$purpose",purpose);
        cmd.Parameters.AddWithValue("$revision",revision);
        return cmd.ExecuteNonQuery() == 1;
    }

    public void Revoke(Guid school, Guid enrollment)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        using var command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = """
            DELETE FROM parent_auto_consent WHERE school=$school AND enrollment=$id;
            DELETE FROM parent_consent WHERE school=$school AND enrollment=$id;
            UPDATE parent_notice SET state='cancelled' WHERE school=$school AND enrollment=$id AND state='pending';
            """;
        command.Parameters.AddWithValue("$school", school.ToString("N"));
        command.Parameters.AddWithValue("$id", enrollment.ToString("N"));
        command.ExecuteNonQuery();
        tx.Commit();
    }

    // Revision must be deterministic: e.g. year/month for reminders, official closure revision for bulletins.
    public bool Queue(Guid school, Guid enrollment, string purpose, string revision, bool manual = false)
    {
        if (purpose is not ("arrears" or "bulletin") || revision.Length is < 1 or > 96 ||
            revision.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-' && c != ':' && c != '.'))
            throw new ArgumentException("Révision de notification invalide.");
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            INSERT OR IGNORE INTO parent_notice(key,school,enrollment,purpose,revision,consent,proof,state)
            SELECT $key,school,enrollment,$purpose,$revision,revision,proof,$state FROM parent_consent
            WHERE school=$school AND enrollment=$id;
            """;
        command.Parameters.AddWithValue("$key", Guid.NewGuid().ToString("N"));
        command.Parameters.AddWithValue("$state", manual ? "manual-prepared" : "pending");
        command.Parameters.AddWithValue("$school", school.ToString("N"));
        command.Parameters.AddWithValue("$id", enrollment.ToString("N"));
        command.Parameters.AddWithValue("$purpose", purpose);
        command.Parameters.AddWithValue("$revision", revision);
        return command.ExecuteNonQuery() == 1;
    }

    public void GrantAutomatic(Guid school, Guid enrollment, string purpose, string proof)
    {
        if (purpose is not ("arrears" or "bulletin")) throw new ArgumentException("Type de consentement invalide.");
        ValidateProof(proof);
        if (!HasConsent(school,enrollment,proof)) Grant(school,enrollment,proof);
        using var db=Open();
        using var cmd=db.CreateCommand();
        cmd.CommandText="INSERT INTO parent_auto_consent(school,enrollment,purpose,proof,granted) VALUES($school,$id,$purpose,$proof,$granted) ON CONFLICT(school,enrollment,purpose) DO UPDATE SET proof=excluded.proof,granted=excluded.granted";
        cmd.Parameters.AddWithValue("$school",school.ToString("N")); cmd.Parameters.AddWithValue("$id",enrollment.ToString("N"));
        cmd.Parameters.AddWithValue("$purpose",purpose); cmd.Parameters.AddWithValue("$proof",proof);cmd.Parameters.AddWithValue("$granted",DateTime.UtcNow.Ticks);
        cmd.ExecuteNonQuery();
    }

    public bool AllowsAutomatic(Guid school, Guid enrollment, string purpose, string proof, DateTime? eventAtUtc = null)
    {
        using var db=Open();
        using var cmd=db.CreateCommand();
        cmd.CommandText="SELECT count(*) FROM parent_auto_consent a JOIN parent_consent c ON a.school=c.school AND a.enrollment=c.enrollment AND a.proof=c.proof WHERE a.school=$school AND a.enrollment=$id AND a.purpose=$purpose AND a.proof=$proof AND a.granted<=$event";
        cmd.Parameters.AddWithValue("$school",school.ToString("N"));cmd.Parameters.AddWithValue("$id",enrollment.ToString("N"));
        cmd.Parameters.AddWithValue("$purpose",purpose);cmd.Parameters.AddWithValue("$proof",proof);cmd.Parameters.AddWithValue("$event",eventAtUtc?.Ticks ?? long.MaxValue);
        return Convert.ToInt64(cmd.ExecuteScalar())==1;
    }

    private ParentNotice? Claim(Guid school)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            UPDATE parent_notice SET state='review' WHERE key=(
              SELECT n.key FROM parent_notice n JOIN parent_consent c
              ON n.school=c.school AND n.enrollment=c.enrollment AND n.consent=c.revision AND n.proof=c.proof
              WHERE n.school=$school AND n.state='pending' ORDER BY n.rowid LIMIT 1
            ) AND state='pending' RETURNING key,school,enrollment,purpose,revision,consent,proof;
            """;
        cmd.Parameters.AddWithValue("$school", school.ToString("N"));
        using var r = cmd.ExecuteReader();
        return r.Read() ? new(r.GetString(0), Guid.ParseExact(r.GetString(1),"N"),
            Guid.ParseExact(r.GetString(2),"N"),r.GetString(3),r.GetString(4),r.GetString(5),r.GetString(6)) : null;
    }

    private bool ConsentCurrent(ParentNotice notice)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT count(*) FROM parent_consent WHERE school=$school AND enrollment=$id AND revision=$rev AND proof=$proof";
        cmd.Parameters.AddWithValue("$school", notice.SchoolId.ToString("N"));
        cmd.Parameters.AddWithValue("$id", notice.EnrollmentId.ToString("N"));
        cmd.Parameters.AddWithValue("$rev", notice.ConsentRevision);
        cmd.Parameters.AddWithValue("$proof", notice.ContactProof);
        return Convert.ToInt64(cmd.ExecuteScalar()) == 1;
    }

    private void State(ParentNotice notice, string state, string? providerId = null)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "UPDATE parent_notice SET state=$state,provider_id=$provider WHERE key=$key AND state='review'";
        cmd.Parameters.AddWithValue("$state", state);
        cmd.Parameters.AddWithValue("$provider", (object?)providerId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$key", notice.Key);
        cmd.ExecuteNonQuery();
    }

    /// <summary>Resolver doit vérifier à nouveau droits, année, inscription, parent, impayés ou clôture avant de rendre le PDF en mémoire.
    /// Review est posé AVANT le réseau: crash/timeout après une transmission inconnue ne déclenche jamais une seconde transmission.</summary>
    public async Task<bool> DispatchOneAsync(Guid school, Func<ParentNotice,CancellationToken,Task<ParentNoticeDelivery?>> resolve,
        IParentNoticeTransport transport, CancellationToken ct = default)
    {
        if (!transport.Enabled) return false;
        await dispatch.WaitAsync(ct);
        try
        {
            var notice = Claim(school);
            if (notice is null) return false;
            var delivery = await resolve(notice,ct);
            if (delivery is null || delivery.ContactProof != notice.ContactProof || !ConsentCurrent(notice) ||
                (notice.Purpose == "bulletin" && (delivery.Pdf is null || delivery.Pdf.Length == 0)))
            { State(notice,"cancelled"); return true; }
            // Accepted is not delivered. A signed provider webhook will be needed before reporting delivery.
            var id = await transport.SendAsync(notice,delivery,ct);
            if (string.IsNullOrWhiteSpace(id) || id.Length > 256) throw new InvalidOperationException("Réponse fournisseur indéterminée.");
            State(notice,"accepted",id);
            return true;
        }
        finally { dispatch.Release(); }
    }

    public string? Status(Guid school, Guid enrollment, string purpose, string revision)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT state FROM parent_notice WHERE school=$school AND enrollment=$id AND purpose=$purpose AND revision=$revision";
        cmd.Parameters.AddWithValue("$school",school.ToString("N"));
        cmd.Parameters.AddWithValue("$id",enrollment.ToString("N"));
        cmd.Parameters.AddWithValue("$purpose",purpose);
        cmd.Parameters.AddWithValue("$revision",revision);
        return cmd.ExecuteScalar() as string;
    }
}

/// <summary>Configuration séparée du rapport journalier. Le jeton doit être injecté depuis un secret sécurisé;
/// aucun démarrage ni envoi automatique tant que la configuration ne fait pas l'objet d'une validation explicite.</summary>
public sealed record ParentWhatsAppOptions(bool Enabled = false, bool CostsApproved = false, bool TemplatesApproved = false,
    string? PhoneNumberId = null, string? AccessToken = null, string? ApiVersion = null,
    string? ArrearsTemplate = null, string? BulletinTemplate = null, string Language = "fr")
{
    public override string ToString() => $"ParentWhatsAppOptions Enabled={Enabled}; CostsApproved={CostsApproved}";
}

public sealed class ParentWhatsAppCloudTransport(HttpClient http, ParentWhatsAppOptions options) : IParentNoticeTransport
{
    public bool Enabled => options.Enabled && options.CostsApproved && options.TemplatesApproved &&
        options.PhoneNumberId is { Length: > 0 } id && id.All(char.IsAsciiDigit) &&
        !string.IsNullOrWhiteSpace(options.AccessToken) &&
        options.ApiVersion is { } version && System.Text.RegularExpressions.Regex.IsMatch(version, @"^v[0-9]{1,3}\.[0-9]{1,2}$") &&
        !string.IsNullOrWhiteSpace(options.ArrearsTemplate) && !string.IsNullOrWhiteSpace(options.BulletinTemplate);
    private string Endpoint(string path) => $"https://graph.facebook.com/{options.ApiVersion}/{options.PhoneNumberId}/{path}";
    private async Task<JsonDocument> Post(string path, HttpContent body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint(path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer",options.AccessToken);
        request.Content = body;
        using var response = await http.SendAsync(request,ct);
        // Do not surface arbitrary response bodies: they may contain recipient details.
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException("Le fournisseur WhatsApp n'a pas accepté la demande.");
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
    }

    public async Task<string> SendAsync(ParentNotice notice, ParentNoticeDelivery delivery, CancellationToken ct)
    {
        if (!Enabled) throw new InvalidOperationException("Envoi WhatsApp Business non activé.");
        if (delivery.Digits.Length is < 10 or > 15 || delivery.Digits[0] == '0' || delivery.Digits.Any(c => !char.IsAsciiDigit(c)))
            throw new ArgumentException("Numéro parent invalide.");
        object[] components = [];
        if (notice.Purpose == "bulletin")
        {
            if (delivery.Pdf is not { Length: > 0 and <= 10485760 } pdf) throw new ArgumentException("PDF requis (10 Mo maximum).");
            using var media = new MultipartFormDataContent();
            media.Add(new StringContent("whatsapp"),"messaging_product");
            media.Add(new StringContent("application/pdf"),"type");
            var file = new ByteArrayContent(pdf);
            file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
            media.Add(file,"file","bulletin.pdf");
            using var uploaded = await Post("media",media,ct);
            var mediaId = uploaded.RootElement.GetProperty("id").GetString() ?? throw new InvalidOperationException("PDF non confirmé.");
            components = [new { type="header", parameters=new[] { new { type="document", document=new { id=mediaId,filename="bulletin.pdf" } } } }];
        }
        else if (notice.Purpose != "arrears") throw new ArgumentException("Type de message invalide.");
        var template = notice.Purpose == "bulletin" ? options.BulletinTemplate : options.ArrearsTemplate;
        using var json = await Post("messages",JsonContent.Create(new { messaging_product="whatsapp", to=delivery.Digits,type="template",
            template=new { name=template,language=new { code=options.Language },components } }), ct);
        return json.RootElement.GetProperty("messages")[0].GetProperty("id").GetString()
            ?? throw new InvalidOperationException("Transmission non confirmée.");
    }
}
