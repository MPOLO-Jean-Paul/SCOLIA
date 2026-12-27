using System.Text.Json;
using Scolia.Bureau.Api;
using Scolia.Bureau.Infrastructure;
using Xunit;

namespace Scolia.Bureau.Tests;

public sealed class StudentAttendanceOfflineTests
{
    [Fact]
    public void New_day_from_cached_roster_has_no_inherited_status_and_stays_pending_until_real_receipt()
    {
        var folder=Path.Combine(Path.GetTempPath(),"scolia-presences",Guid.NewGuid().ToString("N"));
        try
        {
            var school=Guid.NewGuid(); var year=Guid.NewGuid(); var promotion=Guid.NewGuid();
            var path=$"api/enseignant/presences/{promotion:D}";
            var today=DateOnly.FromDateTime(DateTime.UtcNow.AddHours(2));
            var roster=new DailyAttendanceSheetDto(school,year,promotion,today.AddDays(-1),Guid.NewGuid(),3,"fingerprint",true,false,true,
                [new(Guid.NewGuid().ToString("D"),"Nom fictif","Absent",false)]);
            var store=new OfflineStore(new Uri("https://school.example.test/"),folder){User="prof"};
            var snapshot=JsonSerializer.Serialize(roster,Json.Options);
            store.SavePage(path,snapshot);
            var fresh=JsonSerializer.Deserialize<DailyAttendanceSheetDto>(OfflineReplica.Project(path,snapshot,store,true)!,Json.Options)!;
            Assert.Equal(today,fresh.Date);
            Assert.True(fresh.OfflineTemplate);
            Assert.Null(fresh.Rows[0].Status);
            Assert.False(fresh.Finalized);
            Assert.True(fresh.CanWrite);
            var input=new DailyAttendanceInputDto(Guid.NewGuid(),school,year,today,null,0,"fingerprint",true,
                [new(fresh.Rows[0].RowToken,"Present")]);
            store.Enqueue(new OutboxItem {User="prof",Method="PUT",Path=path,Key=Guid.NewGuid().ToString(),Body=JsonSerializer.Serialize(input,Json.Options)});
            var reopened=new OfflineStore(new Uri("https://school.example.test/"),folder){User="prof"};
            var pending=JsonSerializer.Deserialize<DailyAttendanceSheetDto>(OfflineReplica.Project(path,snapshot,reopened,true)!,Json.Options)!;
            Assert.True(pending.Pending); Assert.False(pending.Finalized); Assert.False(pending.CanWrite);
            Assert.Equal("Present",pending.Rows[0].Status);
            Assert.Single(reopened.Outbox());
            Assert.True(ScoliaClient.Queueable(HttpMethod.Put,path));
            Assert.False(ScoliaClient.Queueable(HttpMethod.Put,path+"/extra"));
            Assert.False(ScoliaClient.Queueable(HttpMethod.Post,path));
            var receipt=new DailyAttendanceReceiptDto(input.OperationId,Guid.NewGuid(),today,1,true);
            var confirmed=JsonSerializer.Deserialize<DailyAttendanceSheetDto>(OfflineReplica.ConfirmDailyAttendance(snapshot,input,receipt)!,Json.Options)!;
            Assert.True(confirmed.Finalized); Assert.False(confirmed.Pending); Assert.False(confirmed.CanWrite);
            Assert.Equal("Present",confirmed.Rows[0].Status);
            Assert.Null(OfflineReplica.ConfirmDailyAttendance(snapshot,input,receipt with{OperationId=Guid.NewGuid()}));
            reopened.User="autre";
            Assert.Empty(reopened.Outbox());
        }
        finally { if(Directory.Exists(folder)) Directory.Delete(folder,true); }
    }
}
