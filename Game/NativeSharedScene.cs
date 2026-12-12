using System;
using System.Collections.Generic;
using System.Reflection;
using System.Linq;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using ProbablyCoop.Core;
using UnityEngine;

namespace ProbablyCoop;

[HarmonyPatch(typeof(DumpingGroundLocation), nameof(DumpingGroundLocation.Arrive))]
internal static class NativeSharedScavengingArrival
{
    private static void Prefix()
    {
        var session=NativeActorSession.Current;
        if(session==null || session.Terminal || session.Faulted || NativeGuest.Active ||
            NativeWorld.Host?.IndependentTravel == true) return;
        var other=session.Run.CurrentActor==NativeActorRun.Slot.Host
            ? NativeActorRun.Slot.Partner : NativeActorRun.Slot.Host;
        // The original arrival resets the initiator and runs the shared
        // story event once. Only the other character needs a separate reset.
        using(session.Enter(other)) ScavHelper.ResetScavenging();
    }
}

internal sealed partial class NativeWorld
{
    private string proposedTrip="", drawnTrip="", shownScene="";
    private string tripProof="",remoteTripProof="";
    private byte tripReady;
    private byte tripInitiator;
    private string tripRefusal;
    private readonly uint[] tripBags=new uint[2];
    private readonly string[] tripBagProofs={"",""};
    private CustomUIWindow tripUi;
    private readonly TravelSiteLedger<GameGridInventory> siteLedger = new TravelSiteLedger<GameGridInventory>();

    private void ObservePairedTravel()
    {
        if (splitGround != null)
        {
            siteLedger.BeginNight(StoreStation.Instance.dayCounter);
            return;
        }
        var map = MapUIManager.Instance;
        if (!map.IsInTransit)
            siteLedger.ObservePaired(StoreStation.Instance.dayCounter, map.Current?.Id, static () => EmporiumEntry.Instance.afterhourInventory);
    }
    private TravelSiteLedger<GameGridInventory>.Position ObserveTravelPosition(NativeActorRun.Slot actor)
    {
        ObservePairedTravel();
        return siteLedger.Where((int)actor);
    }

    internal bool EitherActorOutside
    {
        get
        {
            ObservePairedTravel();
            return !siteLedger.EveryoneHome;
        }
    }

    internal static bool NativeTravelExecution;
    internal string ProposedTrip => proposedTrip;
    internal byte TripReady => tripReady;
    private Dictionary<string,bool> discovered=new Dictionary<string,bool>();
    internal bool IsDiscovered(string id,out bool value)=>discovered.TryGetValue(id,out value);
    private JObject CaptureSharedScene()
    {
        var partnerPosition = ObserveTravelPosition(NativeActorRun.Slot.Partner);
        var store=PlayerStore.Instance;
        var places=new JObject();
        using (EnterPartnerOperation())
            foreach(var id in new[]{AfterhourLocation.DUMPING_GROUND,AfterhourLocation.COMMISSARY,AfterhourLocation.DR_JACKSON})
                places[id]=AfterhourLocation.Get(id)?.IsDiscovered()==true;
        var data=new JObject { ["location"]=partnerPosition.Site,["playerLocation"]=(int)store.playerLocation,
            ["proposed"]=proposedTrip,["ready"]=tripReady,["proof"]=TravelProof(NativeActorRun.Slot.Partner, partnerPosition),["visits"]=store.visitLeftTonight,["discovered"]=places,
            ["backpack"]=proposedBackpack,["backpackProof"]=proposedBackpackProof,
            ["actorBackpacks"]=new JArray(tripBags),["actorBackpackProofs"]=new JArray(tripBagProofs),["initiator"]=tripInitiator,
            ["searches"]=ScavHelper.GetScavTimeLeft(),["minor"]=ScavHelper.GetMinorWoundChance(),["major"]=ScavHelper.GetMajorWoundChance(),
            ["wounded"]=store.healthData.isWoundedFresh };
        if (splitGround != null)
        {
            int partner = (int)NativeActorRun.Slot.Partner;
            data["independent"] = true;
            data["peerLocation"] = siteLedger.Where((int)NativeActorRun.Slot.Host).Site;
            data["visits"] = IndependentVisitsLeft(NativeActorRun.Slot.Partner);
            data["lastVisitor"] = siteLedger.TryPrepareLeave(partner, partnerPosition, out var reservation) && reservation.LastVisitor;
        }
        if(HasActorProjection) foreach(string field in new[]{"searches","minor","major","wounded"}) data.Remove(field);
        return data;
    }
    internal void ProposeTrip(string destination,bool acceptProposal=false,string proofOverride=null)
    {
        uint backpack=0; string contents="";
        if(destination is not ("return" or "cancel" or ConfirmedIndependentReturn))
        {
            if(acceptProposal && !HasActorProjection) { backpack=proposedBackpack; contents=proposedBackpackProof; }
            else if(EmporiumEntry.Instance.selectedBackpack is GameItem selected)
            {
                backpack=host ? model.Id(selected) : model.ReplicaId(selected);
                contents=ContentsProof(selected,!host);
            }
        }
        if(HasActorProjection && backpack!=0 && BackpackReservedByPeer(EmporiumEntry.Instance.selectedBackpack))
        { CommandNotice("另一位玩家已经选了这个背包。请选择另一个，或选择不携带。"); return; }
        if(host)
        {
            var result=(ShopResult)TravelRequest(destination,1,proofOverride,backpack,contents);
            if(result!=ShopResult.Applied)
                CommandNotice(result switch {
                    ShopResult.Busy=>ModHelper.GetLocalized("probably_coop", tripRefusal ?? "trip_block_busy"),
                    ShopResult.NoSpace => tripRefusal != null ? ModHelper.GetLocalized("probably_coop", tripRefusal) : "随身栏放不下选定的背包，请重新选择。",
                    _=>"出行条件已变化，请检查目的地和背包。"
                });
        }
        else Submit(new JObject { ["kind"]="travel",["destination"]=destination,["proof"]=proofOverride ?? remoteTripProof,
            ["backpack"]=backpack,["backpackProof"]=contents });
    }
    private string TravelProof()
    {
        return TravelProof(NativeActorRun.Slot.Host, ObserveTravelPosition(NativeActorRun.Slot.Host));
    }
    private string TravelProof(NativeActorRun.Slot actor, TravelSiteLedger<GameGridInventory>.Position position)
    {
        var ground = siteLedger.At(position.Site);
        var data = new JObject { ["scene"]=position.Site,
            ["day"]=StoreStation.Instance.dayCounter,["state"]=(int)PlayerStore.Instance.storeState,
            ["visits"]=splitGround != null ? IndependentVisitsLeft(actor) : PlayerStore.Instance.visitLeftTonight,
            ["visitGeneration"]=position.Generation,
            ["occupancy"]=siteLedger.OccupancyVersion(position.Site),
            ["ground"]=ground == null ? new JArray() : new JArray(ground.childItems.Select(MoveToken)) };
        if (splitGround != null && position.Site == AfterhourLocation.DR_JACKSON)
            data["merchantOwned"] = new JArray(splitGround.Counters.OwnedMerchantItems(ground).Select(MoveToken));
        return HashData(data);
    }
    private bool HasPartnerTravelProof(string expected)
    {
        return expected == TravelProof(NativeActorRun.Slot.Partner, ObserveTravelPosition(NativeActorRun.Slot.Partner));
    }
    private void ValidateTripReadiness()
    {
        if(HasActorProjection)
        {
            for(int index=0;index<2;index++)
                if((tripReady&(1<<index))!=0 && proposedTrip!="return")
                {
                    using var scope=actorRun.Enter((NativeActorRun.Slot)index);
                    if(!ValidTravelBackpack(tripBags[index],tripBagProofs[index],out _))
                    {
                        tripReady=(byte)(tripReady&~(1<<index));
                        tripBags[index]=0;
                        tripBagProofs[index]="";
                        proposedBackpack=tripBags[tripInitiator-1];
                        proposedBackpackProof=tripBagProofs[tripInitiator-1];
                        nextCapture=0;
                    }
                }
            if(proposedTrip.Length>0 && tripProof!=TravelProof()) ResetActorTrip();
            return;
        }
        if(proposedTrip.Length>0 && proposedTrip!="return" && !ValidTravelBackpack(proposedBackpack,proposedBackpackProof,out _))
        { proposedTrip=""; proposedBackpack=0; proposedBackpackProof=""; tripReady=0; nextCapture=0; return; }
        if(proposedTrip.Length>0 && tripProof!=TravelProof()) { tripReady=0; tripProof=TravelProof(); nextCapture=0; }
    }
    private ushort TravelRequest(string destination,byte actor,string expected=null,uint backpack=0,string backpackProof="")
    {
        tripRefusal=null;
        if (splitGround != null) return IndependentTravelRequest(destination,actor,expected,backpack,backpackProof);
        if(HasActorProjection) return ActorTravelRequest(destination,actor,expected,backpack,backpackProof);
        if(EndingActive || shop.BlocksWorldCommands || string.IsNullOrEmpty(destination)) return (ushort)ShopResult.Busy;
        var map=MapUIManager.Instance; var store=PlayerStore.Instance;
        if(map.IsInTransit) return (ushort)ShopResult.Busy;
        if(destination=="cancel") { ResetActorTrip(); return (ushort)ShopResult.Applied; }
        string proof=TravelProof();
        if(actor==2 && !HasPartnerTravelProof(expected)) return (ushort)ShopResult.Stale;
        GameItem selectedBackpack=null;
        if(destination=="return")
        { if(!map.IsOutside) return (ushort)ShopResult.Unavailable; }
        else
        {
            var location=AfterhourLocation.Get(destination);
            if(map.IsOutside || location==null || !location.IsDiscovered() || !location.IsAvailable() ||
                !store.isAfterhoursIntroduced || store.storeState!=PlayerStore.StoreState.CLOSED || store.visitLeftTonight<1 ||
                HealthData.IsSeriouslyWounded() || StartingPerkContent.IsAgoraphobiaResting() ||
                StoreStation.Instance.storeEventManager.IsEventActive("crackdown")) return (ushort)ShopResult.Unavailable;
            if(!ValidTravelBackpack(backpack,backpackProof,out selectedBackpack)) return (ushort)ShopResult.Stale;
        }
        if(proposedTrip!=destination || proposedBackpack!=backpack || proposedBackpackProof!=backpackProof)
        { proposedTrip=destination; proposedBackpack=backpack; proposedBackpackProof=backpackProof; tripReady=0; }
        if(tripProof!=proof) { tripReady=0; tripProof=proof; }
        tripReady|=actor; nextCapture=0;
        if(!HasTravelConsent(destination, actor, tripReady)) return (ushort)ShopResult.Applied;
        if(TravelIsBlocked(null))
        { tripReady=(byte)(tripReady&~actor); return (ushort)ShopResult.Busy; }
        NativeTravelExecution=true;
        EndSharedPhone();
        // The joint confirmation displays the original leave warning to both actors.
        // Once both consent, run the native confirmed branch once; Return() would
        // open a second host-only confirmation and strand the guest in this scene.
        try
        {
            if(destination=="return") map.ReturnNow();
            else { EmporiumEntry.Instance.selectedBackpack=selectedBackpack; map.Travel(AfterhourLocation.Get(destination)); }
        }
        finally { NativeTravelExecution=false; proposedTrip=""; proposedBackpack=0; proposedBackpackProof=""; tripReady=0; }
        return (ushort)ShopResult.Applied;
    }

    private ushort ActorTravelRequest(string destination,byte actor,string expected,uint backpack,string backpackProof)
    {
        if(actor is not (1 or 2) || EndingActive || shop.BlocksWorldCommands || string.IsNullOrEmpty(destination)) return (ushort)ShopResult.Busy;
        var map=MapUIManager.Instance;
        var session=NativeActorSession.Current;
        if(session==null || map.IsInTransit) return (ushort)ShopResult.Busy;
        if(destination=="cancel") { ResetActorTrip(); return (ushort)ShopResult.Applied; }
        string proof=TravelProof();
        if(actor==2 && !HasPartnerTravelProof(expected)) return (ushort)ShopResult.Stale;
        bool first=proposedTrip!=destination || tripInitiator==0;
        var initiator=first ? actor : tripInitiator;
        var store=PlayerStore.Instance;
        var location=destination=="return" ? null : AfterhourLocation.Get(destination);
        if(destination=="return") { if(!map.IsOutside) return (ushort)ShopResult.Unavailable; }
        else
        {
            // Only the player proposing this departure contributes personal
            // travel restrictions. The partner follows the shared scene.
            using(session.Enter((NativeActorRun.Slot)(initiator-1)))
                if(map.IsOutside || location==null || !location.IsDiscovered() || !location.IsAvailable() ||
                    !store.isAfterhoursIntroduced || store.storeState!=PlayerStore.StoreState.CLOSED || store.visitLeftTonight<1 ||
                    HealthData.IsSeriouslyWounded() || StartingPerkContent.IsAgoraphobiaResting() ||
                    StoreStation.Instance.storeEventManager.IsEventActive("crackdown")) return (ushort)ShopResult.Unavailable;
            using(session.Enter((NativeActorRun.Slot)(actor-1)))
                if(!ValidTravelBackpack(backpack,backpackProof,out _)) return (ushort)ShopResult.Stale;
        }
        if(first) { ResetActorTrip(); proposedTrip=destination; tripInitiator=actor; }
        if(tripProof!=proof) { tripReady=0; tripProof=proof; }
        int index=actor-1,other=1-index;
        if(backpack!=0 && (tripReady&(1<<other))!=0 && tripBags[other]==backpack)
        {
            tripRefusal="transition_BackpackTaken";
            return (ushort)ShopResult.Busy;
        }
        tripBags[index]=backpack; tripBagProofs[index]=backpackProof;
        proposedBackpack=tripBags[tripInitiator-1]; proposedBackpackProof=tripBagProofs[tripInitiator-1];
        nextCapture=0;
        if(!HasTravelConsent(destination, actor, tripReady|actor))
        {
            tripReady|=actor;
            return (ushort)ShopResult.Applied;
        }
        // Keep the first player's consent while the second player's attempt
        // is blocked. A retry should not require another click from the peer.
        tripReady=(byte)(tripReady&~actor);
        if(TravelIsBlocked(session))
            return (ushort)ShopResult.Busy;
        if(destination!="return")
        {
            var selectedBags=new GameItem[2];
            for(int i=0;i<2;i++)
            {
                using var scope=session.Enter((NativeActorRun.Slot)i);
                if(!ValidTravelBackpack(tripBags[i],tripBagProofs[i],out var selected)) return (ushort)ShopResult.Stale;
                var slot=session.Carry.Get((NativeActorRun.Slot)i,NativeActorInventory.CarrySlot.Backpack);
                if(selected!=null && !ReferenceEquals(slot.childItem,selected))
                {
                    var target=slot.TryFindOneValidInventorySlot(selected);
                    if(slot.childItem!=null || target?.IsValid()!=true || target.numTransfer!=selected.unitCount)
                        return (ushort)ShopResult.NoSpace;
                }
                selectedBags[i]=selected;
            }
            if(location.UsesAfterhourBag && !PrepareActorBackpacks(session,selectedBags)) return (ushort)ShopResult.NoSpace;
        }
        session.Activities.RetireScene();
        var activity=session.Activities.Begin(map,NativeActorActivities.JointTravel,(NativeActorRun.Slot)(tripInitiator-1),
            ()=>ReferenceEquals(NativeActorSession.Current,session) && !session.Terminal && !session.Faulted);
        EndSharedPhone(); NativeTravelExecution=true;
        try { activity.WrapTravelTransition(()=> { if(destination=="return") map.ReturnNow(); else map.Travel(location); })(); }
        finally { NativeTravelExecution=false; ResetActorTrip(); }
        return (ushort)ShopResult.Applied;
    }

    internal bool HostWithoutTravelPartner => host && !peerConnected;

    private bool HasTravelConsent(string destination, byte actor, int ready) =>
        ready == 3 || (destination == "return" && actor == 1 && HostWithoutTravelPartner);

    private bool TravelIsBlocked(NativeActorSession session)
    {
        if (PartnerHasHand || ItemMultiSelectHandler.current?.IsGroupDragging == true ||
            ItemMouseDragHandler.current?.IsDraggingItem == true || shop.HeldForInteraction != null)
            tripRefusal = "day_block_HoldingItem";
        else if (NegociationUIManager.IsTradeLocked()) tripRefusal = "trip_block_trade";
        else if (session?.Activities.BlockingChannel is string channel)
        {
            tripRefusal = "day_block_Activity";
            Debug.Log($"[probably_coop] trip rejected day={StoreStation.Instance.dayCounter} activity={channel}");
        }
        return tripRefusal != null;
    }

    private static bool PrepareActorBackpacks(NativeActorSession session,GameItem[] selected)
    {
        var carry=session.Carry;
        var previous=new[]{carry.Selected(NativeActorRun.Slot.Host),carry.Selected(NativeActorRun.Slot.Partner)};
        var moves=new List<(NativeActorRun.Slot Actor,GameItem Item,GameInventory Parent,GridShape Shape,int Count)>();
        for(int i=0;i<2;i++)
        {
            var actor=(NativeActorRun.Slot)i;
            var item=selected[i];
            if(item!=null && !ReferenceEquals(item.parentInventory,carry.Get(actor,NativeActorInventory.CarrySlot.Backpack)))
                moves.Add((actor,item,item.parentInventory,item.modifiedShape.Clone(),item.unitCount));
        }
        bool complete=false;
        try
        {
            for(int i=0;i<2;i++) carry.SetSelected((NativeActorRun.Slot)i,selected[i]);
            foreach(var move in moves)
            {
                using var scope=session.Enter(move.Actor);
                if(!session.Carry.TransferSelectedBackpack(move.Actor).Complete) return false;
            }
            complete=true; return true;
        }
        finally
        {
            if(!complete)
            {
                for(int i=0;i<2;i++) carry.SetSelected((NativeActorRun.Slot)i,previous[i]);
                foreach(var move in moves.AsEnumerable().Reverse())
                {
                    using var scope=session.Enter(move.Actor);
                    if(move.Item.unitCount!=move.Count || !ReferenceEquals(move.Item.parentInventory,move.Parent) &&
                        !(bool)AccessTools.Method(typeof(GraphUtils),"PlaceAtShape").Invoke(null,new object[]{move.Item,move.Parent,move.Shape}))
                    {
                        var error=new InvalidOperationException("Could not restore a refused joint backpack transfer");
                        session.MarkFault(error); throw error;
                    }
                }
            }
        }
    }

    private void ResetActorTrip()
    {
        proposedTrip=""; proposedBackpack=0; proposedBackpackProof=""; tripReady=tripInitiator=0;
        Array.Clear(tripBags,0,tripBags.Length); tripBagProofs[0]=tripBagProofs[1]=""; nextCapture=0;
    }
    private ushort ScavengeRequest()
    {
        if(ObserveTravelPosition(NativeActorRun.Slot.Partner).Site!=AfterhourLocation.DUMPING_GROUND ||
            !ScavHelper.CanScavenge() || shop.Settling)
            return (ushort)ShopResult.Unavailable;
        ScavHelper.ScavengeDumpingGrounds(); nextCapture=0; return (ushort)ShopResult.Applied;
    }
    internal void RequestScavenge() => Submit(new JObject { ["kind"]="scavenge" });
    private void TickTripUi()
    {
        if(selectingTravelBackpack || EndOfDayUIManager.Instance!=null && EndOfDayUIManager.Instance.IsOpen)
        {
            tripUi?.Hide();
            drawnTrip=null;
            return;
        }
        string key=proposedTrip+":"+tripReady+":"+proposedBackpack+":"+proposedBackpackProof+":"+string.Join(",",tripBags);
        if(drawnTrip==key) return; drawnTrip=key; tripUi?.Close(); tripUi=null;
        if(proposedTrip.Length==0) return;
        string destination=proposedTrip;
        TransitUI.Close();
        var panel=CustomUIManager.Instance.CreateWindow("coop_joint_trip","共同出行","meta");
        panel.AddLabel(destination=="return" ? "一起返回当铺" : "一起前往："+AfterhourLocation.Get(destination).GetTitle());
        if(destination=="return" && NativeActorTravelReturn.HasLooseGroundItems(EmporiumEntry.Instance.afterhourInventory))
            panel.AddLabel(MapUIManager.Instance.Current.GetLeaveWarning());
        panel.AddLabel(NativeDayUi.ReadinessText(tripReady, !host));
        if(destination!="return")
        {
            if(HasActorProjection)
            {
                for(int i=0;i<2;i++)
                {
                    var bag=i==(host ? 0 : 1) ? EmporiumEntry.Instance.selectedBackpack :
                        tripBags[i]!=0 && model.Objects.TryGetValue(tripBags[i],out var value) ? value as GameItem : null;
                    panel.AddLabel((i==0 ? "房主" : "伙伴")+"背包："+(bag?.GetDisplayName() ?? "不携带"));
                }
                panel.AddButton("选择我的背包",OpenTravelPreparation);
            }
            else panel.AddLabel("携带背包："+(proposedBackpack!=0 && model.Objects.TryGetValue(proposedBackpack,out var bag) && bag is GameItem item ? item.GetDisplayName() : "不携带"));
        }
        bool ready=(tripReady & (host ? 1 : 2))!=0;
        if(!ready || destination!="return")
            panel.AddButton(ModHelper.GetLocalized("probably_coop", ready ? "trip_refresh" : "trip_confirm"),
                ()=>ProposeTrip(destination,true));
        panel.AddButton("取消出行",()=>ProposeTrip("cancel"));
        tripUi=panel.Show();
    }
    private void ApplySharedSceneFacts(JObject data)
    {
        remoteIndependentTravel = (bool?)data["independent"] == true;
        remoteFinalLeave = (bool?)data["lastVisitor"] == true;
#if PROBABLY_COOP_GRID_QA
        qaRemoteTravelPeerLocation = (string)data["peerLocation"] ?? "";
#endif
        proposedTrip=(string)data["proposed"]; tripReady=(byte)data["ready"]; remoteTripProof=(string)data["proof"];
        proposedBackpack=(uint)data["backpack"]; proposedBackpackProof=(string)data["backpackProof"];
        tripInitiator=(byte)data["initiator"];
        if(data["actorBackpacks"] is not JArray bags || bags.Count!=2 || data["actorBackpackProofs"] is not JArray proofs || proofs.Count!=2)
            throw new System.IO.InvalidDataException("Invalid actor travel preparation");
        for(int i=0;i<2;i++) { tripBags[i]=(uint)bags[i]; tripBagProofs[i]=(string)proofs[i]; }
        foreach(var entry in ((JObject)data["discovered"]).Properties()) discovered[entry.Name]=(bool)entry.Value;
        var store=PlayerStore.Instance; store.visitLeftTonight=(int)data["visits"];
        if(!HasActorProjection)
        {
            store.healthData.isWoundedFresh=(bool)data["wounded"];
            GuestScavLeft=(int)data["searches"]; GuestScavMinor=(float)data["minor"]; GuestScavMajor=(float)data["major"];
        }
        store.playerLocation=(PlayerStore.PlayerLocation)(int)data["playerLocation"];
    }
    private void PresentSharedScene(JObject data)
    {
        PresentTravelLocation((string)data["location"] ?? "");
        TickTripUi();
    }

    private void PresentTravelLocation(string scene)
    {
        var store=PlayerStore.Instance;
        if(scene!=shownScene)
        {
            var map=MapUIManager.Instance; var e=EmporiumEntry.Instance;
            e.selectedBackpack=null;
            CloseTravelPreparation();
            TransitUI.Close(); NegociationUIManager.Instance.CloseUI();
            if(IndependentTravel && (!string.IsNullOrEmpty(shownScene) || !string.IsNullOrEmpty(scene)))
                PaperUIManager.Instance?.CloseAllPaperUI();
            e.CloseItemWindowUIWindow();
            AccessTools.Method(typeof(MapUIManager),"CloseLocationPanel").Invoke(map,null);
            AccessTools.Method(typeof(MapUIManager),"HideStage").Invoke(map,null);
            var location=string.IsNullOrEmpty(scene) ? null : AfterhourLocation.Get(scene);
            if(!string.IsNullOrEmpty(scene) && location==null) throw new InvalidOperationException("Unknown shared scene");
            AccessTools.Property(typeof(MapUIManager),nameof(MapUIManager.Current)).SetValue(map,location);
            e.storePhysical.SetActive(location==null); e.storeInteractables.SetActive(location==null);
            StoreUIManager.Instance.storeCalendar.dayTMP.gameObject.SetActive(location==null);
            StoreUIManager.Instance.clientCounter.SetActive(location==null);
            StoreUIManager.Instance.storeCreditDisplay.creditDisplayText.gameObject
                .SetActive(location==null || location is DrJacksonLocation);
            foreach(string name in new[]{"trashInvWindow","drainInvWindow","cassettePlayerWindow","showcaseWindow","docInvWindow","invWindow","vendingMachineWindow","vendingFountainWindow"})
            {
                var window=AccessTools.Property(typeof(EmporiumEntry),name)?.GetValue(e) as PixelWindow;
                window?.rectTransform.gameObject.SetActive(location==null);
            }
            e.frontInvWindow.rectTransform.gameObject.SetActive(location?.ShowsStoreCounters==true || location==null && store.storeState==PlayerStore.StoreState.OPEN);
            e.backInvWindow.rectTransform.gameObject.SetActive(location==null || location.ShowsStoreCounters);
            if (host)
            {
                e.faucetWindow?.rectTransform.gameObject.SetActive(location == null && EmporiumEntry.IsWaterTapUnlocked());
                StoreVendingMachine.Instance.gameObject.SetActive(location == null && e.vendingMachineElement.childItem != null);
                StoreVendingFountain.Instance.gameObject.SetActive(location == null && store.isVendingFountainUnlocked &&
                    e.vendingFountainElement.childItem != null);
            }
            StoreShutterButton.Instance.blockerGameObject.transform.parent.gameObject.SetActive(location==null);
            if(location!=null)
            {
                AccessTools.Method(typeof(MapUIManager),"ShowStage").Invoke(map,new object[]{location});
                AccessTools.Method(typeof(MapUIManager),"OpenLocationPanel").Invoke(map,new object[]{location});
                if(location.UsesAfterhourBag) e.ShowAfterhourInv(); else e.HideAfterhourInv();
                if(location is DrJacksonLocation)
                {
                    AccessTools.Method(typeof(DrJacksonLocation),"EnsureSheetTablet").Invoke(location,null);
                    StoreUIManager.Instance.SetClientPositionToDrJackson(); map.SetCreditDisplayPositionToDrJackson();
                    if (host) ExpeditionCounters?.OpenMerchantPages();
                }
            }
            else { e.HideAfterhourInv(); StoreUIManager.Instance.ResetClientPosition(); map.ResetCreditDisplayPosition(); }
            shownScene=scene; e.Validate();
            // The replica already knows its own location. Use the same local
            // sources as native travel, without running the host's travel rules.
            if (location == null)
            {
                AudioManager.Instance?.Play2("close_door");
                StoreSoundPlayer.Instance?.PlayStoreAmbient();
            }
            else if (!string.IsNullOrEmpty(location.AmbienceId))
                StoreSoundPlayer.Instance?.PlayAmbient(location.AmbienceId);
        }
    }
    internal int GuestScavLeft;
    internal float GuestScavMinor,GuestScavMajor;
}

[HarmonyPatch(typeof(MapUIManager),nameof(MapUIManager.Travel))]
internal static class SharedTravelRequest
{
    private static bool Prefix(AfterhourLocation location)
    {
        if(NativeWorld.NativeTravelExecution) return true;
        var world=NativeGuest.Active ? NativeWorld.Guest : NativeWorld.Host;
        if(world==null) return true; world.ProposeTrip(location?.Id); return false;
    }
}
[HarmonyPatch(typeof(MapUIManager),nameof(MapUIManager.Return))]
internal static class SharedReturnRequest
{
    private static bool Prefix()
    {
        if(NativeWorld.NativeTravelExecution) return true;
        var world=NativeGuest.Active ? NativeWorld.Guest : NativeWorld.Host;
        // A lone host gets the native warning about goods left on the ground.
        // ReturnNow goes through travel validation again when the player confirms.
        if(world?.IndependentTravel == true) { world.RequestIndependentReturn(); return false; }
        if(world==null || world.HostWithoutTravelPartner) return true;
        world.ProposeTrip("return");
        return false;
    }
}
[HarmonyPatch(typeof(MapUIManager),nameof(MapUIManager.ReturnNow))]
internal static class SharedConfirmedReturn
{
    private static bool Prefix()
    {
        if (NativeWorld.NativeTravelExecution) return true;
        var world = NativeGuest.Active ? NativeWorld.Guest : NativeWorld.Host;
        if (world == null) return true;
        if (world.IndependentTravel) world.RequestIndependentReturn();
        else world.ProposeTrip("return");
        return false;
    }
}
[HarmonyPatch(typeof(MapUIManager),nameof(MapUIManager.OpenUI))]
internal static class LocalTransitView
{
    private static bool Prefix(MapUIManager __instance)
    {
        if (!NativeInventoryPilot.HasCampaign && NativeWorld.Host == null && !NativeGuest.Active) return true;
        if (NativeInventoryPilot.ActiveCampaign?.FinishInvitedBackpackSelection() == true) return false;
        // Choosing a route opens a local view. Only confirmed travel runs
        // OnLeaveStore, which clears the counter and fires gameplay hooks.
        TransitUI.Open(__instance.transitPrefab);
        return false;
    }
}
[HarmonyPatch(typeof(MapUIManager),nameof(MapUIManager.CloseUI))]
internal static class CloseLocalTransitView
{
    private static bool Prefix()
    {
        if (NativeInventoryPilot.ActiveCampaign is NativeEffectCampaign campaign)
        {
            if (campaign.Busy) return true;
            if (TransitUI.IsOpen) campaign.WithdrawDeparture();
        }
        else if (NativeWorld.NativeTravelExecution || NativeWorld.Host == null && !NativeGuest.Active)
            return true;
        TransitUI.Close();
        return false;
    }
}
[HarmonyPatch(typeof(MapUIManager),"Update")]
internal static class ReplicaLocationTick
{
    private static bool Prefix()
    {
        if(!NativeGuest.Active && !(NativeInventoryPilot.HasCampaign &&
            (!NativeInventoryPilot.AuthoritativeCampaign || !PlayerStore.HasInstance))) return true;
        if(MapUIManager.Instance.Current?.Id==AfterhourLocation.DUMPING_GROUND) MapUIManager.Instance.UpdateScavUI();
        return false;
    }
}
[HarmonyPatch(typeof(ScavHelper),nameof(ScavHelper.ScavengeDumpingGrounds))]
internal static class ReplicaScavengeRequest
{ private static bool Prefix() { if(!NativeGuest.Active) return NativeShop.Gate?.BlocksWorldCommands != true; NativeWorld.Guest?.RequestScavenge(); return false; } }
[HarmonyPatch(typeof(ScavHelper),nameof(ScavHelper.GetScavTimeLeft))]
internal static class ReplicaScavCount
{ private static bool Prefix(ref int __result) { if(!NativeGuest.Active || NativeWorld.Guest?.Ready!=true || NativeWorld.Guest.HasActorProjection) return true; __result=NativeWorld.Guest.GuestScavLeft; return false; } }
[HarmonyPatch(typeof(ScavHelper),nameof(ScavHelper.GetMinorWoundChance))]
internal static class ReplicaScavMinor
{ private static bool Prefix(ref float __result) { if(!NativeGuest.Active || NativeWorld.Guest?.Ready!=true || NativeWorld.Guest.HasActorProjection) return true; __result=NativeWorld.Guest.GuestScavMinor; return false; } }
[HarmonyPatch(typeof(ScavHelper),nameof(ScavHelper.GetMajorWoundChance))]
internal static class ReplicaScavMajor
{ private static bool Prefix(ref float __result) { if(!NativeGuest.Active || NativeWorld.Guest?.Ready!=true || NativeWorld.Guest.HasActorProjection) return true; __result=NativeWorld.Guest.GuestScavMajor; return false; } }
[HarmonyPatch]
internal static class ReplicaLocationDiscovery
{
    private static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(DrJacksonLocation),nameof(AfterhourLocation.IsDiscovered));
        yield return AccessTools.Method(typeof(DumpingGroundLocation),nameof(AfterhourLocation.IsDiscovered));
        yield return AccessTools.Method(typeof(CommissaryLocation),nameof(AfterhourLocation.IsDiscovered));
    }
    private static bool Prefix(AfterhourLocation __instance,ref bool __result)
    { if(!NativeGuest.Active || NativeWorld.Guest?.IsDiscovered(__instance.Id,out bool value)!=true) return true; __result=value; return false; }
}
