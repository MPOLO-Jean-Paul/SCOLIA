using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Scolia.Application.Abstractions;
using Scolia.Application.Dtos;
using Scolia.Application.Services;
using Scolia.Domain.Deliberation;
using Scolia.Domain.Common;
using Scolia.Infrastructure.Persistence;
using System.Globalization;

namespace Scolia.Infrastructure.Reports;

/// <summary>Arrêté par défaut. Aucun consentement manuel n'autorise le worker.
/// Le serveur réévalue les données scolaires et le consentement spécifique avant chaque transmission.</summary>
public sealed class ParentNotificationWorker(IServiceScopeFactory scopes, ParentWhatsAppCloudTransport transport,
    ILogger<ParentNotificationWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!transport.Enabled) return; // aucun accès à la base de parents ni réseau dans la configuration ordinaire
        using var timer=new PeriodicTimer(TimeSpan.FromMinutes(5));
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await ScanAndDispatchAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception ex) { logger.LogWarning("Notification parent interrompue : {Category}. Vérification requise avant tout nouvel envoi.",ex.GetType().Name); }
            if (!await timer.WaitForNextTickAsync(stoppingToken)) return;
        }
    }

    private async Task ScanAndDispatchAsync(CancellationToken ct)
    {
        using var scope=scopes.CreateScope();
        var db=scope.ServiceProvider.GetRequiredService<ScoliaDbContext>();
        var reports=scope.ServiceProvider.GetRequiredService<ReportService>();
        var deliberations=scope.ServiceProvider.GetRequiredService<DeliberationService>();
        var clock=scope.ServiceProvider.GetRequiredService<IClock>();
        var store=scope.ServiceProvider.GetRequiredService<ParentPreparationStore>();
        var school=await db.Schools.AsNoTracking().Select(s=>(Guid?)s.Id).SingleOrDefaultAsync(ct);
        if (school is not { } id) return;
        var currentYear=await db.AcademicYears.AsNoTracking().Where(y=>y.IsCurrent).Select(y=>(Guid?)y.Id).SingleOrDefaultAsync(ct);
        if (currentYear is not { } year) return;

        var debtors=await reports.DebtorsAsync(new DebtorQuery(null,2,null,null),ct);
        var reminderRevision=clock.Today.ToString("yyyy-MM",CultureInfo.InvariantCulture);
        foreach(var row in debtors.Where(r=>r.OverdueMonths>=2 && r.Overdue>0))
        {
            var digits=ParentPreparationService.Digits(row.ParentContact);
            if (digits is null) continue;
            var proof=store.Proof(id,row.EnrollmentId,digits);
            if (store.Outbox.AllowsAutomatic(id,row.EnrollmentId,"arrears",proof))
                store.Outbox.Queue(id,row.EnrollmentId,"arrears",reminderRevision);
        }

        var finals=await (from session in db.DeliberationSessions.AsNoTracking()
            join result in db.DeliberationResults.AsNoTracking() on session.Id equals result.SessionId
            join enrollment in db.Enrollments.AsNoTracking() on result.EnrollmentId equals enrollment.Id
            where session.AcademicYearId==year && session.Status==SessionStatus.Cloturee && session.ClosedAtUtc!=null
                && enrollment.AcademicYearId==year && enrollment.PromotionId==session.PromotionId
            select new {session.PromotionId,session.Period,session.ClosedAtUtc,Enrollment=result.EnrollmentId,
                Parent=enrollment.Student!.GuardianPhone,Parent2=enrollment.Student!.GuardianPhone2}).ToListAsync(ct);
        foreach(var row in finals)
        {
            var digits=ParentPreparationService.Digits(string.IsNullOrWhiteSpace(row.Parent)?row.Parent2:row.Parent);
            if (digits is null || row.ClosedAtUtc is not { } closed) continue;
            var proof=store.Proof(id,row.Enrollment,digits);
            if (store.Outbox.AllowsAutomatic(id,row.Enrollment,"bulletin",proof,closed))
                store.Outbox.Queue(id,row.Enrollment,"bulletin",ParentPreparationService.BulletinRevision(closed,row.Period.ToString()));
        }

        // Bounded drain; one malformed or uncertain provider response stops this scan, leaving review.
        for(int i=0;i<20;i++)
        {
            if (!await store.Outbox.DispatchOneAsync(id,Resolve,transport,ct)) break;
        }

        async Task<ParentNoticeDelivery?> Resolve(ParentNotice notice,CancellationToken cancellation)
        {
            var current=await db.AcademicYears.AsNoTracking().Where(y=>y.IsCurrent).Select(y=>(Guid?)y.Id).SingleOrDefaultAsync(cancellation);
            if (current!=year || notice.SchoolId!=id) return null;
            if (notice.Purpose=="arrears")
            {
                if (notice.Revision!=clock.Today.ToString("yyyy-MM",CultureInfo.InvariantCulture)) return null;
                var rows=await reports.DebtorsAsync(new DebtorQuery(null,2,null,null),cancellation);
                var row=rows.FirstOrDefault(r=>r.EnrollmentId==notice.EnrollmentId && r.OverdueMonths>=2 && r.Overdue>0);
                var digits=ParentPreparationService.Digits(row?.ParentContact);
                if (digits is null) return null;
                var proof=store.Proof(id,notice.EnrollmentId,digits);
                return store.Outbox.AllowsAutomatic(id,notice.EnrollmentId,"arrears",proof)?new(proof,digits,null):null;
            }
            var candidates=await (from session in db.DeliberationSessions.AsNoTracking()
                join result in db.DeliberationResults.AsNoTracking() on session.Id equals result.SessionId
                join enrollment in db.Enrollments.AsNoTracking() on result.EnrollmentId equals enrollment.Id
                where session.AcademicYearId==year && session.Status==SessionStatus.Cloturee && session.ClosedAtUtc!=null
                    && enrollment.Id==notice.EnrollmentId && enrollment.AcademicYearId==year && enrollment.PromotionId==session.PromotionId
                select new {session.PromotionId,session.Period,session.ClosedAtUtc,Parent=enrollment.Student!.GuardianPhone,Parent2=enrollment.Student.GuardianPhone2}).ToListAsync(cancellation);
            var found=candidates.SingleOrDefault(r=>r.ClosedAtUtc is { } c && ParentPreparationService.BulletinRevision(c,r.Period.ToString())==notice.Revision);
            if (found is null || found.ClosedAtUtc is not { } closed) return null;
            var phone=ParentPreparationService.Digits(string.IsNullOrWhiteSpace(found.Parent)?found.Parent2:found.Parent);
            if (phone is null) return null;
            var hash=store.Proof(id,notice.EnrollmentId,phone);
            if (!store.Outbox.AllowsAutomatic(id,notice.EnrollmentId,"bulletin",hash,closed)) return null;
            var pdf=await deliberations.ScheduledParentBulletinPdfAsync(found.PromotionId,found.Period.ToString(),notice.EnrollmentId,closed,cancellation);
            // No PDF on disk. Recheck the correct consent after the document has been generated.
            var fresh=await db.Enrollments.AsNoTracking().Where(e=>e.Id==notice.EnrollmentId && e.AcademicYearId==year && e.PromotionId==found.PromotionId)
                .Select(e=>new {Parent=e.Student!.GuardianPhone,Parent2=e.Student!.GuardianPhone2}).SingleOrDefaultAsync(cancellation);
            var freshDigits=ParentPreparationService.Digits(string.IsNullOrWhiteSpace(fresh?.Parent)?fresh?.Parent2:fresh?.Parent);
            if (freshDigits!=phone || !await db.DeliberationSessions.AsNoTracking().AnyAsync(s=>s.AcademicYearId==year && s.PromotionId==found.PromotionId && s.Period==found.Period && s.Status==SessionStatus.Cloturee && s.ClosedAtUtc==closed,cancellation) ||
                !store.Outbox.AllowsAutomatic(id,notice.EnrollmentId,"bulletin",hash)) return null;
            return new(hash,phone,pdf);
        }
    }
}
