using Scolia.Bureau.Api;
using Scolia.Bureau.ViewModels;
using Xunit;

namespace Scolia.Bureau.Tests;

public sealed class DashboardAuxiliaryTests
{
    private static readonly DateTime Now = new(2026, 12, 23, 12, 0, 0, DateTimeKind.Utc);
    private static List<BackupDto> CurrentCopy() => [new("fixture", Now.AddHours(-1), 1024)];

    [Fact]
    public async Task Both_independent_backup_reads_start_before_either_finishes()
    {
        var backups = new TaskCompletionSource<List<BackupDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var schedule = new TaskCompletionSource<BackupScheduleDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        var result = DashboardPage.BackupStatusLineAsync(
            () => { calls++; return backups.Task; },
            () => { calls++; return schedule.Task; }, Now);
        Assert.Equal(2, calls);
        Assert.False(result.IsCompleted);
        backups.SetResult(CurrentCopy());
        schedule.SetResult(new BackupScheduleDto());
        Assert.Equal(string.Empty, await result);
    }

    [Fact]
    public async Task Offline_is_not_reported_as_no_backup_or_healthy()
    {
        var result = await DashboardPage.BackupStatusLineAsync(
            () => Task.FromException<List<BackupDto>>(new OfflineException("fixture offline")),
            () => Task.FromResult(new BackupScheduleDto()), Now);
        Assert.Contains("non vérifiable", result);
        Assert.DoesNotContain("Aucune sauvegarde", result);
    }

    [Fact]
    public async Task Verified_empty_backup_list_warns()
    {
        var result = await DashboardPage.BackupStatusLineAsync(
            () => Task.FromResult(new List<BackupDto>()),
            () => Task.FromResult(new BackupScheduleDto()), Now);
        Assert.Contains("Aucune sauvegarde", result);
    }

    [Fact]
    public async Task Disabled_schedule_warns_even_with_recent_copy()
    {
        var result = await DashboardPage.BackupStatusLineAsync(
            () => Task.FromResult(CurrentCopy()),
            () => Task.FromResult(new BackupScheduleDto(Enabled: false)), Now);
        Assert.Contains("désactivée", result);
    }

    [Fact]
    public async Task Missing_backup_key_is_not_reported_as_protected()
    {
        var result = await DashboardPage.BackupStatusLineAsync(
            () => Task.FromResult(new List<BackupDto> { new("fixture", Now, 1024, false) }),
            () => Task.FromResult(new BackupScheduleDto()), Now);
        Assert.Contains("Clé des sauvegardes indisponible", result);
    }

    [Fact]
    public async Task Older_server_does_not_confirm_schedule()
    {
        var result = await DashboardPage.BackupStatusLineAsync(
            () => Task.FromResult(CurrentCopy()),
            () => Task.FromResult(new BackupScheduleDto { Supported = false }), Now);
        Assert.Contains("fréquence non vérifiable", result);
    }
}
