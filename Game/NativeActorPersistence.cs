using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace ProbablyCoop;

// Only the original native SaveGame writes a slot. Our one capture is inserted
// after its feature-list reset, before inventory encoding and before its IO
// retry/catch block. A successful native return alone is not a save receipt.
internal static class NativeActorPersistence
{
    private static readonly NativeActorInventory.CarrySlot[] Places = {
        NativeActorInventory.CarrySlot.LeftPocket, NativeActorInventory.CarrySlot.RightPocket,
        NativeActorInventory.CarrySlot.Backpack
    };
    private static readonly string[] Names = { "pocket-left", "pocket-right", "backpack" };
    [ThreadStatic] private static SaveAttempt saving;
    [ThreadStatic] private static LoadAttempt loading;
    [ThreadStatic] private static DecodeAttempt decoding;

    private sealed class SaveAttempt : IDisposable
    {
        internal readonly NativeActorSession Session;
        internal NativeActorCheckpoint.Pending Pending;
        internal bool Verified;
        internal SaveAttempt(NativeActorSession session) { Session = session; }
        public void Dispose() { Pending?.Dispose(); if (ReferenceEquals(saving, this)) saving = null; }
    }
    private sealed class LoadAttempt
    {
        internal PlayerStore Store;
        internal NativeActorCheckpoint.Envelope Envelope;
        internal bool OpeningReady;
        internal bool Hydrated;
        internal List<GameItem> WaterFilters;
        internal NativePerformance.CheckpointScope Timing;
    }
    private sealed class DecodeAttempt { internal GameItem Root; }

    internal static PlayerStore LoadedOpeningStore => loading is { OpeningReady: true } attempt ? attempt.Store : null;
    internal static (PlayerStore Store, string Error)? FailedWorldLoad { get; private set; }
    internal static void ClearWorldLoadError() => FailedWorldLoad = null;

    [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.SaveGame))]
    private static class SaveBoundary
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(PlayerStore __instance, out SaveAttempt __state)
        {
            __state = null;
            if (NativeGuest.Active || !(CoopRun.IsCreating(__instance) || CoopRun.IsRegistered(__instance))) return;
            if (NativeShop.HasMutationFault(__instance))
                throw new InvalidOperationException("Cannot overwrite a verified cooperative save while a shared mutation is unresolved.");
            if (saving != null) throw new InvalidOperationException("Nested cooperative native save.");
            var session = CoopRun.IsCreating(__instance) ? NativeActorSession.EnsureCreating(__instance) : NativeActorSession.EnsureForExisting(__instance);
            if (!session.CanCommit) throw new InvalidOperationException("Cannot save while cooperative actions, holds, hydration or night are unsettled.");
            __state = saving = new SaveAttempt(session);
        }
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> source) => InsertCapture(source);
        [HarmonyPriority(Priority.First)]
        private static void Postfix(PlayerStore __instance, SaveAttempt __state)
        {
            if (__state != null && !VerifyObservedSave(__instance, StoreStation.Instance.dayCounter))
                throw new IOException("Native save returned without a matching cooperative checkpoint.");
        }
        private static Exception Finalizer(SaveAttempt __state, Exception __exception)
        {
            if (__state == null) return __exception;
            if (__exception != null) __state.Session.MarkFault(__exception);
            __state.Dispose();
            return __exception;
        }
    }

    [HarmonyPatch(typeof(SaveFiles), nameof(SaveFiles.RotateIntoHistory))]
    private static class PreserveVerifiedHistory
    {
        private static bool Prepare() => NativePlatform.SupportsAuthorityContract &&
            (NativePlatform.IsAudited101Runtime ||
                NativePlatform.MatchesActorModule(typeof(SaveFiles).Module, NativeActorCarryAccess.ExpectedMvid));

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> source)
        {
            var code = source.ToList();
            var limit = AccessTools.PropertyGetter(typeof(EmporiumOption), nameof(EmporiumOption.SaveHistoryDays));
            int getter = Enumerable.Range(0, code.Count).Single(index => code[index].Calls(limit));
            code.InsertRange(getter + 1, new[] {
                new CodeInstruction(OpCodes.Ldarg_0),
                new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(PreserveVerifiedHistory), nameof(IncludePrevious)))
            });
            return code;
        }

        // Native rotation trims to limit minus one before the new write begins.
        // Keep the last verified image even when the player's limit is one.
        private static int IncludePrevious(int limit, int slot) => limit < 2 &&
            saving?.Session is { VerifiedCheckpoint: { } checkpoint } session &&
            checkpoint.Slot == slot && session.NativeSaveSlot == slot && session.Store.saveSlotId == slot ? 2 : limit;
    }

    internal static IEnumerable<CodeInstruction> InsertCapture(IEnumerable<CodeInstruction> source)
    {
        var code = source.ToList();
        var featureField = AccessTools.Field(typeof(PlayerStore), nameof(PlayerStore.savedItemFeatureList));
        var locations = code.Select((value, index) => (value, index)).Where(pair =>
            pair.value.opcode == OpCodes.Stfld && Equals(pair.value.operand, featureField)).ToArray();
        if (locations.Length != 1) throw new InvalidOperationException("Native save feature reset boundary changed.");
        code.InsertRange(locations[0].index + 1, new[] {
            new CodeInstruction(OpCodes.Ldarg_0),
            new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(NativeActorPersistence), nameof(CaptureAfterFeatureReset)))
        });
        return code;
    }

    private static void CaptureAfterFeatureReset(PlayerStore store)
    {
        var attempt = saving;
        if (attempt == null) return;
        if (!ReferenceEquals(attempt.Session.Store, store) || attempt.Pending != null || !attempt.Session.CanCommit)
            throw new InvalidOperationException("Cooperative save capture was repeated or is no longer settled.");
        var session = attempt.Session;
        if (NativeInventoryPilot.AuthoritativeCampaign &&
            store.modData.TryGetValue(NativeEffectCampaign.SaveKey, out var schema) && schema == NativeEffectCampaign.SaveSchema)
            NativeInventoryPilot.ActiveCampaign.StoreIdentityWatermarks(store);
        var carried = new HashSet<GameItem>(session.Carry.GetAllCarriedItems());
        var shared = SharedSaveItems(session.Carry.Source).Where(item => item != null && !carried.Contains(item) && item.uniqueId > 0)
            .Select(item => item.uniqueId).ToArray();
        var roots = new JArray();
        var selected = new JArray();
        for (int actor = 0; actor < 2; actor++)
        {
            var slot = (NativeActorRun.Slot)actor;
            for (int place = 0; place < Places.Length; place++)
            {
                var inventory = session.Carry.Get(slot, Places[place]);
                var item = inventory.childItem;
                if (item != null && !ReferenceEquals(item.parentInventory, inventory))
                    throw new InvalidOperationException("Carried root is not owned by its native slot.");
                JToken save = item == null ? JValue.CreateNull() : JObject.Parse(store.EncodeItem(item));
                roots.Add(new JObject { ["key"] = "actor/" + actor + "/" + Names[place], ["save"] = save });
            }
            var backpack = session.Carry.Selected(slot);
            selected.Add(backpack == null ? JValue.CreateNull() : new JValue(backpack.uniqueId));
        }
        var partnerSetup = NativeActorCheckpoint.ReadPartnerSetup(store.modData);
        ValidatePartnerSetup(partnerSetup, session.Run.Run);
        var value = NativeActorCheckpoint.Create(session.Run.Run, store.saveSlotId, StoreStation.Instance.dayCounter,
            session.Run.CapturePersonalCheckpoint(), roots, selected, shared, partnerSetup,
            NativeActorCheckpoint.ReadOpeningMods(store.modData), session.PartnerNightEatingBalance);
        attempt.Pending = new NativeActorCheckpoint.Pending(store, value.Day, value, () =>
            ReferenceEquals(NativeActorSession.Current, session) && session.CanCommit &&
            (CoopRun.IsCreating(store) || CoopRun.IsRegistered(store)) && StoreStation.Instance.dayCounter == value.Day);
    }

    internal static IEnumerable<GameItem> SharedSaveItems(EmporiumEntry entry)
    {
        var main = entry.GetAllItems();
        // The original save separately encodes the native holder. Do not
        // include the parked stash in gameplay queries or its normal projection.
        return NativePlatform.IsAudited101Runtime ? main.Concat(ParkedStashItems()) : main;
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static List<GameItem> ParkedStashItems() => HiddenStashHelper.GetParkedItems();

    // Called by both the native SaveGame postfix and the existing night receipt
    // gate. The pending write is read back exactly once regardless of patch order.
    internal static bool VerifyObservedSave(PlayerStore store, int day)
    {
        var session = NativeActorSession.Current;
        if (session == null || !ReferenceEquals(session.Store, store) || session.Faulted || session.Terminal) return false;
        var attempt = saving;
        if (attempt != null && ReferenceEquals(attempt.Session, session))
        {
            if (attempt.Pending == null) return false;
            if (!attempt.Verified)
            {
                attempt.Pending.VerifyWritten();
                session.SetVerified(attempt.Pending.Expected);
                attempt.Verified = true;
            }
        }
        return session.VerifiedCheckpoint != null && session.VerifiedCheckpoint.Day == day &&
            session.VerifiedCheckpoint.Slot == store.saveSlotId && session.VerifiedCheckpoint.Run == session.Run.Run;
    }

    [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.LoadGame))]
    private static class LoadBoundary
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(PlayerStore __instance, out LoadAttempt __state)
        {
            __state = null;
            ClearWorldLoadError();
            var data=NewGameData.Instance;
            var prepared=CoopRun.TakePreparedResume(data);
            if (NativeGuest.Active || data == null) return;
            int slot = data.saveSlot;
            var registered = CoopRun.RegisteredRunsAtSlot(slot);
            if (loading != null) throw new InvalidOperationException("Nested cooperative native load.");
            NativeActorCheckpoint.Envelope value;
            using (prepared == null ? default : NativePerformance.MeasureCheckpoint("native_preflight"))
                value = ReadLoadEnvelope(SaveFiles.ResolveLoadFile(data), slot, registered, prepared);
            if (value == null) return; // Rev12 repair or rediscovery may reuse the numeric slot.
            ValidatePartnerSetup(value.PartnerSetup, value.Run);
            NativeActorSession.Current?.Dispose();
            __state = loading = new LoadAttempt { Store = __instance, Envelope = value,
                Timing = NativePerformance.MeasureCheckpoint("native_load") };
        }
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> source) => ReplaceLoadEnumeration(source);
        private static void Postfix(LoadAttempt __state)
        {
            if (__state == null) return;
            if (!__state.Hydrated || NativeActorSession.Current is not { } session)
                throw new InvalidOperationException("Native load missed actor hydration.");
            if (__state.WaterFilters != null)
            {
                int restored = 0;
                foreach (var filter in __state.WaterFilters)
                    if (RestoreFilterDurability(filter)) restored++;
                if (restored > 0) Debug.Log($"[probably_coop] Restored saved durability on {restored} water filter(s).");
            }
            NativeSharedPerkEvents.RestoreMissedCommissaryIntroduction(session);
        }
        private static Exception Finalizer(LoadAttempt __state, Exception __exception)
        {
            if (__state == null) return __exception;
            __state.Timing.Dispose();
            if (__exception != null)
            {
                FailedWorldLoad = (__state.Store, __exception.GetType().Name);
                NativeActorSession.Current?.MarkFault(__exception);
            }
            if (ReferenceEquals(loading, __state)) loading = null;
            return __exception;
        }
    }

    internal static IEnumerable<CodeInstruction> ReplaceLoadEnumeration(IEnumerable<CodeInstruction> source)
    {
        var code = ReplaceOne(source, AccessTools.Method(typeof(EmporiumEntry), nameof(EmporiumEntry.GetAllItems)),
            AccessTools.Method(typeof(NativeActorPersistence), nameof(HydrateAndGetItems)), "native feature restoration").ToList();
        var firstAfterLoad = AccessTools.Method(typeof(StoreService), nameof(StoreService.HealIntroducedAfterLoad));
        int index = Enumerable.Range(0, code.Count).Single(i => code[i].Calls(firstAfterLoad));
        var native = code[index];
        var loadStore = new CodeInstruction(native) { opcode = OpCodes.Ldarg_0, operand = null };
        code[index] = new CodeInstruction(native.opcode, native.operand);
        code.InsertRange(index, new[] { loadStore,
            new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(NativeActorPersistence), nameof(ExposeLoadedOpening))) });
        return code;
    }

    private static void ExposeLoadedOpening(PlayerStore store)
    {
        var attempt = loading;
        if (attempt == null) return;
        if (attempt.OpeningReady || !ReferenceEquals(store, attempt.Store))
            throw new InvalidOperationException("Native opening checks reached a different cooperative load.");
        VerifyLoadedCheckpoint(attempt);
        NativeOpening.RestorePartnerCareerReputation(store);
        attempt.OpeningReady = true;
    }

    private static void VerifyLoadedCheckpoint(LoadAttempt attempt)
    {
        if (attempt.Envelope.Day != StoreStation.Instance.dayCounter ||
            !attempt.Store.modData.TryGetValue(NativeActorCheckpoint.ModDataKey, out var encoded) || encoded != attempt.Envelope.Encoded ||
            !string.Equals(NativeActorCheckpoint.ReadPartnerSetup(attempt.Store.modData), attempt.Envelope.PartnerSetup, StringComparison.Ordinal) ||
            !string.Equals(NativeActorCheckpoint.ReadOpeningMods(attempt.Store.modData), attempt.Envelope.OpeningMods, StringComparison.Ordinal))
            throw new InvalidOperationException("Native world and actor checkpoint changed during load.");
    }

    // Native loading removes factory features before attaching saved ones. A filter
    // can retain all four durability values but lack the feature its night callback uses.
    private static bool RestoreFilterDurability(GameItem item)
    {
        if (item.FindItemFeatureByID(DurabilityHelper.DURABILITY_TAG) != null) return false;
        var tags = item.state.dict;
        if (!tags.TryGetValue(DurabilityHelper.DURABILITY_TAG, out var realTag) ||
            !tags.TryGetValue(DurabilityHelper.DURABILITY_FAKE_TAG, out var fakeTag) ||
            !tags.TryGetValue(DurabilityHelper.MAX_DURABILITY_TAG, out var maxTag) ||
            !tags.TryGetValue(DurabilityHelper.DEFAULT_DURABILITY_TAG, out var defaultTag)) return false;
        int real = realTag.GetInt(), fake = fakeTag.GetInt(), max = maxTag.GetInt(), original = defaultTag.GetInt();
        if (max <= 0 || original <= 0 || real < 0 || real > max || fake < 0 || fake > max) return false;
        item.AddItemFeature(DurabilityHelper.FeatureDurability());
        DurabilityHelper.SetDurability(item, real, fake, max, original);
        return true;
    }

    // Saved items and native previews can have a durability tag before the
    // corresponding feature is available. Preserve the rest of the tooltip
    // when there is no discovered feature to display.
    [HarmonyPatch(typeof(DurabilityHelper), nameof(DurabilityHelper.CreateIngotTooltip))]
    private static class DurabilityTooltip
    {
        private static bool Prepare() => NativePlatform.IsAudited101Runtime;

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> source) =>
            ReplaceOne(source, AccessTools.Method(typeof(ItemFeature), nameof(ItemFeature.IsFeatureDiscovered)),
                AccessTools.Method(typeof(DurabilityTooltip), nameof(IsDiscovered)), "native durability tooltip");

        private static bool IsDiscovered(ItemFeature feature) => feature?.IsFeatureDiscovered() == true;
    }

    private static List<GameItem> HydrateAndGetItems(EmporiumEntry entry)
    {
        var attempt = loading;
        if (attempt == null) return entry.GetAllItems();
        using var timing = NativePerformance.MeasureCheckpoint("actor_hydration");
        if (!attempt.OpeningReady || attempt.Hydrated)
            throw new InvalidOperationException("Native actor hydration must follow the verified opening boundary once.");
        VerifyLoadedCheckpoint(attempt);
        var session = NativeActorSession.Restore(attempt.Store, attempt.Envelope);
        try
        {
            var roots = attempt.Envelope.Roots.ToDictionary(row => (string)row["key"], row => row["save"], StringComparer.Ordinal);
            for (int actor = 0; actor < 2; actor++)
                using (session.Enter((NativeActorRun.Slot)actor))
                    for (int place = 0; place < Places.Length; place++)
                    {
                        var target = session.Carry.Get((NativeActorRun.Slot)actor, Places[place]);
                        if (target.childItem != null) throw new InvalidOperationException("Hydration cannot overwrite occupied native carry.");
                        var saved = roots["actor/" + actor + "/" + Names[place]];
                        if (saved.Type == JTokenType.Null) continue;
                        var root = DecodeCarry(attempt.Store, saved.ToString(Newtonsoft.Json.Formatting.None));
                        target.UncheckedAccept(root);
                        if (!ReferenceEquals(target.childItem, root) || !ReferenceEquals(root.parentInventory, target))
                            throw new InvalidOperationException("Native carry rejected a hydrated root.");
                    }
            var all = entry.GetAllItems().Concat(session.Carry.GetAllCarriedItems()).Where(item => item != null).Distinct().ToList();
            bool beta = NativePlatform.IsAudited101Runtime;
            // Vanilla appends parked items after our replacement of GetAllItems.
            // They still need to participate in identity and durability checks
            // here, without returning them twice to native feature hydration.
            var allForVerification = beta
                ? all.Concat(ParkedStashItems()).Where(item => item != null).Distinct() : all;
            var byId = new Dictionary<int, GameItem>();
            foreach (var item in allForVerification)
            {
                if (item.uniqueId > 0 && !byId.TryAdd(item.uniqueId, item)) throw new InvalidOperationException("Duplicate hydrated native item identity.");
                if ((item.identifier == "water_filter_adv" || (beta && item.identifier == "water_filter")) &&
                    item.IsTag(DurabilityHelper.DURABILITY_TAG))
                    (attempt.WaterFilters ??= new List<GameItem>()).Add(item);
            }
            if (beta)
            {
                // Beta can skip an inventory or an item and still finish LoadGame.
                // These three destinations are saved, but GetAllItems omits them.
                var extraInventories = new GameInventory[] { entry.soldElement, entry.hirelingInv, entry.cassettePlayerElement };
                var extras = extraInventories.SelectMany(inventory => GraphUtils.FindAllChildrenType<GameItem>(inventory));
                attempt.Envelope.RequireMaterializedItems(byId.Keys.Concat(extras.Select(item => item.uniqueId)));
            }
            var selected = attempt.Envelope.SelectedBackpacks;
            for (int actor = 0; actor < 2; actor++)
            {
                GameItem item = null;
                if (selected[actor].Type != JTokenType.Null && !byId.TryGetValue((int)selected[actor], out item))
                    throw new InvalidOperationException("Selected backpack is missing from the restored native graph.");
                session.Carry.SetSelected((NativeActorRun.Slot)actor, item);
            }
            attempt.Hydrated = true;
            session.Hydrating = false;
            session.SetVerified(attempt.Envelope);
            return all; // Vanilla now restores the ONE shared ItemFeature list across all roots.
        }
        catch (Exception error) { session.MarkFault(error); throw; }
    }

    private static void ValidatePartnerSetup(string receipt, Guid run)
    {
        // Missing means the fixed Partner is still awaiting their first choice.
        // A present receipt must be valid even if current personal perks have
        // subsequently changed through normal gameplay.
        if (receipt != null && !NativeActorPartnerSetup.IsComplete(receipt, run))
            throw new InvalidDataException("Partner setup receipt is incomplete.");
    }

    // Run the original item load callbacks before attaching the carried root
    // ourselves. It is an actual item, so include it alongside its children.
    private static GameItem DecodeCarry(PlayerStore store, string json)
    {
        if (decoding != null) throw new InvalidOperationException("Nested carried root hydration.");
        var attempt = decoding = new DecodeAttempt();
        try
        {
            store.DecodeSaveItem(json, null);
            return attempt.Root ?? throw new InvalidOperationException("Native carry decoding did not produce a root.");
        }
        finally { decoding = null; }
    }
    [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.DecodeSaveItem))]
    private static class DecodeBoundary
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> source)
        {
            var result = ReplaceOne(source, AccessTools.Method(typeof(SaveManager), nameof(SaveManager.DecodeNodes)),
                AccessTools.Method(typeof(NativeActorPersistence), nameof(DecodeNodes)), "native root decoder");
            var enumerate = typeof(GraphUtils).GetMethods().Single(method => method.Name == nameof(GraphUtils.FindAllChildrenType) && method.IsGenericMethodDefinition)
                .MakeGenericMethod(typeof(GameItem));
            result = ReplaceOne(result, enumerate, AccessTools.Method(typeof(NativeActorPersistence), nameof(DecodedChildren)), "native load callbacks");
            if (!NativePlatform.IsAudited101Runtime) return result;
            return ReplaceOne(result, AccessTools.Method(typeof(PlayerStore), "GuardedLoadStep", new[] { typeof(string), typeof(Action) }),
                AccessTools.Method(typeof(NativeActorPersistence), nameof(DisposeBetaDecodeCarrier)), "native decoded carrier disposal");
        }
    }

    private static readonly Lazy<Action<string, Action>> BetaGuardedLoadStep = new(() =>
        ModReflect.StaticMethod<Action<string, Action>>(typeof(PlayerStore), "GuardedLoadStep"));

    private static void DisposeBetaDecodeCarrier(string operation, Action destroy)
    {
        // 101 destroys its temporary carrier in a finally block, including
        // when the target inventory is null. Keep only our own carried root.
        if (decoding?.Root is { } carry && ReferenceEquals(destroy.Target, carry)) return;
        BetaGuardedLoadStep.Value(operation, destroy);
    }

    private static GameItem DecodeNodes(List<SaveItemNode> nodes)
    {
        var item = SaveManager.DecodeNodes(nodes);
        if (decoding != null && decoding.Root == null) decoding.Root = item;
        return item;
    }

    [HarmonyPatch(typeof(SaveManager), "DecodeNodesInternal")]
    private static class RestoreSatchelContents
    {
        private static bool Prepare() => NativePlatform.IsAudited101Runtime;

        private static void Postfix(List<SaveItemNode> savedItems)
        {
            if (loading == null) return;
            foreach (var saved in savedItems)
            {
                if (saved.identifier != "satchel" || saved.tempLink is not { contentWindow: { } contents, examineWindow: null } bag)
                    continue;
                var inventories = GraphUtils.FindChildrenType<GameInventory>(bag);
                if (inventories.Count != 1 || inventories[0] is not GameGridInventory inventory ||
                    !ReferenceEquals(inventory.parent, contents)) continue;

                // An older satchel can have saved index 2 if a runtime examine
                // window preceded the bag grid in the serializer's traversal.
                // A clean satchel has one grid. Restore only an orphan whose
                // original position fits that grid without moving or stacking.
                for (int i = 0; i < saved.childItems.Count && i < saved.childItemInventoryNode.Count; i++)
                {
                    if (saved.childItemInventoryNode[i] != 2) continue;
                    long uuid = saved.childItems[i];
                    if (savedItems.Count(node => node.childItems.Contains(uuid)) != 1) continue;
                    var child = savedItems.Find(node => node.uuid == uuid)?.tempLink;
                    if (child == null || child.parentInventory != null || child.modifiedShape == null || child.unitCount < 1)
                        continue;
                    var slot = inventory.GetItemInventorySlot(child);
                    if (slot == null || slot.targetItem != null || slot.numTransfer < child.unitCount) continue;
                    var shape = child.modifiedShape;
                    var position = (shape.minX, shape.minY, shape.orientation, shape.flipped);
                    int quantity = child.unitCount;
                    if (!inventory.UncheckedAccept(child) || !ReferenceEquals(child.parentInventory, inventory) || child.unitCount != quantity)
                        throw new InvalidDataException("Native satchel rejected the saved contents.");
                    shape = child.modifiedShape;
                    if (shape == null || (shape.minX, shape.minY, shape.orientation, shape.flipped) != position)
                        throw new InvalidDataException("Native satchel changed the saved position.");
                    Debug.Log($"[probably_coop] restored satchel item {child.uniqueId}, quantity {quantity}, cell {position.minX},{position.minY}");
                }
            }
        }
    }

    private static List<GameItem> DecodedChildren(GraphNodeStorage node, Func<GameItem, bool> filter, Func<GameItem, bool> passthrough)
    {
        var items = GraphUtils.FindAllChildrenType(node, filter, passthrough);
        if (decoding != null && ReferenceEquals(decoding.Root, node) && node is GameItem root)
            items.Insert(0, root);
        return items;
    }

    internal static IEnumerable<CodeInstruction> ReplaceOne(IEnumerable<CodeInstruction> source, MethodInfo original, MethodInfo replacement, string boundary)
    {
        var code = source.ToList();
        var matches = code.Where(value => (value.opcode == OpCodes.Call || value.opcode == OpCodes.Callvirt) && Equals(value.operand, original)).ToArray();
        if (matches.Length != 1) throw new InvalidOperationException(boundary + " changed; expected one call.");
        int index = code.IndexOf(matches[0]);
        code[index] = new CodeInstruction(code[index]) { opcode = OpCodes.Call, operand = replacement };
        return code;
    }

    private static NativeActorCheckpoint.Envelope ReadLoadEnvelope(string file,int slot,HashSet<Guid> registered,
        CoopRun.PreparedResume prepared)
    {
        var settings = new ES3Settings(file);
        if (settings.location != ES3.Location.File || settings.format != ES3.Format.JSON)
            throw new InvalidDataException("Unsupported native checkpoint settings.");
        var bytes=ReadFileImage(settings.FullPath);
        // The confirmed menu selection can save a parse only for the exact
        // same file image. Direct loads and replacements run full validation.
        var verified=prepared?.Match(settings.FullPath,slot,registered,bytes);
        if(verified!=null)
        {
            if(NativeBackgroundQa.Enabled && NativePerformance.Profiling)
                Debug.Log("[probably_coop QA] PASS prepared-load-image confirmed checkpoint matches the native file bytes");
            return verified;
        }
        bool cooperative=NativeCoopSaveRecovery.HasActorPayload(bytes,settings,out var actualRun,out int storedSlot);
        if(cooperative && (!registered.Contains(actualRun) || storedSlot!=slot || Path.GetFileName(file)!=SaveFiles.Slot(slot)))
            throw new InvalidDataException("此文件包含合作角色，但合作登记、内部槽位不匹配，或选择了历史检查点。请从「双人合伙店 → 继续合作档」验证并恢复，不能按单人档载入。");
        if(!cooperative && registered.Count==0) return null;
        using var reader = ES3Reader.Create(bytes, settings);
        var receipt=NativeActorCheckpoint.ReadReceipt(reader,registered.Contains);
        return receipt==null ? null : NativeActorCheckpoint.DecodeReceipt(receipt,receipt.Run,slot,receipt.Day);
    }
    internal static byte[] ReadFileImage(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length <= 0 || stream.Length > NativeActorCheckpoint.MaximumSlotBytes) throw new InvalidDataException("Native checkpoint size is invalid.");
        var bytes = new byte[(int)stream.Length];
        int offset = 0;
        while (offset < bytes.Length)
        {
            int count = stream.Read(bytes, offset, bytes.Length - offset);
            if (count == 0) throw new EndOfStreamException("Native checkpoint truncated.");
            offset += count;
        }
        return bytes;
    }
}
