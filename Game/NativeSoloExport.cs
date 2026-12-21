using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ProbablyCoop.Sync;


namespace ProbablyCoop;

internal static partial class NativeCoopSaveRecovery
{
    private static string Message(string key, params object[] args) => ModHelper.GetLocalized(ModId,key,args);

    internal static CoopRun.Checkpoint ExportSolo(CoopRun.Checkpoint selected)
    {
        if (selected == null || selected.Historical || !selected.HasActors || selected.NeedsRecovery ||
            !CoopRun.TryRead(selected.Slot,selected.Run,out var current,selected.File,true) ||
            current.NeedsRecovery || !SameSelection(selected,current))
            throw Invalid(Message("convert_changed"));
        var path=SaveFiles.AbsolutePath(current.File);
        var bytes=NativeActorPersistence.ReadFileImage(path);
        if (!SameDigest(bytes,current.ImageDigest)) throw Invalid(Message("convert_changed"));
        return Publish(current,path,bytes,false,true);
    }

    private static NativeActorCheckpoint.Receipt ValidateSolo(byte[] bytes, ES3Settings settings, Guid run, int slot, int day)
    {
        using var reader=ES3Reader.Create(bytes,settings);
        var result=NativeActorCheckpoint.ReadReceiptEntries(NativeActorCheckpoint.ReadNativeEntries(reader),fromSolo:true);
        if(result.Slot!=slot || result.Run!=run || result.Day!=day) throw Invalid("Solo identity mismatch");
        return result;
    }

    private static byte[] RewriteCoop(byte[] bytes,ES3Settings settings,CoopRun.Checkpoint current,Guid run,int target)
    {
        using var reader=ES3Reader.Create(bytes,settings);
        var receipt=NativeActorCheckpoint.ReadReceipt(reader);
        var env=NativeActorCheckpoint.DecodeReceipt(receipt,current.Run,current.Slot,current.Day,current.Nonce);
        var root=ReadObject(bytes,settings);
        var wrapper=ReadObject(Find(root,"playerStore"),PlainSettings());
        var body=ReadObject(Find(wrapper,"value"),PlainSettings());
        var mods=ReadObject(Find(body,"modData"),PlainSettings());
        var removable=new HashSet<string>(StringComparer.Ordinal) {
            NativeActorCheckpoint.ModDataKey,NativeActorCheckpoint.PartnerSetupDataKey,
            "probably_coop.partner_outing_day"
        };
        if(receipt.UsesEffectReplication) { removable.Add(EffectItemIds.RunKey); removable.Add(EffectItemIds.SaveKey); }
        mods.RemoveAll(k=>removable.Contains(k.Key));
        var blocked=mods.Where(k=>k.Key.StartsWith("probably_coop.",StringComparison.Ordinal) ||
            k.Key.StartsWith("probably_coop:",StringComparison.Ordinal) || k.Key=="probably_coop").Select(k=>k.Key).ToArray();
        if(blocked.Length!=0) throw Invalid(Message("convert_block",string.Join(", ",blocked)));

        RebindExtensions(mods,current.Run,current.StoredSlot,run,target);
        var expected=new HashSet<int>();
        NativeActorCheckpoint.ReadSharedIds(receipt.NativeInventories,expected);
        var carried=env.Roots.Where(x=>x["save"].Type!=JTokenType.Null).Select(x=>(JArray)x["save"]["saveItems"]).ToList();
        foreach(var nodes in carried) foreach(var node in nodes)
            if(!expected.Add((int)node["uniqueId"])) throw Invalid("Duplicate carried ID");
        if(expected.Any(id=>id>receipt.CurrentUniqueId)) throw Invalid(Message("convert_ids"));
        if(carried.Count!=0)
        {
            // The native save-bag is a disposable carrier. Its children use local UUIDs.
            // Persistent uniqueIds and the shared ItemFeature list must stay untouched.
            var grids=new[]{new Storage(receipt.NativeInventories["mainInvJSON"],"save_bag",24,10),
                            new Storage(receipt.NativeInventories["backInvJSON"],"back_inv_save_bag",18,4)};
            foreach(var nodes in carried.OrderByDescending(c=>Shape(c[0]).width*Shape(c[0]).height))
                if(!grids.Any(grid=>grid.Add(nodes))) throw Invalid(Message("convert_space",(string)nodes[0]["identifier"]));
            if(grids[0].Changed) Replace(body,"mainInvJSON",Scalar(grids[0].Encode()));
            if(grids[1].Changed) Replace(body,"backInvJSON",Scalar(grids[1].Encode()));
        }
        Replace(body,"runID",Scalar(run.ToString("D")));
        Replace(body,"saveSlotId",Scalar(target));
        Replace(body,"modData",WriteObject(mods));
        Replace(wrapper,"value",WriteObject(body));
        Replace(root,"playerStore",WriteObject(wrapper));
        var result=WriteCheckedImage(root,settings);
        var solo=ValidateSolo(result,settings,run,target,current.Day);
        var actual=new HashSet<int>();
        NativeActorCheckpoint.ReadSharedIds(solo.NativeInventories,actual);
        if(!actual.SetEquals(expected) || !JToken.DeepEquals(receipt.NativeHost,solo.NativeHost))
            throw Invalid("Solo item or host mismatch");
        return result;
    }

    // These versions bind the sidecar to the exact native run and slot.
    // Patch the identity pair only, leaving every other JSON byte intact.
    private static void RebindExtensions(List<KeyValuePair<string,byte[]>> mods,Guid source,int slot,Guid run,int target)
    {
        static string Pair(Guid id,int n) => "\"Run\":\""+id.ToString("D")+"\",\"Slot\":"+n.ToString(System.Globalization.CultureInfo.InvariantCulture)+",";
        string old=Pair(source,slot);
        for(int i=0;i<mods.Count;i++)
        {
            var key=mods[i].Key;
            int schema=key switch {
                "pcexpansion.npc-story-progress.v1" or "pcexpansion.npc-small-stories.v1" or
                "pcrepair.luoxi.story.v1" or "pcrepair.jiangbai.hideout.v1" or "pcexpansion.formal.live-items.v1"=>1,
                "pcexpansion.server-room.v2"=>2, "pcexpansion.server-room.orders.v2"=>3, _=>0
            };
            string raw=ReadScalar<string>(mods[i].Value);
            if(schema==0)
            {
                if(raw?.IndexOf(source.ToString("D"),StringComparison.OrdinalIgnoreCase)>=0 ||
                    raw?.IndexOf(source.ToString("N"),StringComparison.OrdinalIgnoreCase)>=0)
                    throw Invalid(Message("convert_link",key));
                continue;
            }
            if(raw==null || raw.IndexOf(old,StringComparison.Ordinal)<0 ||
                raw.IndexOf(old,StringComparison.Ordinal)!=raw.LastIndexOf(old,StringComparison.Ordinal))
                throw Invalid(Message("convert_link",key));
            var opts=new JsonLoadSettings{ DuplicatePropertyNameHandling=DuplicatePropertyNameHandling.Error };
            var json=JObject.Parse(raw,opts);
            if((int?)json["Version"]!=schema || (string)json["Run"]!=source.ToString("D") || (int?)json["Slot"]!=slot)
                throw Invalid(Message("convert_link",key));
            json["Run"]=run.ToString("D"); json["Slot"]=target;
            var copy=raw.Replace(old,Pair(run,target));
            if(!JToken.DeepEquals(json,JObject.Parse(copy,opts)) || copy.IndexOf(source.ToString("D"),StringComparison.OrdinalIgnoreCase)>=0)
                throw Invalid(Message("convert_link",key));
            mods[i]=new KeyValuePair<string,byte[]>(key,Scalar(copy));
        }
    }

    private static GridShape Shape(JToken node)
    {
        var shape=node["itemModifiedShape"];
        int Field(string name)=>(int)shape["<"+name+">k__BackingField"];
        int w=Field("width"), h=Field("height");
        if(w<=0 || h<=0 || w>128 || h>128 || shape["data"] is not JArray cells || cells.Count!=w*h)
            throw Invalid("Unknown item dimensions");
        return new GridShapeBuilder(Field("minX"),Field("minY"),w,h,(bool)shape["<flipped>k__BackingField"],
            Field("orientation")).SetData(cells.Select(c=>(byte)c).ToArray(),w).Build();
    }

    private sealed class Storage
    {
        private readonly JObject data;
        private readonly JArray nodes;
        private readonly List<GridShape> occupied=new();
        private readonly int width,height;
        private long next;
        internal bool Changed { get; private set; }
        internal string Encode()=>data.ToString(Formatting.None);

        internal Storage(string text,string carrier,int w,int h)
        {
            width=w; height=h;
            using var r=new JsonTextReader(new StringReader(text)){DateParseHandling=DateParseHandling.None};
            data=JObject.Load(r,new JsonLoadSettings{DuplicatePropertyNameHandling=DuplicatePropertyNameHandling.Error});
            nodes=(JArray)data["saveItems"];
            var index=nodes.ToDictionary(x=>(long)x["uuid"]);
            if((string)nodes[0]["identifier"]!=carrier || nodes[0]["childItemInventoryNode"].Any(n=>(int)n!=1))
                throw Invalid("Unexpected storage carrier");
            next=index.Keys.Max();
            foreach(var child in nodes[0]["childItems"]) occupied.Add(Shape(index[(long)child]));
        }

        internal bool Add(JArray carried)
        {
            var shape=Shape(carried[0]);
            for(int y=0;y+shape.globalHeight<=height;y++)
            for(int x=0;x+shape.globalWidth<=width;x++)
            {
                var moved=new GridShapeBuilder(shape).SetPosition(x,y).Build();
                if(occupied.Any(other=>moved.Intersects(other))) continue;
                var map=carried.ToDictionary(n=>(long)n["uuid"],n=>checked(++next));
                ((JArray)nodes[0]["childItems"]).Add(map[(long)carried[0]["uuid"]]);
                ((JArray)nodes[0]["childItemInventoryNode"]).Add(1);
                foreach(JObject old in carried)
                {
                    var copy=(JObject)old.DeepClone();
                    copy["uuid"]=map[(long)old["uuid"]];
                    copy["childItems"]=new JArray(old["childItems"].Select(c=>map[(long)c]));
                    if(ReferenceEquals(old,carried[0]))
                    {
                        Translate(copy["itemShape"],x-shape.minX,y-shape.minY);
                        Translate(copy["itemModifiedShape"],x-shape.minX,y-shape.minY);
                    }
                    nodes.Add(copy);
                }
                occupied.Add(moved);
                Changed=true;
                return true;
            }
            return false;
        }

        private static void Translate(JToken shape,int dx,int dy)
        {
            const string X="<minX>k__BackingField",Y="<minY>k__BackingField";
            shape[X]=checked((int)shape[X]+dx);
            shape[Y]=checked((int)shape[Y]+dy);
        }
    }
}
