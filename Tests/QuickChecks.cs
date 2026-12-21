using System.Diagnostics;
using Newtonsoft.Json.Linq;
using ProbablyCoop;
using ProbablyCoop.Core;

// Daily uses in-memory transport. The sync group adds loopback checks.
// No Unity process or live profile is involved.
internal static class QuickChecks
{
    internal static void Run(string group)
    {
        switch(group)
        {
            case "stock":
                CaptureChangeTests.Run();
                NativeRootProjectionTests.Run();
                NativeSnapshotIndexTests.Run();
                NativeDeferredFieldsTests.Run();
                MoveProofCacheTests.Run();
                ContentsProofCacheTests.Run();
                SortProofCacheTests.Run();
                break;
            case "shop":
                ActivityScopeTests.Run();
                ModExtensionTests.Run();
                OpeningAndTravelTests.Run();
                DaySettlementTests.Run();
                HeldInteractionTests.Run();
                PickupLeaseTests.Run();
                RunClockTests.Run();
                break;
            case "sync":
                RoomAdmissionTests.Run();
                Replication();
                break;
            case "daily":
                // Keep the large snapshot and encoding benchmarks in stock/full.
                CaptureChangeTests.Run();
                NativeRootProjectionTests.Run();
                MoveProofCacheTests.Run();
                ContentsProofCacheTests.Run();
                SortProofCacheTests.Run();
                Run("shop"); Replication();
                break;
            default: throw new ArgumentException("Expected stock, shop, sync or daily.");
        }
        Console.WriteLine($"PASS offline group {group} wire={Wire.Version}");
    }

    private static void Replication()
    {
        NativeJoinSnapshotTests.Run();
        NativeCommandEnvelopeTests.Run();
        PendingActionsTransportTests.Run();
        ReplicaLinkTests.Run();
    }

    // Exercise both production replication state machines in this process. Only
    // the local revision number changes. A missing chunk cannot expose a partial
    // world and a duplicate cannot cause a second application.
    private static void Transfer(byte[] full, byte[] body)
    {
        var forward=new List<Packet>();
        var back=new List<Packet>();
        var host=new ReplicaLink(true,(k,s,r,v,p)=>{forward.Add(new Packet(k,serial:s,revision:r,value:v,payload:p));return true;});
        var guest=new ReplicaLink(false,(k,s,r,v,p)=>{back.Add(new Packet(k,serial:s,revision:r,value:v,payload:p));return true;});
        double now=0;
        void Deliver(byte[] expected)
        {
            bool dropped=false;
            int chunks=0;
            ulong revision=guest.Revision;
            for(int tick=0;tick<500 && guest.Revision==revision;tick++)
            {
                now+=.025;
                host.Tick(now,true);
                for(int i=forward.Count-1;i>=0;i--)
                {
                    var packet=forward[i];
                    if(packet.Kind==Kind.NativeChunk && ++chunks==2) { dropped=true;continue; }
                    guest.Receive(packet);
                    if(tick==0) guest.Receive(packet);
                }
                forward.Clear();
                if(tick==0 && dropped && guest.Revision!=revision)
                    throw new InvalidDataException("Partial packet exposed");
                guest.Tick(now,true);
                foreach(var ack in back) host.Receive(ack);
                back.Clear();
            }
            if(!dropped || guest.Revision==revision || !guest.State.AsSpan().SequenceEqual(expected))
                throw new InvalidDataException("Stock packet repair failed");
        }
        ulong rev=host.PublishCheckpoint(full);
        Deliver(full);
        var next=NativeRecordFrame.Delta(body,rev);
        host.Publish(next);
        Deliver(next);
        if(!guest.FullState.AsSpan().SequenceEqual(full))
            throw new InvalidDataException("Unexpected baseline after delta");
    }

    internal static void Replay(string directory)
    {
        var watch=Stopwatch.StartNew();
        ReplayPhase(directory,"idle");
        // No live state crosses the two independent captures. Release the large
        // morning graph before loading the buyer graph in this offline tool.
        GC.Collect(GC.MaxGeneration,GCCollectionMode.Forced,blocking:true);
        ReplayPhase(directory,"open");
        using var process=Process.GetCurrentProcess();
        Console.WriteLine($"PASS offline replay wire={Wire.Version} ms={watch.ElapsedMilliseconds} peak_rss_mib={process.PeakWorkingSet64/1048576.0:F1}");
    }

    private static void ReplayPhase(string directory,string phase)
    {
        string file=Path.Combine(directory,phase);
        byte[] Packet(string suffix)
        {
            var path=file+suffix;
            if(new FileInfo(path).Length is <=0 or >ReplicaLink.MaxBytes)
                throw new InvalidDataException("Invalid packet length");
            return File.ReadAllBytes(path);
        }
        var full=Packet(".full");
        var delta=Packet(".delta");
        var revision=ulong.Parse(File.ReadAllText(file+".rev"));
        if(!NativeRecordFrame.IsFull(full) || revision==0 || !NativeRecordFrame.HasBase(delta,revision))
            throw new InvalidDataException("Checkpoint mismatch");
        bool rejected=false;
        try { NativeRecordFrame.Body(delta,revision==1 ? 2UL : 1UL); }
        catch(InvalidDataException) { rejected=true; }
        if(!rejected) throw new InvalidDataException("Accepted a stale checkpoint");
        var basisWorld=NativeSnapshotCodec.Unpack(full);
        var basis=NativeSnapshotIndex.Build(basisWorld,null,separateRecords:true);
        var body=NativeRecordFrame.Body(delta,revision);
        Transfer(full,body);
        var sparse=NativeSnapshotCodec.Unpack(body);
        var expected=new Dictionary<uint,JObject>();
        foreach(JObject root in sparse["roots"])
        foreach(JObject row in root["items"])
            if(row["data"] is JValue)
            {
                var key=(uint)row["data"];
                expected.Add(key,basis.Nodes[key]);
            }
        if(expected.Count==0) throw new InvalidDataException("Replay requires inherited rows");
        if((int)sparse["day"]!=96 || (bool)sparse["clientArrived"]!=(phase=="open"))
            throw new InvalidDataException("Unexpected store phase or date");
        int queries=(sparse["client"] as JObject)?["itemQueries"]?["items"]?.Count() ?? 0;
        if(phase=="open" && queries==0) throw new InvalidDataException("Missing buyer queries");
        var index=NativeSnapshotIndex.Build(sparse,basis,separateRecords:true,basis:basis);
        var roots=NativeRootProjection.Read((JArray)sparse["roots"],index);
        var items=index.Nodes.Values.Count(n=>n["modifiedShape"]!=null);
        var bay=index.Nodes.Values.FirstOrDefault(n=>
            n["fields"] is JObject f && f.Properties().Any(p=>p.Value.Type==JTokenType.String &&
                (string)p.Value=="machine_bay_ext"));
        if(roots.Roots.Length==0 || (phase=="open" && queries!=items) ||
           items<200 || bay==null || !bay.Descendants().OfType<JObject>().Any(n=>n["modifiedShape"]!=null) ||
           expected.Any(entry=>!index.Nodes.TryGetValue(entry.Key,out var actual) ||
               !ReferenceEquals(actual,entry.Value)))
            throw new InvalidDataException($"Inconsistent replay items={items} bay={bay!=null}");
        Console.WriteLine($"PASS day96 {phase} roots={roots.Roots.Length} items={items} nodes={index.Nodes.Count} inherited={expected.Count} queries={queries}");
    }
}
