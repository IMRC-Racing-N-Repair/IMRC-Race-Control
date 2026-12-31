using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using IMRCRaceControl.Core;
using IMRCRaceControl.Models;
using IMRCRaceControl.Services;

internal static class LanDatabaseChecks
{
    public static async Task<int> RunAsync()
    {
        int count=0;
        void Check(bool condition,string name)
        { if(!condition) throw new Exception("LAN: "+name); count++; }
        var root=Path.Combine(Path.GetTempPath(),"imrc-lan-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(45));
            var token=deadline.Token;
            var hostId=Guid.NewGuid().ToString("N");
            var client1=Guid.NewGuid().ToString("N");
            var client2=Guid.NewGuid().ToString("N");
            var track1=Guid.NewGuid().ToString("N");
            var track2=Guid.NewGuid().ToString("N");
            var key=LanDatabaseHost.CreatePairingKey();
            var store=new LanDatabaseStore(Path.Combine(root,"host.db"),hostId);
            await using var host=new LanDatabaseHost(store,key,0);
            int udpPort;
            using(var temporary=new UdpClient(0)) udpPort=((IPEndPoint)temporary.Client.LocalEndPoint!).Port;
            await using var discovery=new LanHostDiscovery(hostId,"LAN test host",host.Port,udpPort);
            var found=await LanHostDiscovery.FindAsync(TimeSpan.FromMilliseconds(700),token,IPAddress.Loopback,udpPort);
            Check(found.Count==1 && found[0].HostId==hostId && found[0].Port==host.Port,"UDP discovery returns correct host identity and TCP port");
            Check(!LanHostDiscovery.IsPrivateIPv4(IPAddress.Parse("8.8.8.8")) && LanHostDiscovery.IsPrivateIPv4(IPAddress.Parse("192.168.1.5")),"Public IP excluded");
            async Task<LanReply> Send(string node,string track,long cursor,params LanChange[] changes) =>
                await LanDatabaseHost.ExchangeAsync(IPAddress.Loopback,host.Port,key,new(hostId,node,track,cursor,changes),token);
            var tracks=new[]{new TrackProfile{Id=track1,Name="Oval"},new TrackProfile{Id=track2,Name="Off-road"}};
            var seeded=await Send(hostId,"",0,tracks.Select(t=>new LanChange("Tracks",t.Id,JsonSerializer.Serialize(t),0)).ToArray());
            Check(seeded.Error is null && seeded.Accepted.Length==2,"Host creates two physical tracks");
            var t1=await Send(client1,track1,0);
            var t2=await Send(client2,track2,0);
            Check(t1.Changes.Length==2 && t2.Changes.Length==2,"Both clients receive shared track catalog");
            var same=await Send(Guid.NewGuid().ToString("N"),track1,0);
            Check(same.Error?.StartsWith("E-03")==true,"Second controller of occupied track rejected");
            // Two independent race engines and two independent authenticated
            // socket connections execute concurrently on a single CI computer.
            async Task<(LanReply Reply, string Id)> RunRace(string node,TrackProfile t,long cursor,int laps)
            {
                var race=new RaceEngine();
                var start=DateTimeOffset.UtcNow;
                race.Start([new RacerEntry{CarNumber=1,DriverName=t.Name,Enabled=true}],TimeSpan.FromSeconds(30),laps,RaceFormat.Laps,TimeSpan.Zero,SessionType.Race,StartStyle.Tone,start);
                race.RegisterPassing(1,"LAN test",start.AddSeconds(1));
                for(int i=1;i<=laps;i++) race.RegisterPassing(1,"LAN test",start.AddSeconds(1+i*3));
                if(race.State!=RaceState.Complete || race.Laps.Count!=laps) throw new Exception("Independent race failed to score.");
                var ev=new RaceDayEventDefinition { Name=t.Name+" race", Track=t, Status=EventStatus.Completed };
                var body=JsonSerializer.Serialize(ev);
                var reply=await Send(node,t.Id,cursor,new LanChange("Events",ev.Id,body,0));
                return (reply,ev.Id);
            }
            var concurrent=await Task.WhenAll(Task.Run(()=>RunRace(client1,tracks[0],t1.Cursor,3)),Task.Run(()=>RunRace(client2,tracks[1],t2.Cursor,5)));
            Check(concurrent.All(x=>x.Reply.Error is null && x.Reply.Accepted.Length==1),"Concurrent race saves both accepted");
            var history=await Send(hostId,"",0);
            Check(concurrent.All(x=>history.Changes.Any(c=>c.Kind=="Events"&&c.Id==x.Id)),"Both track event records present on host");
            var first=history.Changes.Single(c=>c.Id==concurrent[0].Id);
            var unchanged=await Send(client1,track1,history.Cursor,first with {Revision=0});
            Check(unchanged.Error is null && unchanged.Changes.Length==0,"Identical re-send is idempotent");
            var conflict=await Send(client1,track1,history.Cursor,first with {Revision=0,Json=first.Json!.Replace("Oval race","Changed race")});
            Check(conflict.Error?.StartsWith("E-04")==true,"Stale conflicting revision refused");
            var noChanges=await Send(client2,track2,history.Cursor);
            Check(noChanges.Changes.Length==0 && noChanges.Accepted.Length==0,"Unchanged heartbeat has no records");
            bool badKey=false;
            try { await LanDatabaseHost.ExchangeAsync(IPAddress.Loopback,host.Port,LanDatabaseHost.CreatePairingKey(),new(hostId,client2,track2,0,[]),token); }
            catch(Exception ex) when(ex is IOException or SocketException or System.Security.Cryptography.CryptographicException) { badKey=true; }
            Check(badKey,"Wrong pairing key rejected");
            // Local database dirty-key capture is tied to real durable SQLite saves.
            var db=new RaceControlDatabaseService(Path.Combine(root,"peer.db"),Path.Combine(root,"backups"));
            var driver=new DriverProfile { FirstName="LAN",LastName="Driver" };
            var state=new AppSettings { Drivers=[driver],ConfiguredTracks=[tracks[0]] };
            await db.SaveApplicationStateAsync(state);
            var local=new LanLocalReplica(db.DatabasePath,hostId,true); local.Initialize();
            var initial=local.PendingChanges();
            Check(initial.Any(x=>x.Change.Kind=="Drivers" && x.Change.Id==driver.Id),"Initial driver snapshot captured");
            var upload=await Send(hostId,"",history.Cursor,initial.Select(x=>x.Change).ToArray());
            Check(upload.Error is null,"Initial database rows upload");
            local.Acknowledge(initial,upload.Accepted);
            Check(local.PendingChanges().Length==0,"Acknowledged rows not uploaded repeatedly");
            driver.FirstName="Updated";
            await db.SaveApplicationStateAsync(state);
            var later=local.PendingChanges();
            Check(later.Length==1 && later[0].Change.Id==driver.Id && later[0].Change.Revision>0,"A committed driver edit creates one revisioned change");
            // No network acknowledgement: the dirty record survives a replica restart.
            var restarted=new LanLocalReplica(db.DatabasePath,hostId,true); restarted.Initialize();
            Check(restarted.PendingChanges().Length==1,"Unsynchronized edit survives restart");
            var retry=await Send(hostId,"",upload.Cursor,later.Select(x=>x.Change).ToArray());
            Check(retry.Error is null,"Offline change retries successfully");
            restarted.Acknowledge(later,retry.Accepted);
            Check(restarted.PendingChanges().Length==0,"Retry clears durable dirty row");
            return count;
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); try{Directory.Delete(root,true);}catch{} }
    }
}
