using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using UnityEngine;

// These checks bind the real 101 method bodies and execute the candidate's
// instruction rewrites in .NET. They do not install patches or run Unity.
internal static class Beta101EntryPoints
{
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

    internal static bool IsTargetBuild => typeof(PlayerStore).Module.ModuleVersionId ==
        new Guid("08d70b0d-4e1e-445b-925f-c588438dfaca") || typeof(PlayerStore).Module.ModuleVersionId ==
        new Guid("e3f29508-4345-4959-8823-cc6a2e414030") || typeof(PlayerStore).Module.ModuleVersionId ==
        new Guid("9b338c6b-82bc-46db-a458-3c72e76e2590") || typeof(PlayerStore).Module.ModuleVersionId ==
        new Guid("9a0cb393-3abf-4db7-8770-234a4933cd52");

    private static void VerifyTravelConsent(Type world)
    {
        var instance=RuntimeHelpers.GetUninitializedObject(world);
        var check=world.GetMethod("HasTravelConsent",Any)!;
        bool Allowed(string site,byte actor,int mask)=>
            (bool)check.Invoke(instance,new object[]{site,actor,mask})!;
        world.GetField("host",Any)!.SetValue(instance,true);
        foreach(string site in new[]{"dumping_ground","commissary","dr_jackson","return"})
        {
            var connected=world.GetField("peerConnected",Any)!;
            connected.SetValue(instance,true);
            Require(!Allowed(site,1,1) && !Allowed(site,2,2) && Allowed(site,2,3),
                "A joint journey still requires both connected actors");
            connected.SetValue(instance,false);
            Require(Allowed(site,1,1) && !Allowed(site,2,2),
                "Only the remaining host can travel after a partner disconnect");
            connected.SetValue(instance,true);
            Require(!Allowed(site,1,1),"Reconnecting must restore joint confirmation");
        }
        Console.WriteLine("PASS disconnected host departure and return, reconnect restores joint consent");
    }

    private static void VerifyTransfer(Type storage)
    {
        static JObject Cell(int x) => new JObject {
            ["<minX>k__BackingField"]=x,["<minY>k__BackingField"]=0,["<width>k__BackingField"]=1,
            ["<height>k__BackingField"]=1,["<flipped>k__BackingField"]=false,["<orientation>k__BackingField"]=0,
            ["data"]=new JArray(1) };
        static JObject Node(int uuid,string name,int x,params int[] children) => new JObject {
            ["uuid"]=uuid,["uniqueId"]=uuid+name.Length*100,["identifier"]=name,["itemShape"]=Cell(x),
            ["itemModifiedShape"]=Cell(x),["childItems"]=new JArray(children),
            ["childItemInventoryNode"]=new JArray(children.Select(_=>1)) };
        var image=new JObject { ["saveItems"]=new JArray(Node(0,"save_bag",0,1),Node(1,"book",0)) };
        var carry=new JArray(Node(0,"backpack",7,1),Node(1,"key",0));
        var before=carry.DeepClone();
        var target=Activator.CreateInstance(storage,Any,null,new object[]{image.ToString(),"save_bag",2,1},null);
        bool Add()=>(bool)storage.GetMethod("Add",Any)!.Invoke(target,new object[]{carry})!;
        string Save()=>(string)storage.GetMethod("Encode",Any)!.Invoke(target,null)!;
        Require(Add(),"fits last available cell");
        var copy=Save();
        var nodes=JObject.Parse(copy)["saveItems"]!;
        Require(nodes.Count()==4 && (int)nodes[0]!["childItems"]![1]! == 2 &&
            (int)nodes[2]!["childItems"]![0]! == 3 && (int)nodes[2]!["itemModifiedShape"]!["<minX>k__BackingField"]! == 1 &&
            (int)nodes[3]!["uniqueId"]! == 301,"remap only local item IDs and move bag, preserving its child");
        Require(!Add() && Save()==copy && JToken.DeepEquals(carry,before),"full grid never overwrites items or mutates source");
        Console.WriteLine("PASS 101 solo transfer: nested bag, UUID collisions, last free cell and full grid");
    }

    internal static int Run(string[] args)
    {
        if (args.Length != 1 || !File.Exists(args[0]))
            throw new ArgumentException("Pass the freshly built ProbablyCoop DLL.");
        var mod = Assembly.LoadFrom(Path.GetFullPath(args[0]));
        Type TypeOf(string name) => mod.GetType("ProbablyCoop." + name, throwOnError: true)!;
        var stash = typeof(PlayerStore).Assembly.GetType("HiddenStashHelper", throwOnError: true)!;
        Beta101CaptureLifetime.Run(TypeOf("NativeWorld"), TypeOf("NativeModelContext"));
        if (typeof(PlayerStore).Module.ModuleVersionId == new Guid("9a0cb393-3abf-4db7-8770-234a4933cd52"))
        {
            var world = TypeOf("NativeWorld");
            var autosave = typeof(PlayerStore).Assembly.GetType("AutosaveHelper", true)!;
            var ctor = world.GetConstructor(Any, null, new[] { typeof(bool) }, null)!;
            Require(Count(PatchProcessor.GetOriginalInstructions(ctor), Method(autosave, "SetModBlock")) == 1,
                "cooperative sessions must block standalone autosaves");
            Require(Count(PatchProcessor.GetOriginalInstructions(Method(world, "Close")), Method(world, "CloseSession")) == 1 &&
                    Count(PatchProcessor.GetOriginalInstructions(Method(world, "CloseSession")), Method(autosave, "ClearModBlock")) == 1,
                "leaving co-op must release the original autosave gate");
            Require(Count(PatchProcessor.GetOriginalInstructions(Method(autosave, "GetBlockReason")), Method(autosave, "GetUnsettledReason")) == 1,
                "automatic saves no longer consult the unsettled state");
            foreach (var path in new[] { "GetManualSaveBlockReason", "GetUnsettledReason" })
                Require(Count(PatchProcessor.GetOriginalInstructions(Method(autosave, path)), Method(autosave, "FindUnsettledReason")) == 1,
                    "native save entry no longer shares the cooperative guard: " + path);
            var nativeCustomer = (StoreClient)RuntimeHelpers.GetUninitializedObject(typeof(StoreClient));
            var donation = typeof(StoreClient).GetField("donatedValueFunc", Any)!;
            var capture = Method(world, "CaptureClient");
            var restore = Method(world, "RestoreClient");
            int totalDonated = 150;
            donation.SetValue(nativeCustomer, (Func<int>)(() => totalDonated));
            var first = (JObject)capture.Invoke(null, new object[] { nativeCustomer })!;
            var replica = RuntimeHelpers.GetUninitializedObject(typeof(StoreClient));
            restore.Invoke(null, new object[] { first, false, replica, null });
            Require(((Func<int>)donation.GetValue(replica)!)() == 150, "missing first donation total");
            totalDonated = 400;
            Require(((Func<int>)donation.GetValue(replica)!)() == 150, "replica must use the captured total");
            var onlyDonation = new HashSet<string> { "donatedValue" };
            var update = capture.Invoke(null, new object[] { nativeCustomer });
            restore.Invoke(null, new object[] { update, false, replica, onlyDonation });
            Require(((Func<int>)donation.GetValue(replica)!)() == 400, "missing updated donation total");
            donation.SetValue(nativeCustomer, null);
            var ordinaryGuest = capture.Invoke(null, new object[] { nativeCustomer });
            restore.Invoke(null, new object[] { ordinaryGuest, false, replica, onlyDonation });
            Require(donation.GetValue(replica) == null, "donation callback leaked to an ordinary customer");
            Console.WriteLine("PASS 102 donated total and incremental refresh without executing the host callback on the guest");
            Console.WriteLine("PASS 102 native manual and automatic save gate wiring and co-op cleanup");
        }
        VerifyTravelConsent(TypeOf("NativeWorld"));
        VerifyTransfer(TypeOf("NativeCoopSaveRecovery+Storage"));
        var opening = TypeOf("NativeOpening");
        var kit = Method(typeof(NewGameData), "GiveScenarioKit");
        var perks = Method(typeof(NewGameData), "GivePerkStartingItems");
        var initial = Method(typeof(NewGameData), nameof(NewGameData.HandleInitialItem));
        var kitRoute = Rewrite(TypeOf("NativeOpening+NativeItems"), "Transpiler", initial);
        Require(Count(kitRoute, kit) == 0 && Count(kitRoute, perks) == 1, "one native perk award");
        InOrder(kitRoute, Method(opening, "GiveBetaScenarioKits"), perks);
        InOrder(PatchProcessor.GetOriginalInstructions(perks), Method(typeof(ModHook), "FireOnNewGameStarted"));
        Console.WriteLine("PASS 101 dual opening connects the complete kit before the single native perk award");

        var night = TypeOf("NativeActorNightIntegration");
        var nightItems = Method(typeof(PlayerStore), "FindAllNightItems");
        var endNight = Rewrite(TypeOf("NativeActorNightIntegration+NightBoundary"), "Transpiler",
            Method(typeof(PlayerStore), nameof(PlayerStore.EndNight)));
        Require(Count(endNight, nightItems) == 3, "three original nightly item passes");
        Require(Count(endNight, Method(night, "AgoraphobiaLogs")) == 1 && Count(endNight, Method(night, "SleepBoth")) == 1,
            "one cooperative invocation for each personal night path");
        var owned = TypeOf("NativeActorNightIntegration+NightOwnedEnumeration");
        foreach (var source in new[] { nightItems, Method(typeof(MachineFridge), "ColdPassItems") })
        {
            var code = Rewrite(owned, "Transpiler", source);
            InOrder(code, Method(night, "NightOwnedItems"), Method(stash, "GetParkedItems"));
        }
        Console.WriteLine("PASS 101 nightly machine passes preserve parked stash and add carried inventory");
        Beta101NightEating.Run(mod);

        var persistence = TypeOf("NativeActorPersistence");
        var save = Rewrite(persistence, "InsertCapture", Method(typeof(PlayerStore), nameof(PlayerStore.SaveGame)));
        InOrder(save, Method(persistence, "CaptureAfterFeatureReset"), Method(stash, "ParkForSave"),
            Method(stash, "RestoreAfterSave"));
        var load = Rewrite(persistence, "ReplaceLoadEnumeration", Method(typeof(PlayerStore), nameof(PlayerStore.LoadGame)));
        InOrder(load, Method(persistence, "ExposeLoadedOpening"), Method(persistence, "HydrateAndGetItems"),
            Method(stash, "GetParkedItems"));
        CheckDecodedCarry(persistence, TypeOf("NativeActorPersistence+DecodeBoundary"), TypeOf("NativeActorPersistence+DecodeAttempt"));
        var durabilityTooltip = TypeOf("NativeActorPersistence+DurabilityTooltip");
        var discover = Method(durabilityTooltip, "IsDiscovered");
        var tooltip = Rewrite(durabilityTooltip, "Transpiler", Method(typeof(DurabilityHelper), nameof(DurabilityHelper.CreateIngotTooltip)));
        Require(Count(tooltip, discover) == 1 && (bool)discover.Invoke(null, new object[] { null }) == false,
            "native durability tooltip omits an absent feature without throwing");
        var transition = Method(TypeOf("NativeActorNightIntegration+TransitionBoundary"), "TargetMethod")
            .Invoke(null, null) as MethodBase ?? throw new InvalidOperationException("Missing native night transition");
        InOrder(PatchProcessor.GetOriginalInstructions(transition), Method(typeof(PlayerStore), nameof(PlayerStore.EndNight)),
            Method(typeof(PlayerStore), nameof(PlayerStore.BeginDay)), Method(typeof(PlayerStore), nameof(PlayerStore.SaveGame)));
        Console.WriteLine("PASS 101 cooperative checkpoint hooks keep original load, stash and night transition ordering");

        var outing = TypeOf("NativeOutingDayRules");
        var lateOpening = TypeOf("NativeOutingDayRules+SharedLateOpening");
        foreach (var target in new[] {
            Method(typeof(PlayerStore), nameof(PlayerStore.HandleAfterhourDebuff)),
            Method(typeof(StoreClientManager), nameof(StoreClientManager.GetNormalCustomerCount))
        })
        {
            var code = Rewrite(lateOpening, "Transpiler", target);
            Require(Count(code, Method(outing, "HasLateOpeningPenalty")) == 1, "one shared late-opening decision");
        }
        Console.WriteLine("PASS 101 both late-opening paths consult a single cooperative decision");

        CheckStashReturn(TypeOf("NativeActorTravelReturn"), TypeOf("NativeWorld"), stash);
        var summaryClock=Rewrite(TypeOf("NativeEndingSummaryClock"), "Transpiler", Method(typeof(RunSummaryUI), "PlayTimeText"));
        Require(Count(summaryClock,Method(TypeOf("NativeWorld"),"EndingSummarySeconds"))==1,
            "original ending summary draws the shared ending clock anchor");
        CheckCaptureTargets(TypeOf("NativeInventoryCaptureContract"), TypeOf("NativeCaptureMutationHooks"));
        CheckMerchantStock(TypeOf("NativeExpeditionCounters"), TypeOf("NativeExpeditionCounters+StockPages"));
        CheckSpecialistCareer(TypeOf("NativeSpecialist"), TypeOf("NativeSpecialist+ExchangeProfession"), opening);
        Beta101TradeProof.Run(TypeOf("NativeWorld"));
        CheckForcedDayQuote(TypeOf("NativeShop"));
        CheckLocalEventPricing(TypeOf("NativeWorld"));
        return 0;
    }

    private static void CheckForcedDayQuote(Type shop)
    {
        var native = PatchProcessor.GetOriginalInstructions(Method(typeof(EndOfDayUIManager), nameof(EndOfDayUIManager.InitUI)));
        var refresh = Method(shop, "RefreshNativeNightQuote");
        var candidate = PatchProcessor.GetOriginalInstructions(refresh);
        var debris = Method(typeof(StoreService), nameof(StoreService.GetDebrisRemovalService));
        var converter = Method(typeof(StoreService), nameof(StoreService.GetCurrentConverterService));
        var update = Method(typeof(StoreService), nameof(StoreService.UpdateCost));
        InOrder(native, debris, update, converter, update);
        InOrder(candidate, debris, update, converter, update);
        Require(Count(candidate, update) == 2, "forced day refreshes exactly the two native tablet costs");

        var check = Method(shop, "CheckNightPlan");
        var plan = PatchProcessor.GetOriginalInstructions(check);
        var refreshAt = plan.FindIndex(row => row.Calls(refresh));
        var cost = typeof(StoreService).GetField(nameof(StoreService.cost), Any)!;
        Require(refreshAt >= 0 && plan.FindIndex(row => row.LoadsField(cost)) > refreshAt,
            "the forced quotation refresh precedes the funds test");
        var blocker = shop.GetNestedType("NightBlocker", Any)!.MakeByRefType();
        var settle = shop.GetMethod("StartDay", Any, null, new[] { typeof(bool), blocker }, null)!;
        InOrder(PatchProcessor.GetOriginalInstructions(settle), check, check,
            Method(typeof(EndOfDayUIManager), nameof(EndOfDayUIManager.OnEndDayButtonClick)));
        Console.WriteLine("PASS 101 forced settlement refreshes the two original tablet costs before admission and commit");
    }

    private static void CheckLocalEventPricing(Type world)
    {
        var manager = (StoreEventManager)RuntimeHelpers.GetUninitializedObject(typeof(StoreEventManager));
        manager.eventTracker = new Dictionary<string, int> { ["special_stock"] = 3 };
        manager.futurEventsDay = new List<int> { 8 };
        var frame = typeof(StoreEventManager).GetField("pricingEventsFrame", Any)!;
        var version = typeof(StoreEventManager).GetField("pricingEventsVersion", Any)!;
        var activeVersion = typeof(StoreEventManager).GetField("activeEventsVersion", Any)!;
        var cached = typeof(StoreEventManager).GetField("pricingEvents", Any)!;
        frame.SetValue(manager, 89);
        version.SetValue(manager, 7);
        activeVersion.SetValue(manager, 7);
        cached.SetValue(manager, new List<StoreEvent>());

        var fields = (FieldInfo[])world.GetField("EventManagerFields", Any)!.GetValue(null)!;
        var capture = Method(world, "CaptureEventManagerField");
        var payload = new JObject(fields.Select(field =>
            new JProperty(field.Name, JToken.FromObject(capture.Invoke(null, new object[] { field, manager })!))));
        Require((int)payload[frame.Name]! == -1 && (int)payload[version.Name]! == -1 &&
            (int)payload[activeVersion.Name]! == 0 && (int)payload["eventTracker"]!["special_stock"]! == 3,
            "the contract retains its keys and schedule without transmitting local counters");
        var skip = (Predicate<FieldInfo>)Method(world, "IsLocalEventPriceCache").CreateDelegate(typeof(Predicate<FieldInfo>));
        Method(world, "ReadBusinessFields").Invoke(null, new object[] { manager, fields, payload, skip });
        Require((int)frame.GetValue(manager)! == 89 && (int)version.GetValue(manager)! == 7 &&
            (int)activeVersion.GetValue(manager)! == 7, "incoming fields do not overwrite local cache bookkeeping");
        var events = new List<StoreEvent> { (StoreEvent)RuntimeHelpers.GetUninitializedObject(typeof(StoreEvent)) };
        Method(world, "ReplaceActiveStoreEvents").Invoke(null, new object[] { manager, events });
        Require(cached.GetValue(manager) == null && ReferenceEquals(events,
            typeof(StoreEventManager).GetField("activeEvents", Any)!.GetValue(manager)),
            "applying new active events invalidates the stale price cache");
        Console.WriteLine("PASS 101 replicated events clear stale pricing while local frame counters stay off the changing snapshot");
    }

    private static void CheckSpecialistCareer(Type specialist, Type exchange, Type opening)
    {
        var source = typeof(SpecialistHelper);
        var targetMethods = (IEnumerable<MethodBase>)Method(exchange, "TargetMethods").Invoke(null, null)!;
        var career = Method(specialist, "ExchangeCareer");
        Require(targetMethods.Select(target => target.Name).SequenceEqual(new[]
        {
            "IsUpgradeHidden", "CanUseExchange", "IsClientBlocked"
        }), "all three direct fence checks use the cooperative specialty");
        foreach (var target in targetMethods)
        {
            var body = Rewrite(exchange, "Transpiler", target);
            Require(Count(body, career) == 1, "each exchange rule consults the shop's paired careers");
        }
        InOrder(PatchProcessor.GetOriginalInstructions(career), Method(opening, "UsesCareer"));
        InOrder(PatchProcessor.GetOriginalInstructions(Method(source, "IsOwnGroup")), Method(source, "IsProfession"));
        Console.WriteLine("PASS 101 specialist prices and exchange checks use both careers through the native query paths");
    }

    private sealed class CarryDisposeProbe : GameItem
    {
        internal int Disposals;
        internal CarryDisposeProbe() : base("qa_dispose_probe") { }
        public override void Destroy() => Disposals++;
        public override void Validate() { }
    }

    private static void CheckDecodedCarry(Type persistence, Type patch, Type attempt)
    {
        var original = Method(typeof(PlayerStore), nameof(PlayerStore.DecodeSaveItem));
        var cleanup = Method(persistence, "DisposeBetaDecodeCarrier");
        var vanillaStep = Method(typeof(PlayerStore), "GuardedLoadStep");
        Require(Count(PatchProcessor.GetOriginalInstructions(original), vanillaStep) == 1,
            "the native decoder has one guarded cleanup");
        var code = Rewrite(patch, "Transpiler", original);
        Require(Count(code, vanillaStep) == 0 && Count(code, cleanup) == 1, "only the decoder cleanup is redirected");
        InOrder(code, Method(persistence, "DecodeNodes"), Method(persistence, "DecodedChildren"), cleanup);

        var carry = (CarryDisposeProbe)RuntimeHelpers.GetUninitializedObject(typeof(CarryDisposeProbe));
        var carrier = (CarryDisposeProbe)RuntimeHelpers.GetUninitializedObject(typeof(CarryDisposeProbe));
        var current = persistence.GetField("decoding", Any)!;
        var transaction = Activator.CreateInstance(attempt, nonPublic: true)!;
        attempt.GetField("Root", Any)!.SetValue(transaction, carry);
        void Dispose(CarryDisposeProbe item) => cleanup.Invoke(null, new object[] { "destroy decode carrier", (Action)item.Destroy });
        current.SetValue(null, transaction);
        try
        {
            Dispose(carry);
            Dispose(carrier);
            Require(carry.Disposals == 0 && carrier.Disposals == 1, "decoder retains only the active carry root");
        }
        finally { current.SetValue(null, null); }
        Dispose(carry);
        Require(carry.Disposals == 1, "ordinary native decoder cleanup still disposes its temporary object");
        Console.WriteLine("PASS 101 native load cleanup keeps the restored carry root alive and still destroys ordinary temporary carriers");
    }

    private static void CheckMerchantStock(Type counters, Type stockPages)
    {
        var original = PatchProcessor.GetOriginalInstructions(Method(typeof(DrJacksonLocation), nameof(DrJacksonLocation.Arrive)));
        var candidate = PatchProcessor.GetOriginalInstructions(Method(counters, "StockMerchant"));
        var expand = Method(typeof(EmporiumEntry), nameof(EmporiumEntry.ExpandFrontCounterGrid));
        var begin = Method(typeof(StockPageHelper), nameof(StockPageHelper.BeginStockingAhead));
        var end = Method(typeof(StockPageHelper), nameof(StockPageHelper.EndStockingAhead));
        var adopt = Method(typeof(StockPageHelper), nameof(StockPageHelper.AdoptPages));
        foreach (var placement in new[] { nameof(StoreClientList.PlaceInventorInventory), nameof(StoreClientList.PlaceInventorSpecialStock) })
        {
            var place = Method(typeof(StoreClientList), placement);
            InOrder(original, expand, Method(typeof(EmporiumEntry), nameof(EmporiumEntry.FitExpandedFrontCounterAboveBag)), begin, place, end, adopt);
            InOrder(candidate, expand, Method(counters, "FitMerchantCounterAboveBag"), begin, place, end, adopt);
        }

        var fit = Method(counters, "MerchantCounterRows");
        int Fit(Vector2 start, Vector2 bag) => (int)fit.Invoke(null, new object[] { 21, 20, start, 280, 16, bag, 250 })!;
        var frontPosition = new Vector2(450, -50);
        Require(Fit(frontPosition, new Vector2(200, -350)) == 21, "a bag next to the counter does not shrink the grid");
        Require(Fit(frontPosition, new Vector2(300, -350)) == 14, "an overlapping bag fits precisely below the counter");
        Require(Fit(frontPosition, new Vector2(300, -220)) == 10, "the native minimum counter height is retained");
        Require(Fit(frontPosition, new Vector2(300, -540)) == 21, "fitting never makes the native counter larger");

        var helper = typeof(StockPageHelper);
        var pool = ModReflect.GetStatic<List<GameGridInventory>>(helper, "pool");
        var pages = ModReflect.GetStatic<List<GameGridInventory>>(helper, "pages");
        var jackson = (StoreClient)RuntimeHelpers.GetUninitializedObject(typeof(StoreClient));
        var shopCustomer = (StoreClient)RuntimeHelpers.GetUninitializedObject(typeof(StoreClient));
        var jacksonPage = (GameGridInventory)RuntimeHelpers.GetUninitializedObject(typeof(GameGridInventory));
        var shopPage = (GameGridInventory)RuntimeHelpers.GetUninitializedObject(typeof(GameGridInventory));
        object Capture() => Activator.CreateInstance(stockPages, nonPublic: true)!;
        var restore = Method(stockPages, "Restore");
        void Restore(object state) => restore.Invoke(null, new[] { state });
        var previous = Capture();
        try
        {
            Restore(null);
            pool.Add(jacksonPage);
            pages.Add(jacksonPage);
            ModReflect.SetStatic(helper, "client", jackson);
            var merchant = Capture();
            Restore(null);
            pool.Add(shopPage);
            pages.Add(shopPage);
            ModReflect.SetStatic(helper, "client", shopCustomer);
            var shop = Capture();

            Restore(merchant);
            Require(pages.SequenceEqual(new[] { jacksonPage }) && pool.SequenceEqual(pages) &&
                ReferenceEquals(jackson, ModReflect.GetStatic<StoreClient>(helper, "client")), "the parked pages follow Jackson's blueprint");
            Restore(shop);
            Require(pages.SequenceEqual(new[] { shopPage }) && pool.SequenceEqual(pages) &&
                ReferenceEquals(shopCustomer, ModReflect.GetStatic<StoreClient>(helper, "client")), "the unrelated shop customer's pages are independent");
        }
        finally { Restore(previous); }
        Console.WriteLine("PASS 101 engineering stock follows native stocking order, fit and per-client parked pages");
    }

    private static void CheckCaptureTargets(Type contract, Type hooks)
    {
        var removal = Method(typeof(GameItem), "RemoveRestrictedFeature");
        var targets = (MethodBase[])Method(contract, "ResolveMethods").Invoke(null, null)!;
        var installedTargets = (IEnumerable<MethodBase>)Method(hooks, "TargetMethods").Invoke(null, null)!;
        const int expectedTargetCount = 454;
        Require(targets.Length == expectedTargetCount && targets.Distinct().Count() == expectedTargetCount && targets.SequenceEqual(installedTargets),
            "all audited 101 mutation methods are selected as patch targets");
        Require(targets.Contains(removal), "direct restricted pricing feature removal invalidates captured stock");
        var progressMutators = new[] { "SetValue", "SetColor", "SetWidth", "set_fillWidth", "ResizePixels" };
        Require(progressMutators.All(name => targets.Any(method => method.DeclaringType == typeof(MachineryProgressBar) && method.Name == name)),
            "all five native progress-bar changes invalidate their captured stock");

        var item = (GameItem)RuntimeHelpers.GetUninitializedObject(typeof(GameItemElement));
        var ordinary = new ItemFeature { category = "ordinary" };
        item.itemFeatures = new List<ItemFeature> { ordinary, new ItemFeature { category = "restritedMarkUp" } };
        removal.Invoke(item, null);
        Require(item.itemFeatures.Count == 1 && ReferenceEquals(item.itemFeatures[0], ordinary),
            "the 101 native removal updates the serialized feature list without replacing the item");
        Console.WriteLine($"PASS 101 capture selects {expectedTargetCount} mutation hooks, including restricted feature removal and native progress bars");
    }

    private static void CheckStashReturn(Type travel, Type world, Type stash)
    {
        var ground = (GameGridInventory)RuntimeHelpers.GetUninitializedObject(typeof(GameGridInventory));
        var items = new List<GameItem>();
        typeof(GameGridInventory).GetField("items", Any)!.SetValue(ground, items);
        GameItem Item(string identifier)
        {
            var item = (GameItem)RuntimeHelpers.GetUninitializedObject(typeof(GameItemElement));
            item.identifier = identifier;
            item.modifiedState = new TagSystem();
            return item;
        }
        var hiddenStash = Item("dumping_ground_stash");
        hiddenStash.modifiedState.EnableTag("HIDDEN_STASH_TAG");
        var looseItem = Item("nuclear_waste");
        var needsConsent = Method(travel, "HasLooseGroundItems");
        bool HasLooseItems() => (bool)needsConsent.Invoke(null, new object[] { ground })!;
        Require(!HasLooseItems(), "empty ground does not block return");
        items.Add(hiddenStash);
        Require(!HasLooseItems(), "a stash by itself does not block return");
        items.Add(looseItem);
        Require(HasLooseItems(), "loose loot still requires confirmation");

        InOrder(PatchProcessor.GetOriginalInstructions(Method(world, "ReturnIndependent")), needsConsent,
            Method(travel, "ClearGround"));
        InOrder(PatchProcessor.GetOriginalInstructions(Method(world, "PrepareOfflinePartnerReturn")), needsConsent);
        InOrder(PatchProcessor.GetOriginalInstructions(Method(travel, "ClearGround")),
            Method(travel, "ParkPersistentStash"), Method(typeof(GameInventory), nameof(GameInventory.Expel)));
        InOrder(PatchProcessor.GetOriginalInstructions(Method(travel, "ParkPersistentStash")), Method(stash, "Park"));
        Console.WriteLine("PASS 101 stash-only ground requires no discard warning on ordinary return or offline recall; stash parks before clearing");
    }

    private static MethodInfo Method(Type owner, string name) => owner.GetMethods(Any).Single(m => m.Name == name);

    private static List<CodeInstruction> Rewrite(Type patch, string name, MethodBase original)
    {
        var method = Method(patch, name);
        var body = PatchProcessor.GetOriginalInstructions(original);
        object[] arguments = method.GetParameters().Length == 1 ? new object[] { body } : new object[] { body, original };
        return ((IEnumerable<CodeInstruction>)method.Invoke(null, arguments)!).ToList();
    }

    private static int Count(List<CodeInstruction> code, MethodInfo method) => code.Count(row => row.Calls(method));

    private static void InOrder(List<CodeInstruction> code, params MethodInfo[] methods)
    {
        int index = -1;
        foreach (var method in methods)
        {
            index = code.FindIndex(index + 1, row => row.Calls(method));
            Require(index >= 0, "Missing or misordered call: " + method.Name);
        }
    }

    private static void Require(bool condition, string reason)
    {
        if (!condition) throw new InvalidOperationException(reason);
    }
}
