using Microsoft.Data.Sqlite;
using Scolia.Infrastructure.Reports;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using System.Net;
using System.Net.Http.Headers;

namespace Scolia.Tests;

public sealed class ParentNotificationOutboxTests
{
    [Fact]
    public async Task Consent_dedup_revalidation_and_unknown_delivery_remain_safe_across_restart()
    {
        using var connection = new SqliteConnection("Data Source=parent-notification-fixture;Mode=Memory;Cache=Shared");
        connection.Open();
        using var q = new ParentNotificationOutbox(connection.ConnectionString);
        using var restarted = new ParentNotificationOutbox(connection.ConnectionString);
        var school = Guid.NewGuid();
        var pupil = Guid.NewGuid();
        var proof = ParentNotificationOutbox.ContactProof(new byte[32],school,pupil,"243810000001");
        var transport = new FixtureTransport();
        Task<ParentNoticeDelivery?> Resolve(ParentNotice n, CancellationToken ct)
            => Task.FromResult<ParentNoticeDelivery?>(new(proof,"243810000001",[1,2,3]));
        Assert.False(q.Queue(school,pupil,"arrears","2026-12"));
        q.Grant(school,pupil,proof);
        Assert.True(q.Queue(school,pupil,"arrears","2026-12"));
        Assert.False(q.Queue(school,pupil,"arrears","2026-12"));
        Assert.False(await q.DispatchOneAsync(school,Resolve,transport));
        transport.Active = true;
        Assert.True(await restarted.DispatchOneAsync(school,Resolve,transport));
        Assert.Equal("accepted",q.Status(school,pupil,"arrears","2026-12"));
        Assert.Equal(1,transport.Sends);
        Assert.False(await q.DispatchOneAsync(school,Resolve,transport));
        Assert.True(q.Queue(school,pupil,"bulletin","S1:2026-12-25"));
        Assert.True(await q.DispatchOneAsync(school,(_,_) => Task.FromResult<ParentNoticeDelivery?>(null),transport));
        Assert.Equal("cancelled",q.Status(school,pupil,"bulletin","S1:2026-12-25"));
        Assert.True(q.Queue(school,pupil,"bulletin","S1:2026-12-26"));
        transport.Fail = true;
        await Assert.ThrowsAsync<IOException>(()=>q.DispatchOneAsync(school,Resolve,transport));
        Assert.Equal("review",q.Status(school,pupil,"bulletin","S1:2026-12-26"));
        Assert.False(await new ParentNotificationOutbox(connection.ConnectionString).DispatchOneAsync(school,Resolve,transport));
        Assert.True(q.Queue(school,pupil,"arrears","2027-01"));
        q.Revoke(school,pupil);
        Assert.False(await q.DispatchOneAsync(school,Resolve,transport));
        Assert.Equal(2,transport.Sends);
        Assert.Equal("cancelled",q.Status(school,pupil,"arrears","2027-01"));
    }

    [Fact]
    public async Task Manual_preparations_are_persisted_and_not_dispatched()
    {
        using var memory = new SqliteConnection("Data Source=parent-manual-fixture;Mode=Memory;Cache=Shared");
        memory.Open();
        using var queue = new ParentNotificationOutbox(memory.ConnectionString);
        var school = Guid.NewGuid();
        var enrollment = Guid.NewGuid();
        var proof = ParentNotificationOutbox.ContactProof(new byte[32],school,enrollment,"243810000002");
        queue.Grant(school,enrollment,proof);
        Assert.True(queue.HasConsent(school,enrollment,proof));
        Assert.True(queue.Queue(school,enrollment,"arrears","2026-12",manual:true));
        Assert.False(queue.AllowsAutomatic(school,enrollment,"arrears",proof));
        queue.GrantAutomatic(school,enrollment,"arrears",proof);
        Assert.True(queue.AllowsAutomatic(school,enrollment,"arrears",proof));
        Assert.False(queue.AllowsAutomatic(school,enrollment,"bulletin",proof));
        queue.GrantAutomatic(school,enrollment,"bulletin",proof);
        Assert.False(queue.AllowsAutomatic(school,enrollment,"bulletin",proof,DateTime.UtcNow.AddDays(-1)));
        Assert.True(queue.AllowsAutomatic(school,enrollment,"bulletin",proof,DateTime.UtcNow.AddDays(1)));
        using var restart = new ParentNotificationOutbox(memory.ConnectionString);
        Assert.Equal("manual-prepared",restart.Status(school,enrollment,"arrears","2026-12"));
        Assert.False(restart.Queue(school,enrollment,"arrears","2026-12"));
        Assert.False(await restart.DispatchOneAsync(school,(_,_)=>throw new InvalidOperationException("Sans résolution"),new FixtureTransport {Active=true}));
        restart.Revoke(school,enrollment);
        Assert.False(restart.HasConsent(school,enrollment,proof));
        Assert.False(restart.AllowsAutomatic(school,enrollment,"arrears",proof));
        Assert.False(restart.Queue(school,enrollment,"arrears","2027-01"));
    }

    [Fact]
    public async Task Official_transport_is_disabled_by_default_and_does_not_call_network()
    {
        using var http = new HttpClient(new NoNetworkHandler());
        var transport = new ParentWhatsAppCloudTransport(http,new());
        Assert.False(transport.Enabled);
        await Assert.ThrowsAsync<InvalidOperationException>(() => transport.SendAsync(
            new("fixture",Guid.NewGuid(),Guid.NewGuid(),"arrears","2026-12","fixture","fixture"),
            new("fixture","243810000001",null),CancellationToken.None));
    }

    [Fact]
    public async Task Disabled_worker_never_opens_a_school_scope()
    {
        using var http=new HttpClient(new NoNetworkHandler());
        var transport=new ParentWhatsAppCloudTransport(http,new());
        using var worker=new ParentNotificationWorker(new NoScopeFactory(),transport,NullLogger<ParentNotificationWorker>.Instance);
        await worker.StartAsync(CancellationToken.None);
        await worker.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Official_fixture_uses_document_media_and_template_instead_of_unofficial_account()
    {
        using var handler=new FixtureHandler();
        using var http=new HttpClient(handler);
        var transport=new ParentWhatsAppCloudTransport(http,new(Enabled:true,CostsApproved:true,TemplatesApproved:true,PhoneNumberId:"100000000000",
            AccessToken:"fixture-token-not-real",ApiVersion:"v24.0",ArrearsTemplate:"reminder_fixture",BulletinTemplate:"bulletin_fixture"));
        Assert.True(transport.Enabled);
        var notice=new ParentNotice("fixture",Guid.NewGuid(),Guid.NewGuid(),"bulletin","fixture","fixture","fixture");
        var result=await transport.SendAsync(notice,new("fixture","243810000003",[1,2,3]),CancellationToken.None);
        Assert.Equal("fixture-accepted",result);
        Assert.Equal(["/v24.0/100000000000/media","/v24.0/100000000000/messages"],handler.Paths);
        Assert.Contains("bulletin_fixture",handler.LastBody,StringComparison.Ordinal);
        Assert.Contains("fixture-media",handler.LastBody,StringComparison.Ordinal);
    }

    private sealed class NoScopeFactory : IServiceScopeFactory
    {
        public IServiceScope CreateScope()=>throw new InvalidOperationException("Le worker désactivé ne doit ouvrir aucun dossier.");
    }

    private sealed class FixtureHandler : HttpMessageHandler
    {
        public List<string> Paths {get;}=[];
        public string LastBody {get;private set;}=string.Empty;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            Assert.Equal("graph.facebook.com",request.RequestUri?.Host);
            Assert.Equal(new AuthenticationHeaderValue("Bearer","fixture-token-not-real"),request.Headers.Authorization);
            Paths.Add(request.RequestUri!.AbsolutePath);
            if (Paths.Count==1)
                return new(HttpStatusCode.OK){Content=new StringContent("{\"id\":\"fixture-media\"}")};
            LastBody=await request.Content!.ReadAsStringAsync(ct);
            return new(HttpStatusCode.OK){Content=new StringContent("{\"messages\":[{\"id\":\"fixture-accepted\"}]}")};
        }
    }

    private sealed class FixtureTransport : IParentNoticeTransport
    {
        public bool Active { get; set; }
        public bool Fail { get; set; }
        public bool Enabled => Active;
        public int Sends { get; private set; }
        public Task<string> SendAsync(ParentNotice notice,ParentNoticeDelivery delivery,CancellationToken ct)
        {
            Sends++;
            if (Fail) throw new IOException("synthetic timeout");
            return Task.FromResult("fixture-accepted");
        }
    }

    private sealed class NoNetworkHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellationToken)
            => throw new InvalidOperationException("Aucune requête réelle.");
    }
}
