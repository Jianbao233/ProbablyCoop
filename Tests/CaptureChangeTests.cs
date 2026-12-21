using Newtonsoft.Json.Linq;
using ProbablyCoop;
using ProbablyCoop.Core;

internal static class CaptureChangeTests
{
    private static readonly System.Reflection.FieldInfo[] FactFields=typeof(Facts).GetFields();
    private static void Check(bool ok,string message) { if(!ok) throw new Exception(message); }
    internal static void Run()
    {
        var cadence=new PassiveCaptureWindow();
        Check(!cadence.Defer(0,true,false,true,false,true),"initial checkpoint delayed");
        Check(!cadence.Defer(.5,false,false,true,false,false),"action tail throttled");
        Check(cadence.Defer(1,false,false,true,false,false),"passive tick not merged");
        Check(cadence.Defer(1.75,false,false,true,false,false),"passive window shortened");
        Check(!cadence.Defer(2.11,false,false,true,false,false),"idle deadline missed");
        Check(cadence.AdvanceAudit()==6 && cadence.AdvanceAudit()==1,"writer audit cadence lost");
        Check(!cadence.Defer(2.4,false,false,false,false,false),"extension blocked");
        Check(!cadence.Defer(2.7,false,true,true,true,true),"active view blocked");
        Check(cadence.Defer(3.75,false,false,true,true,false),"waiting capture not merged");
        Check(!cadence.Defer(3.91,false,false,true,true,false),"customer deadline missed");
        Check(!cadence.Defer(4.2,true,false,true,true,true),"dirty stock blocked");
        // Merged polls must not synchronize all third-party inventory audits.
        foreach(int stride in new[]{1,2,3,4,5,6,7,8})
        {
            var deadlines=new long[342];
            for(int turn=1;turn<=32;turn++)
            {
                long now=turn*stride;
                int reads=0;
                for(int i=0;i<deadlines.Length;i++)
                {
                    if(deadlines[i]>now) continue;
                    deadlines[i]=PassiveCaptureWindow.NextAudit(now,turn,(uint)i+1,stride,8);
                    Check(deadlines[i]>now && deadlines[i]<=now+8,"audit exceeded writer deadline");
                    reads++;
                }
                if(turn>8 && stride<8) Check(reads>0 && reads<=180,"inventory audit bunched");
            }
        }
        var journal=new CaptureChangeJournal<object>();
        var bag=new object(); var machine=new object(); var tag=new object();
        journal.Observe(bag,tag); journal.Observe(machine,tag);
        ulong old=journal.Version(bag),other=journal.Version(machine);
        Check(journal.Changed(tag) && !journal.IsCurrent(bag,old) && !journal.IsCurrent(machine,other),"shared dependency missed");
        ulong captured=journal.Version(bag);
        journal.Changed(tag);
        Check(!journal.IsCurrent(bag,captured),"encoder completion cleared a later mutation");
        journal.Forget(bag); Check(journal.Tracks(tag),"one owner removed another owner's dependency");
        journal.Forget(machine); Check(journal.Count==0 && journal.SourceCount==0,"dead graph retained");
        journal.Observe(bag,tag); old=journal.Version(bag); journal.Clear(); journal.Observe(bag,tag);
        Check(!journal.IsCurrent(bag,old),"reconnect accepted old capture stamp");
        old=journal.Version(bag); journal.InvalidateAll(); Check(!journal.IsCurrent(bag,old),"query context did not invalidate");
        journal.Observe(machine,bag); journal.Observe(bag,machine);
        old=journal.Version(machine); journal.Changed(tag);
        Check(!journal.IsCurrent(machine,old),"nested parent or cyclic dependency missed");

        journal.Clear();
        journal.Observe(machine,tag); journal.Observe(bag,tag);
        old=journal.Version(machine);
        journal.Recapture(machine);
        Check(!journal.IsCurrent(machine,old) && journal.Tracks(tag),"recapture detached shared source");
        old=journal.Version(machine);
        Check(journal.Changed(tag) && journal.IsCurrent(machine,old),"recapture retained stale source");
        journal.Observe(machine,tag); journal.Forget(bag);
        Check(journal.Changed(tag) && !journal.IsCurrent(machine,old),"remaining shared owner missed");
        journal.Recapture(machine);
        Check(journal.SourceCount==0,"last owner retained");
        var initial=new NativeDeferredFields.ClientRows(null);
        initial.Add(1,2); initial.Add(7,16);
        var frozen=initial.Finish();
        var same=new NativeDeferredFields.ClientRows(frozen);
        same.Add(1,2); same.Add(7,16);
        Check(ReferenceEquals(same.Finish(),frozen),"identical masks reallocated");
        var changedRows=new NativeDeferredFields.ClientRows(frozen);
        changedRows.Add(1,2); changedRows.Add(7,32);
        Check(changedRows.Finish().SequenceEqual(new[]{(1u,2),(7u,32)}),"changed buy mask");
        var smaller=new NativeDeferredFields.ClientRows(frozen);
        smaller.Add(1,2);
        Check(smaller.Finish().Count==1,"stale item after shrink");
        var swapped=new NativeDeferredFields.ClientRows(frozen);
        swapped.Add(7,16); swapped.Add(1,2);
        Check(swapped.Finish()[0].Id==7,"different order");
        var larger=new NativeDeferredFields.ClientRows(frozen);
        larger.Add(1,2); larger.Add(7,16); larger.Add(9,64);
        Check(larger.Finish().Count==3 && frozen.SequenceEqual(new[]{(1u,2),(7u,16)}),"encoder snapshot mutated");
        Check(new NativeDeferredFields.ClientRows(frozen).Finish().Count==0,"empty query retains old rows");
        Console.WriteLine("PASS immutable customer query rows under reorder, changed preference, growth and shrink");
        var queryFields=new NativeDeferredFields(workerItems:true);
        var queries=queryFields.StageClientQueries(true,new System.Collections.Generic.List<(uint,int)>{(1,0),(uint.MaxValue,127)});
        var queryRoot=new JObject { ["client"]=new JObject { ["itemQueries"]=queries } };
        queryFields.Seal();
        var queryBytes=queryFields.Pack(queryRoot);
        var expectedQueries=new JObject { ["client"]=new JObject { ["itemQueries"]=new JObject {
            ["preference"]=true,["items"]=new JArray(new JArray(1u,0),new JArray(uint.MaxValue,127)) } } };
        Check(queryBytes.AsSpan().SequenceEqual(NativeSnapshotBinary.Pack(expectedQueries)),"client queries changed wire bytes");
        var fields=new NativeDeferredFields(workerItems:true);
        var source=World(fields,false,1);
        fields.Seal();
        var full=fields.PackFrame(source,default,true,null,0,out var basis,out _);
        var expected=NativeSnapshotPages.Unpack(full,default);
        foreach(bool audit in new[]{false,true})
        {
            var deltaFields=new NativeDeferredFields(workerItems:true);
            var current=new JObject { ["roots"]=new JArray(new JObject { ["items"]=new JArray(new JObject {
                ["legacyId"]=1,["data"]=deltaFields.BorrowRecord(basis,1) }) }) };
            deltaFields.Seal();
            var delta=deltaFields.PackFrame(current,default,true,basis,7,out var checkpoint,out int count,audit ? full.Single : null);
            Check(delta.Delta && checkpoint==null && count==1 && deltaFields.ConfirmedRecords.Contains(1),"clean root was not referenced");
            var expanded=NativeRecordBasis.ExpandForAudit(NativeRecordFrame.Body(delta.Single,7),full.Single);
            Check(JToken.DeepEquals(expected,NativeSnapshotBinary.Unpack(expanded)),"borrowed root changed its fields/children");
        }
        var rotation=new NativeDeferredFields(workerItems:true);
        var rotationRoot=new JObject { ["roots"]=new JArray(new JObject { ["items"]=new JArray(new JObject {
            ["legacyId"]=1,["data"]=rotation.BorrowRecord(basis,1) }) }) };
        rotation.Seal();
        var rotated=rotation.PackFrame(rotationRoot,default,true,null,0,out var rotatedBasis,out int references,
            preferPages:true,completeCaptureBasis:basis);
        Check(rotated.Full && references==0 && rotatedBasis!=null && rotatedBasis.Contains(1)
            && JToken.DeepEquals(expected,NativeSnapshotPages.Unpack(rotated,default)),
            "rotated full checkpoint must be self-contained with identical nested records");
        // Exceed the delta topology heuristic. Restoring the borrowed record on
        // the worker must retain frozen nested fields and support paged output.
        foreach(bool paged in new[]{false,true})
        {
            var rebuilding=new NativeDeferredFields(workerItems:true);
            var root=World(rebuilding,true,2);
            var items=(JArray)root["roots"][0]["items"];
            items.Insert(0,new JObject { ["legacyId"]=1,["data"]=rebuilding.BorrowRecord(basis,1) });
            for(uint i=3;i<=14;i++) items.Add(new JObject { ["legacyId"]=i,["data"]=Item(rebuilding,i) });
            rebuilding.Seal();
            var frame=rebuilding.PackFrame(root,default,true,basis,7,out var replacement,out _,preferPages:paged);
            Check(frame.Full && replacement!=null && replacement.Contains(1),"full fallback did not replace basis");
            var decoded=NativeSnapshotPages.Unpack(frame,default);
            Check(JToken.DeepEquals(expected["roots"][0]["items"][0],decoded["roots"][0]["items"][0]),"fallback damaged borrowed nested graph");
            var twice=new NativeDeferredFields(workerItems:true);
            var again=new JObject { ["roots"]=new JArray(new JObject { ["items"]=new JArray(new JObject {
                ["legacyId"]=1,["data"]=twice.BorrowRecord(basis,1) }) }) };
            twice.Seal();
            var repeated=twice.PackFrame(again,default,true,basis,7,out _,out _);
            Check(repeated.Delta,"copy mutated previous acknowledged basis");
        }
        LayoutBlocks();
        NestedSiblingCapture();
        ComparedRootReferences();
        Console.WriteLine("PASS change-driven capture: mutation stamps, shared/cyclic dependencies, cleanup, reconnect, nested sibling borrowing, differential audit, paged fallback and full checkpoint rotation");
    }
    private static JObject World(NativeDeferredFields fields,bool plain,uint id)=>new JObject {
        ["roots"]=new JArray(new JObject { ["items"]=new JArray(new JObject { ["legacyId"]=id,["data"]=Item(fields,id,plain) }) }) };
    private static JObject Item(NativeDeferredFields fields,uint id,bool plain=true,Func<JObject> child=null,int amount=17)
    {
        var row=new NativeDeferredFields.ItemRow {
            Fields=fields.Capture(new Facts {Amount=amount},FactFields),State=new JObject(),Modified=new JObject(),
            Shape=new JObject(),ModifiedShape=new JObject(),Types=new JArray(),Features=new JArray(),
            Content=plain ? null : new JObject { ["entity"]=100u,["element"]=new JObject { ["entity"]=101u,["items"]=new JArray(child==null ? Item(fields,102) : child()) } }
        };
        var target=fields.StageItem(row); target["entity"]=id; return target;
    }
    private sealed class Facts { public int Amount=17; public string Name="嵌套容器"; }

    private static void LayoutBlocks()
    {
        string[] names={"w","h","move","style","title","xp","yp"};
        string[] slot={"min","fill","value"};
        JObject Create(NativeDeferredFields f,bool frozen,string title,int size=7)
        {
            var world=World(f,false,1);
            var row=f.CurrentItem((JObject)world["roots"][0]["items"][0]["data"]);
            var window=row.Content;
            window.Remove("entity");
            var child=(JObject)window["element"];
            window["element"]=null;
            window.Remove("element");
            var part=new JObject { ["kind"]="custom",["before"]=99 };
            if(frozen)
            {
                f.StageLayout(window,names,new object[]{5,6,true,2,title,0,1});
                f.StageLayout(part,slot,new object[]{size,false,-0.0f});
            }
            else
            {
                window["w"]=5; window["h"]=6; window["move"]=true; window["style"]=2;
                window["title"]=title; window["xp"]=0; window["yp"]=1;
                part["min"]=size; part["fill"]=false; part["value"]=-0.0f;
            }
            part["after"]=child; part["entity"]=103u;
            window["element"]=part; window["entity"]=100u;
            f.Seal();
            return world;
        }
        foreach(string title in new string[]{null,"","自定义机器"})
        {
            var legacy=new NativeDeferredFields(workerItems:true);
            var expected=legacy.Pack(Create(legacy,false,title));
            var f=new NativeDeferredFields(workerItems:true);
            byte[] full=f.Pack(Create(f,true,title),default,true,null,0,out var basis,out _);
            Check(full.AsSpan().SequenceEqual(expected),"window byte order or null title changed");
            var m=new NativeDeferredFields(workerItems:true);
            var expanded=Create(m,true,title);
            m.Materialize(expanded);
            Check(JToken.DeepEquals(NativeSnapshotBinary.Unpack(expected),
                NativeSnapshotBinary.Unpack(NativeSnapshotBinary.Pack(expanded))),"materialized layout mismatch");
            var same=new NativeDeferredFields(workerItems:true);
            same.Pack(Create(same,true,title),default,true,basis,99,out _,out int count,full);
            Check(count==1,"stable layout failed reuse");
            var changed=new NativeDeferredFields(workerItems:true);
            var fresh=changed.Pack(Create(changed,true,title,8),default,true,basis,99,out _,out count);
            Check(count==0 && (int)NativeSnapshotBinary.Unpack(fresh)["roots"][0]["items"][0]["data"]["content"]["element"]["min"]==8,
                "changed machine value omitted");
            var rotate=new NativeDeferredFields(workerItems:true);
            var root=new JObject{["roots"]=new JArray(new JObject{["items"]=new JArray(new JObject{
                ["legacyId"]=1,["data"]=rotate.BorrowRecord(basis,1)})})};
            rotate.Seal();
            var pages=rotate.PackFrame(root,default,true,null,0,out _,out _,preferPages:true,completeCaptureBasis:basis);
            Check(JToken.DeepEquals(NativeSnapshotPages.Unpack(pages,default),NativeSnapshotBinary.Unpack(expected)),
                "page rotation lost archived window fields");
        }
        Console.WriteLine("PASS window blocks retain scalar order, null titles, child layouts, changed values and paged checkpoints");
    }

    private static void ComparedRootReferences()
    {
        var originalFields=new NativeDeferredFields(workerItems:true);
        var original=World(originalFields,false,1);
        originalFields.Seal();
        var full=originalFields.PackFrame(original,default,true,null,0,out var basis,out _);
        byte[] audited=null;
        foreach (bool audit in new[] { true, false })
        {
            var fields=new NativeDeferredFields(workerItems:true);
            var current=World(fields,false,1);
            fields.Seal();
            var delta=fields.PackFrame(current,default,true,basis,23,out _,out int referenced,audit ? full.Single : null);
            Check(delta.Delta && referenced==1 && fields.ConfirmedRecords.SetEquals(new uint[] { 1, 102 }),
                "the assembled parent and its child must be confirmed without changing the root reference");
            if (audit) audited=delta.Single;
            else Check(delta.Single.AsSpan().SequenceEqual(audited),"the assembled-root reference changed the wire bytes");
        }

        // Matching children do not prove a matching machine. A changed control,
        // reordered slot or third-party field must keep the parent inline.
        var movedFields=new NativeDeferredFields(workerItems:true);
        var moved=World(movedFields,false,1);
        var movedItems=(JArray)moved["roots"][0]["items"];
        var nested=movedFields.CurrentItem((JObject)movedItems[0]["data"]);
        nested.Content["element"]["customControl"]="changed";
        movedFields.AuditedRecords.Add(1);
        movedFields.Seal();
        var movedFrame=movedFields.PackFrame(moved,default,true,basis,23,out _,out int reused);
        Check(movedFrame.Full && reused==0 && movedFields.ConfirmedRecords.Contains(102) &&
            movedFields.UntrackedRecords.Contains(1) &&
            (string)NativeSnapshotPages.Unpack(movedFrame,default)["roots"][0]["items"][0]["data"]["content"]["element"]["customControl"]=="changed",
            "a matching child hid a modified machine control");

        // Both children match their own baseline. Neither matches the child
        // that used to occupy its new position. Check the actual delta bytes
        // against an independent full capture, including a mixed borrowed row.
        JObject Slots(NativeDeferredFields f,bool swap,NativeRecordBasis borrow=null)
        {
            var world=World(f,false,1);
            var rows=(JArray)world["roots"][0]["items"];
            var parent=f.CurrentItem((JObject)rows[0]["data"]);
            var slots=(JArray)parent.Content["element"]["items"];
            var second=borrow==null ? Item(f,103,amount:42) : f.BorrowRecord(borrow,103,nested:true);
            slots.Insert(swap ? 0 : 1,second);
            rows.Add(new JObject { ["legacyId"]=2,["data"]=Item(f,2) });
            f.Seal();
            return world;
        }
        var prior=new NativeDeferredFields(workerItems:true);
        var slotBaseline=prior.PackFrame(Slots(prior,false),default,true,null,0,out var slotBasis,out _);
        var expectedFields=new NativeDeferredFields(workerItems:true);
        var expected=expectedFields.PackFrame(Slots(expectedFields,true),default,true,null,0,out _,out _);
        foreach(bool borrow in new[]{false,true})
        {
            var edited=new NativeDeferredFields(workerItems:true);
            var update=edited.PackFrame(Slots(edited,true,borrow ? slotBasis : null),default,true,slotBasis,29,out _,out int refs);
            Check(update.Delta && refs==1 && !edited.ConfirmedRecords.Contains(1) &&
                NativeRecordBasis.ExpandForAudit(NativeRecordFrame.Body(update.Single,29),slotBaseline.Single)
                    .AsSpan().SequenceEqual(expected.Single),"reordered machine slots were lost");
        }

        var promotedFields=new NativeDeferredFields(workerItems:true);
        var promoted=World(promotedFields,true,102);
        promotedFields.Seal();
        var promotion=promotedFields.PackFrame(promoted,default,true,basis,23,out _,out int borrowedChildren);
        Check(promotion.Full && borrowedChildren==0 && promotedFields.ConfirmedRecords.Contains(102) &&
            JToken.DeepEquals(NativeSnapshotPages.Unpack(promotion,default)["roots"][0]["items"][0]["data"],
                NativeSnapshotPages.Unpack(full,default)["roots"][0]["items"][0]["data"]["content"]["element"]["items"][0]),
            "a matching nested item promoted to a root needs its full record");

        var duplicateFields=new NativeDeferredFields(workerItems:true);
        var duplicate=World(duplicateFields,false,1);
        var roots=(JArray)duplicate["roots"][0]["items"];
        roots.Add(new JObject { ["legacyId"]=1, ["data"]=Item(duplicateFields,1,false,amount:28) });
        duplicateFields.Seal();
        var fallback=duplicateFields.PackFrame(duplicate,default,true,basis,23,out _,out int duplicateReferences);
        Check(fallback.Full && duplicateReferences==0 &&
            (int)NativeSnapshotPages.Unpack(fallback,default)["roots"][0]["items"][1]["data"]["fields"]["Amount"]==28,
            "an ambiguous top-level ID must keep both already assembled records inline");
    }

    private static void NestedSiblingCapture()
    {
        var baseline=new NativeDeferredFields(workerItems:true);
        var root=World(baseline,false,1);
        ((JArray)root["roots"][0]["items"]).Add(new JObject { ["legacyId"]=2,["data"]=Item(baseline,2) });
        baseline.Seal();
        var full=baseline.PackFrame(root,default,true,null,0,out var basis,out _);
        var original=NativeSnapshotPages.Unpack(full,default);
        var expected=(JObject)original.DeepClone();
        expected["roots"][0]["items"][0]["data"]["fields"]["Amount"]=38;
        byte[] restoredDelta=null;
        foreach(bool audit in new[]{true,false})
        {
            var changed=new NativeDeferredFields(workerItems:true);
            var parent=Item(changed,1,false,()=>changed.BorrowRecord(basis,102,nested:true),38);
            var world=new JObject { ["roots"]=new JArray(new JObject { ["items"]=new JArray(
                new JObject { ["legacyId"]=1,["data"]=parent },
                new JObject { ["legacyId"]=2,["data"]=changed.BorrowRecord(basis,2) }) }) };
            changed.AuditedRecords.Add(1); changed.Seal();
            var delta=changed.PackFrame(world,default,true,basis,19,out _,out _,audit ? full.Single : null);
            Check(delta.Delta && changed.ConfirmedRecords.Contains(102) && changed.UntrackedRecords.SetEquals(new uint[]{1}),
                "nested comparison or audit fallback failed");
            Check(JToken.DeepEquals(expected,NativeSnapshotBinary.Unpack(NativeRecordBasis.ExpandForAudit(
                NativeRecordFrame.Body(delta.Single,19),full.Single))),"editing a parent changed its borrowed child");
            if(audit) restoredDelta=delta.Single;
            else Check(restoredDelta.AsSpan().SequenceEqual(delta.Single),"inline frozen record changed the existing wire bytes");
        }
        var refreshed=new NativeDeferredFields(workerItems:true);
        var fallback=World(refreshed,true,3);
        ((JArray)fallback["roots"][0]["items"]).Add(new JObject { ["legacyId"]=1,["data"]=Item(refreshed,1,false,
            ()=>refreshed.BorrowRecord(basis,102,nested:true),38) });
        refreshed.Seal();
        var paged=refreshed.PackFrame(fallback,default,true,basis,19,out var replacement,out int borrowedRoots,preferPages:true);
        Check(paged.Full && replacement.Contains(102) && borrowedRoots==0,"full fallback lost the inline nested record");
        Check(JToken.DeepEquals(expected["roots"][0]["items"][0]["data"],NativeSnapshotPages.Unpack(paged,default)["roots"][0]["items"][1]["data"]),
            "materializing full fallback changed the inline nested record");
        var illegal=new NativeDeferredFields(workerItems:true);
        var invalid=World(illegal,true,5);
        ((JArray)invalid["roots"][0]["items"]).Add(new JObject { ["legacyId"]=2,["data"]=illegal.BorrowRecord(basis,2) });
        illegal.Seal();
        try { illegal.PackFrame(invalid,default,true,null,0,out _,out _); throw new Exception("missing basis accepted"); }
        catch(InvalidOperationException) { }
    }
}
