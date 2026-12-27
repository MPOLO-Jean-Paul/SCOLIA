using System.Security.Cryptography;
using System.Text.Json;
using Scolia.Domain.School;

namespace Scolia.Bureau.Infrastructure;

public enum BootstrapJournalStatus { Pending, Staged, Blocked }
public sealed record BootstrapJournalRow(SignedBootstrapOperation Packet, BootstrapJournalStatus Status);
internal sealed record BootstrapJournalState(int Version, long AuthorityGeneration, List<BootstrapJournalRow> Rows);

/// <summary>
/// Durable encrypted native journal, separate from business outbox and scoped by school/installation GUID.
/// Uses the existing OfflineDatabase + SecretStore (Android Keystore / Windows DPAPI; recipe Linux key).
/// This journal contains no credential verifier and does not open a central school/account.
/// </summary>
public sealed class CentralBootstrapJournal
{
    private const string StateKey = "bootstrap:v1:state";
    private const string PrivateKey = "bootstrap:v1:p256";
    private const int MaximumRows = 1000;
    private readonly OfflineDatabase db;
    private readonly Guid school;
    private readonly Guid installation;
    private readonly long generation;
    private readonly TimeProvider clock;
    private readonly JsonSerializerOptions json = new(JsonSerializerDefaults.Web);

    public CentralBootstrapJournal(string root, Guid schoolId, Guid installationId, long authorityGeneration, TimeProvider? clock = null)
    {
        if (!Path.IsPathFullyQualified(root) || schoolId == Guid.Empty || installationId == Guid.Empty || authorityGeneration <= 0)
            throw new ArgumentException("Journal : racine privée, école, installation et génération requises.");
        school = schoolId; installation = installationId; generation = authorityGeneration; this.clock = clock ?? TimeProvider.System;
        var directory = Path.Combine(root, "central-bootstrap", school.ToString("N"), installation.ToString("N"));
        if (OperatingSystem.IsLinux() && !OperatingSystem.IsAndroid())
            Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        else Directory.CreateDirectory(directory);
        db = new OfflineDatabase(directory);
        db.Update([StateKey, PrivateKey], values =>
        {
            if (!string.IsNullOrEmpty(values[StateKey]))
            {
                _ = ReadState(values[StateKey]);
                if (string.IsNullOrEmpty(values[PrivateKey])) throw new CryptographicException("Clé de bootstrap locale absente.");
                return;
            }
            if (!string.IsNullOrEmpty(values[PrivateKey])) throw new InvalidDataException("Journal et clé désynchronisés.");
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var bytes = key.ExportPkcs8PrivateKey();
            try { values[PrivateKey] = Convert.ToBase64String(bytes); }
            finally { CryptographicOperations.ZeroMemory(bytes); }
            values[StateKey] = JsonSerializer.Serialize(new BootstrapJournalState(1, generation, []), json);
        });
    }

    /// <summary>Public key for a later independently authenticated owner approval; never returns the private key.</summary>
    public byte[] PublicKey()
    {
        using var key = OpenKey(db.Read(PrivateKey));
        return key.ExportSubjectPublicKeyInfo();
    }

    public SignedBootstrapOperation RecordSchoolCreated(Guid operationId, BootstrapSchoolProfile profile) =>
        Enqueue(operationId, BootstrapOperationKind.SchoolCreated, profile, null);
    public SignedBootstrapOperation RecordConfiguration(Guid operationId, BootstrapSchoolProfile profile) =>
        Enqueue(operationId, BootstrapOperationKind.ConfigurationChanged, profile, null);
    public SignedBootstrapOperation RecordAccountCreated(Guid operationId, BootstrapAccount account) =>
        Enqueue(operationId, BootstrapOperationKind.AccountCreated, null, account);

    public SignedBootstrapOperation RecordAccountChanged(Guid operationId, BootstrapAccount account) =>
        Enqueue(operationId, BootstrapOperationKind.AccountChanged, null, account);

    private SignedBootstrapOperation Enqueue(Guid operationId, BootstrapOperationKind kind, BootstrapSchoolProfile? profile, BootstrapAccount? account)
    {
        if (operationId == Guid.Empty) throw new ArgumentException("Identifiant d'opération stable obligatoire.", nameof(operationId));
        SignedBootstrapOperation? result = null;
        db.Update([StateKey, PrivateKey], values =>
        {
            var state = ReadState(values[StateKey]);
            var old = state.Rows.SingleOrDefault(r => r.Packet.Operation.OperationId == operationId);
            if (old is not null)
            {
                var same = old.Packet.Operation with { Kind = kind, Profile = profile, Account = account };
                if (CentralBootstrapProtocol.Digest(same) != CentralBootstrapProtocol.Digest(old.Packet.Operation))
                    throw new InvalidOperationException("Identifiant local réutilisé pour une opération différente.");
                result = old.Packet;
                return;
            }
            if (state.Rows.Count >= MaximumRows) throw new InvalidOperationException("Journal plein, rapprocher avant d'ajouter.");
            var operation = new BootstrapOperation(school, installation, generation, operationId, state.Rows.Count + 1L,
                clock.GetUtcNow(), kind, profile, account);
            using var key = OpenKey(values[PrivateKey]);
            result = CentralBootstrapProtocol.Sign(operation, key);
            state.Rows.Add(new BootstrapJournalRow(result, BootstrapJournalStatus.Pending));
            values[StateKey] = JsonSerializer.Serialize(state, json);
        });
        return result!;
    }

    public SignedBootstrapOperation? Next()
    {
        var first = ReadState(db.Read(StateKey)).Rows.FirstOrDefault(r => r.Status != BootstrapJournalStatus.Staged);
        return first?.Status == BootstrapJournalStatus.Pending ? first.Packet : null;
    }

    public IReadOnlyList<BootstrapJournalRow> Rows() => ReadState(db.Read(StateKey)).Rows.AsReadOnly();

    public void ApplyAck(BootstrapAcknowledgment ack)
    {
        db.Update([StateKey], values =>
        {
            var state = ReadState(values[StateKey]);
            var index = state.Rows.FindIndex(r => r.Status != BootstrapJournalStatus.Staged);
            if (index < 0) throw new InvalidOperationException("Aucune opération en attente.");
            var row = state.Rows[index];
            var op = row.Packet.Operation;
            if (row.Status != BootstrapJournalStatus.Pending || ack.SchoolId != school || ack.InstallationId != installation ||
                ack.AuthorityGeneration != generation || ack.OperationId != op.OperationId || ack.Sequence != op.Sequence ||
                ack.Digest != CentralBootstrapProtocol.Digest(op))
                throw new InvalidOperationException("Accusé non lié à l'opération locale; aucune avancée.");
            if (ack.Result == BootstrapResultKind.Unavailable) return;
            state.Rows[index] = row with
            {
                Status = ack.Result is BootstrapResultKind.Staged or BootstrapResultKind.Duplicate
                    ? BootstrapJournalStatus.Staged : BootstrapJournalStatus.Blocked
            };
            values[StateKey] = JsonSerializer.Serialize(state, json);
        });
    }

    private BootstrapJournalState ReadState(string? value)
    {
        var state = string.IsNullOrEmpty(value) ? null : JsonSerializer.Deserialize<BootstrapJournalState>(value, json);
        if (state is null || state.Version != 1 || state.AuthorityGeneration != generation ||
            state.Rows is null || state.Rows.Count > MaximumRows || state.Rows.Select(r => r.Packet.Operation.OperationId).Distinct().Count() != state.Rows.Count)
            throw new InvalidDataException("Journal de bootstrap incohérent ou génération changée. Rapprochement requis.");
        for (var i = 0; i < state.Rows.Count; i++)
        {
            var op = state.Rows[i].Packet.Operation;
            if (op.SchoolId != school || op.InstallationId != installation || op.AuthorityGeneration != generation ||
                op.Sequence != i + 1L || !Enum.IsDefined(state.Rows[i].Status))
                throw new InvalidDataException("Mélange d'autorité ou de séquence dans le journal.");
        }
        return state;
    }

    private static ECDsa OpenKey(string? value)
    {
        if (string.IsNullOrEmpty(value)) throw new CryptographicException("Clé bootstrap absente.");
        var bytes = Convert.FromBase64String(value);
        var key = ECDsa.Create();
        try
        {
            key.ImportPkcs8PrivateKey(bytes, out var read);
            if (read != bytes.Length || key.KeySize != 256) throw new CryptographicException("Clé bootstrap invalide.");
            return key;
        }
        catch { key.Dispose(); throw; }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
}
