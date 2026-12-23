using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Security.Cryptography;
using System.Threading;
using HarmonyLib;

namespace ProbablyCoop;

// Explicit opt-in only: no HarmonyPatch attribute and no singleton replacement.
// The run owner supplies a resolver restricted to its exact active PlayerStore.
// Returning null leaves unrelated stores, save previews and solo games native.
internal static class NativeActorFieldAccess
{
    internal const string ExpectedMvid = "911508a6-e0eb-4cc0-91e8-e14b16ea28d7";
    internal const string ExpectedAssemblySha256 = "725CB999D019DFF1FF31BED353C7F9BB8D81A7605A15DE1F80F5A3A6CF7B1D05";
    private static readonly object Gate = new object();
    private static readonly MethodInfo TranspilerMethod = typeof(NativeActorFieldAccess).GetMethod(nameof(Transpile), BindingFlags.NonPublic | BindingFlags.Static);
    private static readonly Dictionary<string, (MethodInfo Read, MethodInfo Write)> Accessors = new(StringComparer.Ordinal)
    {
        [nameof(PlayerStore.playerName)] = BindAccessors(Get_playerName, Set_playerName),
        [nameof(PlayerStore.appraiserLevel)] = BindAccessors(Get_appraiserLevel, Set_appraiserLevel),
        [nameof(PlayerStore.appraisalProgress)] = BindAccessors(Get_appraisalProgress, Set_appraisalProgress),
        [nameof(PlayerStore.appraisalPromotionDeclined)] = BindAccessors(Get_appraisalPromotionDeclined, Set_appraisalPromotionDeclined),
        [nameof(PlayerStore.appraisalPromotionDay)] = BindAccessors(Get_appraisalPromotionDay, Set_appraisalPromotionDay),
        [nameof(PlayerStore.scavengingAttempts)] = BindAccessors(Get_scavengingAttempts, Set_scavengingAttempts),
        [nameof(PlayerStore.dumpingGroundMajorWoundImmunitySearchesLeft)] = BindAccessors(Get_dumpingGroundMajorWoundImmunitySearchesLeft, Set_dumpingGroundMajorWoundImmunitySearchesLeft),
        [nameof(PlayerStore.dumpingGroundMinorWoundImmunitySearchesLeft)] = BindAccessors(Get_dumpingGroundMinorWoundImmunitySearchesLeft, Set_dumpingGroundMinorWoundImmunitySearchesLeft),
        [nameof(PlayerStore.healthData)] = BindAccessors(Get_healthData, Set_healthData),
        [nameof(PlayerStore.startingPerks)] = BindAccessors(Get_startingPerks, Set_startingPerks),
        [nameof(PlayerStore.appraisalBlacklist)] = BindAccessors(Get_appraisalBlacklist, Set_appraisalBlacklist),
    };
    private static Func<PlayerStore, NativeActorState> resolver;
    private static Harmony owner;
    private static Dictionary<int, Target> installedTargets;
    private static readonly List<MethodBase> patched = new List<MethodBase>();

    internal static bool IsInstalled => Volatile.Read(ref resolver) != null;

    internal static void Install(Harmony frameworkHarmony, Func<PlayerStore, NativeActorState> resolveActor)
    {
        if (frameworkHarmony == null) throw new ArgumentNullException(nameof(frameworkHarmony));
        if (resolveActor == null) throw new ArgumentNullException(nameof(resolveActor));
        lock (Gate)
        {
            if (owner != null) throw new InvalidOperationException("Actor field access already installed or awaiting cleanup");
            // Complete all native metadata verification before the first patch.
            var targets = ValidateNativeAssembly();
            owner = frameworkHarmony;
            installedTargets = targets.ToDictionary(target => target.Token);
            try
            {
                foreach (var target in targets)
                {
                    // Record before Patch so a partially installed failing patch
                    // is also removed by rollback. No actor routing is live yet.
                    patched.Add(target.Method);
                    frameworkHarmony.Patch(target.Method, transpiler: new HarmonyMethod(TranspilerMethod));
                }
                Volatile.Write(ref resolver, resolveActor);
            }
            catch (Exception installError)
            {
                Volatile.Write(ref resolver, null);
                try { RemovePatches(); }
                catch (Exception cleanupError) { throw new AggregateException("Actor field install failed; cleanup incomplete, routing disabled", installError, cleanupError); }
                throw;
            }
        }
    }

    internal static void Uninstall(Harmony frameworkHarmony)
    {
        if (frameworkHarmony == null) throw new ArgumentNullException(nameof(frameworkHarmony));
        lock (Gate)
        {
            if (owner == null) return;
            if (!ReferenceEquals(owner, frameworkHarmony)) throw new InvalidOperationException("Actor field patches belong to another framework Harmony instance");
            // Even if unpatching fails, all remaining wrappers fall back to the
            // original field; do not leave a stale actor callback running.
            Volatile.Write(ref resolver, null);
            RemovePatches();
        }
    }

    private static void RemovePatches()
    {
        var failures = new List<Exception>();
        foreach (var method in patched.ToArray())
        {
            try { owner.Unpatch(method, TranspilerMethod); patched.Remove(method); }
            catch (Exception exception) { failures.Add(exception); }
        }
        if (failures.Count != 0) throw new AggregateException("Actor field patch cleanup failed", failures);
        installedTargets = null;
        owner = null;
    }

    private static NativeActorState Resolve(PlayerStore store)
    {
        // ldfld/stfld throw for a null receiver even when a resolver could
        // supply an actor. Keep that IL contract before invoking user policy.
        if (ReferenceEquals(store, null)) throw new NullReferenceException();
        return Volatile.Read(ref resolver)?.Invoke(store);
    }

    internal static string Get_playerName(PlayerStore store)
    { var actor = Resolve(store); return actor == null ? store.playerName : actor.playerName; }
    internal static void Set_playerName(PlayerStore store, string value)
    { var actor = Resolve(store); if (actor == null) store.playerName = value; else actor.playerName = value; }
    internal static int Get_appraiserLevel(PlayerStore store)
    { var actor = Resolve(store); return actor == null ? store.appraiserLevel : actor.appraiserLevel; }
    internal static void Set_appraiserLevel(PlayerStore store, int value)
    { var actor = Resolve(store); if (actor == null) store.appraiserLevel = value; else actor.appraiserLevel = value; }
    internal static double Get_appraisalProgress(PlayerStore store)
    { var actor = Resolve(store); return actor == null ? store.appraisalProgress : actor.appraisalProgress; }
    internal static void Set_appraisalProgress(PlayerStore store, double value)
    { var actor = Resolve(store); if (actor == null) store.appraisalProgress = value; else actor.appraisalProgress = value; }
    internal static bool Get_appraisalPromotionDeclined(PlayerStore store)
    { var actor = Resolve(store); return actor == null ? store.appraisalPromotionDeclined : actor.appraisalPromotionDeclined; }
    internal static void Set_appraisalPromotionDeclined(PlayerStore store, bool value)
    { var actor = Resolve(store); if (actor == null) store.appraisalPromotionDeclined = value; else actor.appraisalPromotionDeclined = value; }
    internal static int Get_appraisalPromotionDay(PlayerStore store)
    { var actor = Resolve(store); return actor == null ? store.appraisalPromotionDay : actor.appraisalPromotionDay; }
    internal static void Set_appraisalPromotionDay(PlayerStore store, int value)
    { var actor = Resolve(store); if (actor == null) store.appraisalPromotionDay = value; else actor.appraisalPromotionDay = value; }
    internal static int Get_scavengingAttempts(PlayerStore store)
    { var actor = Resolve(store); return actor == null ? store.scavengingAttempts : actor.scavengingAttempts; }
    internal static void Set_scavengingAttempts(PlayerStore store, int value)
    { var actor = Resolve(store); if (actor == null) store.scavengingAttempts = value; else actor.scavengingAttempts = value; }
    internal static int Get_dumpingGroundMajorWoundImmunitySearchesLeft(PlayerStore store)
    { var actor = Resolve(store); return actor == null ? store.dumpingGroundMajorWoundImmunitySearchesLeft : actor.dumpingGroundMajorWoundImmunitySearchesLeft; }
    internal static void Set_dumpingGroundMajorWoundImmunitySearchesLeft(PlayerStore store, int value)
    { var actor = Resolve(store); if (actor == null) store.dumpingGroundMajorWoundImmunitySearchesLeft = value; else actor.dumpingGroundMajorWoundImmunitySearchesLeft = value; }
    internal static int Get_dumpingGroundMinorWoundImmunitySearchesLeft(PlayerStore store)
    { var actor = Resolve(store); return actor == null ? store.dumpingGroundMinorWoundImmunitySearchesLeft : actor.dumpingGroundMinorWoundImmunitySearchesLeft; }
    internal static void Set_dumpingGroundMinorWoundImmunitySearchesLeft(PlayerStore store, int value)
    { var actor = Resolve(store); if (actor == null) store.dumpingGroundMinorWoundImmunitySearchesLeft = value; else actor.dumpingGroundMinorWoundImmunitySearchesLeft = value; }
    internal static HealthData Get_healthData(PlayerStore store)
    { var actor = Resolve(store); return actor == null ? store.healthData : actor.healthData; }
    internal static void Set_healthData(PlayerStore store, HealthData value)
    { var actor = Resolve(store); if (actor == null) store.healthData = value; else actor.healthData = value; }
    internal static List<StartingPerk> Get_startingPerks(PlayerStore store)
    { var actor = Resolve(store); return actor == null ? store.startingPerks : actor.startingPerks; }
    internal static void Set_startingPerks(PlayerStore store, List<StartingPerk> value)
    { var actor = Resolve(store); if (actor == null) store.startingPerks = value; else actor.startingPerks = value; }
    internal static List<string> Get_appraisalBlacklist(PlayerStore store)
    { var actor = Resolve(store); return actor == null ? store.appraisalBlacklist : actor.appraisalBlacklist; }
    internal static void Set_appraisalBlacklist(PlayerStore store, List<string> value)
    { var actor = Resolve(store); if (actor == null) store.appraisalBlacklist = value; else actor.appraisalBlacklist = value; }

    private sealed class Target
    {
        internal readonly int Token;
        internal readonly string Signature;
        internal readonly Site[] Sites;
        internal MethodBase Method;
        internal Target(int token, string signature, params Site[] sites)
        { Token = token; Signature = signature; Sites = sites; }
    }

    internal readonly struct Site
    {
        internal readonly int Offset, Field;
        internal readonly bool Write;
        internal Site(int offset, int field, bool write) { Offset = offset; Field = field; Write = write; }
    }

    // Public-to-this-assembly verification hook for offline checks. It performs
    // metadata reads only and neither patches methods nor invokes game code.
    internal static int VerifyNativeContract() => ValidateNativeAssembly().Length;

    private static Target[] ValidateNativeAssembly()
    {
        var module = typeof(PlayerStore).Module;
        bool beta = NativePlatform.MatchesAudited101Module(module);
        if (!beta && !NativePlatform.MatchesActorModule(module, ExpectedMvid)) throw Invalid("Native actor field module MVID changed");
        using (var stream = File.OpenRead(module.Assembly.Location))
        using (var sha = SHA256.Create())
            if (BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "") !=
                (beta ? NativePlatform.Audited101AssemblySha256 : ExpectedAssemblySha256))
                throw Invalid("Native actor field assembly hash changed");
        foreach (string name in FieldNames)
        {
            var field = typeof(PlayerStore).GetField(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
            var actorField = typeof(NativeActorState).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);
            if (field == null || field.IsStatic || actorField == null || field.FieldType != actorField.FieldType)
                throw Invalid("Native actor field contract changed: " + name);
            Accessor(field, false); Accessor(field, true);
        }
        // The exact assembly hash pins the full audited method set. Only the
        // known methods are resolved here. The whole-module scan runs offline.
        var targets = (NativePlatform.IsPublic102 ? Public102Manifest() : NativePlatform.IsPublicRev5 ? Rev5Manifest() : beta ? BetaManifest() : Manifest()).ToDictionary(target => target.Token);
        var native = new NativeGameMethod(module);
        foreach (var target in targets.Values)
        {
            var method = native.Resolve(target.Signature);
            target.Method = method;
#if PROBABLY_COOP_ANDROID_HOST_PREVIEW
            if (NativePlatform.IsAuditedAndroidRuntime)
            {
                // The port exposes the original IL bytes but cannot resolve
                // their metadata operands through System.Reflection.
                var bytes = method.GetMethodBody()?.GetILAsByteArray();
                foreach (var site in target.Sites)
                    NativePlatform.VerifyAuditedAndroidOperand(bytes, site.Offset, site.Field, site.Write, target.Signature);
                continue;
            }
#endif
            var sites = ReadNativeSites(method);
            if (method.MetadataToken != target.Token || sites.Length != target.Sites.Length)
                throw Invalid("Native actor field method changed: " + target.Signature);
            for (int i = 0; i < sites.Length; i++)
                if (sites[i].Offset != target.Sites[i].Offset || sites[i].Field != target.Sites[i].Field || sites[i].Write != target.Sites[i].Write)
                    throw Invalid("Native actor operand changed: " + target.Signature + " IL_" + sites[i].Offset.ToString("X4"));
        }
        return targets.Values.OrderBy(target => target.Token).ToArray();
    }

    // Inspect all field operands, not source text. This detects new reads in
    // compiler-generated closures and unsupported address-taking operations.
    internal static Site[] ReadNativeSites(MethodBase method)
    {
        var bytes = method.GetMethodBody()?.GetILAsByteArray();
        if (bytes == null) return Array.Empty<Site>();
        var result = new List<Site>();
        foreach (var instruction in NativeIl.Read(bytes))
        {
            var opcode = instruction.Opcode;
            if (opcode.OperandType == OperandType.InlineField)
            {
                var field = method.Module.ResolveField(BitConverter.ToInt32(bytes, instruction.OperandOffset),
                    method.DeclaringType?.GetGenericArguments(), (method as MethodInfo)?.GetGenericArguments());
                if (IsActorField(field))
                {
                    if (opcode != OpCodes.Ldfld && opcode != OpCodes.Stfld)
                        throw Invalid("Unsupported native actor field opcode " + opcode + " in " + NativeGameMethod.Describe(method));
                    result.Add(new Site(instruction.Offset, field.MetadataToken, opcode == OpCodes.Stfld));
                }
            }
        }
        return result.ToArray();
    }

    private static bool IsActorField(FieldInfo field) => field != null && field.DeclaringType == typeof(PlayerStore) && FieldNames.Contains(field.Name);

    private static (MethodInfo Read, MethodInfo Write) BindAccessors<T>(Func<PlayerStore, T> read, Action<PlayerStore, T> write) =>
        (read.Method, write.Method);

    private static MethodInfo Accessor(FieldInfo field, bool write)
    {
        Accessors.TryGetValue(field.Name, out var accessors);
        var method = write ? accessors.Write : accessors.Read;
        Type[] parameters = write ? new[] { typeof(PlayerStore), field.FieldType } : new[] { typeof(PlayerStore) };
        if (method == null || method.ReturnType != (write ? typeof(void) : field.FieldType) ||
            !method.GetParameters().Select(parameter => parameter.ParameterType).SequenceEqual(parameters))
            throw Invalid("Actor accessor stack contract mismatch: " + field.Name);
        return method;
    }

    private static IEnumerable<CodeInstruction> Transpile(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
    {
#if PROBABLY_COOP_ANDROID_HOST_PREVIEW
        if (NativePlatform.IsAuditedAndroidRuntime && installedTargets != null)
        {
            string signature = NativeGameMethod.Describe(__originalMethod);
            var match = installedTargets.Values.SingleOrDefault(target => target.Signature == signature);
            if (match == null) throw Invalid("Unexpected Android actor field target: " + signature);
            return Rewrite(instructions, match.Sites, match.Signature);
        }
#endif
        if (__originalMethod.Module != typeof(PlayerStore).Module || installedTargets == null ||
            !installedTargets.TryGetValue(__originalMethod.MetadataToken, out var target))
            throw Invalid("Unexpected actor field transpiler target");
        return Rewrite(instructions, target.Sites, target.Signature);
    }

    // Copies each instruction, including its labels and exception blocks.
    // Do not use CodeInstruction.Clone(), which intentionally drops those lists.
    internal static List<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> instructions, Site[] sites, string diagnostic)
    {
        var result = instructions.Select(instruction => new CodeInstruction(instruction)).ToList();
        var expected = sites.GroupBy(site => (site.Field, site.Write)).ToDictionary(group => group.Key, group => group.Count());
        var actual = new Dictionary<(int Field, bool Write), int>();
        for (int i = 0; i < result.Count; i++)
        {
            var instruction = result[i];
            if (instruction.operand is not FieldInfo field || !IsActorField(field)) continue;
            if (instruction.opcode != OpCodes.Ldfld && instruction.opcode != OpCodes.Stfld ||
                i > 0 && result[i - 1].opcode.OpCodeType == OpCodeType.Prefix)
                throw Invalid("Unsupported transformed actor field instruction: " + diagnostic);
            var key = (AuditedFieldToken(field), instruction.opcode == OpCodes.Stfld);
            actual.TryGetValue(key, out int count); actual[key] = count + 1;
            instruction.opcode = OpCodes.Call;
            instruction.operand = Accessor(field, key.Item2);
        }
        if (actual.Count != expected.Count || actual.Any(pair => !expected.TryGetValue(pair.Key, out int count) || count != pair.Value))
            throw Invalid("Actor field operand count changed by an unknown patch: " + diagnostic);
        return result;
    }

    private static int AuditedFieldToken(FieldInfo field)
    {
#if PROBABLY_COOP_ANDROID_HOST_PREVIEW
        // Harmony exposes the port field by name; the audited sites use PC reference tokens.
        if (NativePlatform.IsAuditedAndroidRuntime && NativePlatform.IsAudited101Runtime)
            return field.Name switch
            {
                "startingPerks" => NativePlatform.IsPublicRev5 ? 0x040012D3 : 0x040012D2,
                "healthData" => NativePlatform.IsPublicRev5 ? 0x040012BF : 0x040012BE,
                "appraisalBlacklist" => NativePlatform.IsPublicRev5 ? 0x04001258 : 0x04001257,
                "appraiserLevel" => NativePlatform.IsPublicRev5 ? 0x04001254 : 0x04001253,
                "appraisalPromotionDeclined" => NativePlatform.IsPublicRev5 ? 0x04001256 : 0x04001255,
                "appraisalProgress" => NativePlatform.IsPublicRev5 ? 0x04001255 : 0x04001254,
                "appraisalPromotionDay" => NativePlatform.IsPublicRev5 ? 0x04001257 : 0x04001256,
                "playerName" => 0x040011EC,
                "dumpingGroundMinorWoundImmunitySearchesLeft" => NativePlatform.IsPublicRev5 ? 0x0400128E : 0x0400128D,
                "dumpingGroundMajorWoundImmunitySearchesLeft" => NativePlatform.IsPublicRev5 ? 0x0400128D : 0x0400128C,
                "scavengingAttempts" => NativePlatform.IsPublicRev5 ? 0x0400128C : 0x0400128B,
                _ => throw Invalid("Unmapped Android 101 field: " + field.Name),
            };
        if (NativePlatform.IsAuditedAndroidRuntime)
            return field.Name switch
            {
                "playerName" => 0x04000E1D,
                "appraiserLevel" => 0x04000E7B,
                "appraisalProgress" => 0x04000E7C,
                "appraisalPromotionDeclined" => 0x04000E7D,
                "appraisalPromotionDay" => 0x04000E7E,
                "appraisalBlacklist" => 0x04000E7F,
                "scavengingAttempts" => 0x04000EB0,
                "dumpingGroundMajorWoundImmunitySearchesLeft" => 0x04000EB1,
                "dumpingGroundMinorWoundImmunitySearchesLeft" => 0x04000EB2,
                "healthData" => 0x04000EDF,
                "startingPerks" => 0x04000EF3,
                _ => throw Invalid("Unmapped Android actor field: " + field.Name),
            };
#endif
        return field.MetadataToken;
    }

    private static InvalidDataException Invalid(string message) => new InvalidDataException(message);

    private static readonly string[] FieldNames = { "playerName", "appraiserLevel", "appraisalProgress", "appraisalPromotionDeclined", "appraisalPromotionDay", "scavengingAttempts", "dumpingGroundMajorWoundImmunitySearchesLeft", "dumpingGroundMinorWoundImmunitySearchesLeft", "healthData", "startingPerks", "appraisalBlacklist" };

    // Audited against VERSION 100-Rev13 / Steam build 26525552; 82 methods / 161 operands.
    private static Target[] Manifest() => new[]
    {
        new Target(0x060000C6, "System.Void EmporiumAnalytics::TrackStartingPerks()", new Site(86, 0x04000EF3, false)),
        new Target(0x06000151, "System.Void DumpingGroundLocation::RefreshLabels()", new Site(27, 0x04000EDF, false)),
        new Target(0x06000171, "System.Int32 HealthData::GetLuck()", new Site(12, 0x04000EDF, false)),
        new Target(0x06000174, "System.Boolean HealthData::IsSeriouslyWounded()", new Site(5, 0x04000EDF, false)),
        new Target(0x06000175, "System.Void HealthData::HandleNightlyWound()", new Site(5, 0x04000EDF, false), new Site(21, 0x04000EDF, false), new Site(38, 0x04000EDF, false), new Site(55, 0x04000EDF, false), new Site(74, 0x04000EDF, false), new Site(91, 0x04000EDF, false), new Site(108, 0x04000EDF, false), new Site(154, 0x04000EDF, false), new Site(178, 0x04000EDF, false), new Site(198, 0x04000EDF, false), new Site(214, 0x04000EDF, false), new Site(237, 0x04000EDF, false), new Site(255, 0x04000EDF, false), new Site(271, 0x04000EDF, false), new Site(288, 0x04000EDF, false), new Site(339, 0x04000EDF, false), new Site(431, 0x04000EDF, false), new Site(454, 0x04000EDF, false), new Site(503, 0x04000EDF, false), new Site(592, 0x04000EDF, false)),
        new Target(0x06000176, "System.Void HealthData::ReceiveMinorWound()", new Site(5, 0x04000EDF, false), new Site(21, 0x04000EDF, false), new Site(44, 0x04000EDF, false)),
        new Target(0x06000177, "System.Void HealthData::ReceiveMajorWound()", new Site(5, 0x04000EDF, false), new Site(21, 0x04000EDF, false), new Site(44, 0x04000EDF, false)),
        new Target(0x06000178, "System.Boolean HealthData::IsNicotineAddicted()", new Site(5, 0x04000EF3, false)),
        new Target(0x06000179, "System.Boolean HealthData::IsAlcoholAddicted()", new Site(5, 0x04000EF3, false)),
        new Target(0x0600017A, "System.Boolean HealthData::IsNarcoticAddicted()", new Site(5, 0x04000EF3, false)),
        new Target(0x0600017B, "System.Boolean HealthData::IsGamblingAddicted()", new Site(5, 0x04000EF3, false)),
        new Target(0x0600017C, "System.Boolean HealthData::IsSentinel()", new Site(5, 0x04000EF3, false)),
        new Target(0x06000331, "System.Boolean AquacultureItems::<InitMedicalRoe>g__CanUse|54_0(GameItem)", new Site(26, 0x04000EDF, false)),
        new Target(0x060008DB, "System.String AppraisalDebug::Block(System.String,System.Boolean)", new Site(258, 0x04000E7F, false), new Site(280, 0x04000E7F, true)),
        new Target(0x060008F4, "System.Boolean AppraisalItemRegistry::IsBlocked(AppraisalItemType,System.Int32)", new Site(5, 0x04000E7F, false)),
        new Target(0x060008FA, "System.Void AppraisalItemsWindow::SetAllowed(AppraisalItemType,System.Boolean)", new Site(34, 0x04000E7F, false), new Site(55, 0x04000E7F, true)),
        new Target(0x060008FB, "System.Int32 AppraisalRankHelper::GetRank()", new Site(5, 0x04000E7B, false)),
        new Target(0x06000908, "System.Boolean AppraisalRankHelper::CanProgress()", new Site(13, 0x04000E7D, false)),
        new Target(0x0600090A, "System.Boolean AppraisalRankHelper::IsPromotionReady()", new Site(12, 0x04000E7C, false)),
        new Target(0x0600090B, "System.Int32 AppraisalRankHelper::GetProgressPercent()", new Site(22, 0x04000E7C, false)),
        new Target(0x0600090C, "System.Void AppraisalRankHelper::AddProgress(System.Single)", new Site(85, 0x04000E7C, false), new Site(103, 0x04000E7C, true), new Site(113, 0x04000E7C, false), new Site(138, 0x04000E7E, true)),
        new Target(0x06000910, "System.Void AppraisalRankHelper::HandlePromotionClient(StoreClientManager)", new Site(25, 0x04000E7E, false)),
        new Target(0x06000911, "System.Void AppraisalRankHelper::Promote()", new Site(20, 0x04000E7B, true), new Site(39, 0x04000E7C, true), new Site(50, 0x04000E7E, true)),
        new Target(0x06000913, "System.Void AppraisalRankHelper::SetRank(System.Int32)", new Site(27, 0x04000E7B, true), new Site(46, 0x04000E7C, true), new Site(57, 0x04000E7E, true), new Site(68, 0x04000E7D, true)),
        new Target(0x06000914, "System.Void AppraisalRankHelper::DeclinePromotionForNow()", new Site(17, 0x04000E7E, true)),
        new Target(0x06000915, "System.Void AppraisalRankHelper::DeclinePromotionForGood()", new Site(6, 0x04000E7D, true), new Site(17, 0x04000E7E, true)),
        new Target(0x06000D29, "System.Void LiquidLuckHelper::Drink(GameItem,GameInventory)", new Site(24, 0x04000EDF, false), new Site(37, 0x04000EDF, false)),
        new Target(0x06000DB0, "System.String LouOperativeHelper::PlayerName()", new Site(5, 0x04000E1D, false)),
        new Target(0x06000E5A, "StartingPerk MindReprogrammerHelper::FindIncompatibleActivePerk(StartingPerk)", new Site(5, 0x04000EF3, false)),
        new Target(0x06000E5D, "System.Void MindReprogrammerHelper::Apply(GameItem,StartingPerk)", new Site(70, 0x04000EF3, false)),
        new Target(0x06000E5E, "System.Void MindReprogrammerHelper::OnPerkAdded(System.String)", new Site(18, 0x04000EDF, false), new Site(47, 0x04000EDF, false), new Site(76, 0x04000EDF, false), new Site(92, 0x04000EDF, false)),
        new Target(0x06000E5F, "System.Void MindReprogrammerHelper::OnPerkRemoved(System.String)", new Site(18, 0x04000EDF, false), new Site(47, 0x04000EDF, false), new Site(76, 0x04000EDF, false), new Site(92, 0x04000EDF, false)),
        new Target(0x06001037, "System.Void ScavHelper::ScavengeDumpingGrounds()", new Site(13, 0x04000EB2, false), new Site(27, 0x04000EB1, false), new Site(305, 0x04000EB2, false), new Site(312, 0x04000EB2, true), new Site(326, 0x04000EB1, false), new Site(333, 0x04000EB1, true), new Site(344, 0x04000EB0, false), new Site(351, 0x04000EB0, true)),
        new Target(0x06001040, "System.Void ScavHelper::ResetScavenging()", new Site(6, 0x04000EB0, true)),
        new Target(0x06001041, "System.Boolean ScavHelper::CanScavenge()", new Site(19, 0x04000EDF, false)),
        new Target(0x06001043, "System.Int32 ScavHelper::GetScavTimeLeft()", new Site(10, 0x04000EB0, false)),
        new Target(0x06001044, "System.Single ScavHelper::GetMinorWoundChance()", new Site(46, 0x04000EB0, false)),
        new Target(0x06001045, "System.Single ScavHelper::GetMajorWoundChance()", new Site(46, 0x04000EB0, false)),
        new Target(0x060015D4, "System.Boolean StartingPerk::IsPerkActive(System.String)", new Site(9, 0x04000EF3, false), new Site(45, 0x04000EF3, false)),
        new Target(0x060015D5, "System.Void StartingPerk::RemovePerk(System.String)", new Site(9, 0x04000EF3, false), new Site(38, 0x04000EF3, false), new Site(60, 0x04000EF3, false)),
        new Target(0x060015D6, "StartingPerk StartingPerk::GetPerkById(System.String)", new Site(9, 0x04000EF3, false), new Site(38, 0x04000EF3, false), new Site(60, 0x04000EF3, false)),
        new Target(0x06001647, "System.Void StartingPerkContent::HandleNewGamePerk()", new Site(391, 0x04000EDF, false), new Site(422, 0x04000EDF, false)),
        new Target(0x0600164E, "System.Void StartingPerkContent::HandleSecretAdmirerOnOpenShutter()", new Site(232, 0x04000EDF, false)),
        new Target(0x060017C3, "System.Void PlayerStore::StartNewGame()", new Site(194, 0x04000EDF, true), new Site(534, 0x04000EB1, true), new Site(542, 0x04000EB2, true), new Site(558, 0x04000EF3, true), new Site(588, 0x04000EDF, false)),
        new Target(0x060017EF, "System.Void PlayerStore::EndNight()", new Site(516, 0x04000EDF, false)),
        new Target(0x060017FC, "System.Void PlayerStore::HandleAfterhourDebuff()", new Site(1, 0x04000EDF, false)),
        new Target(0x060017C2, "System.Void PlayerStore::.ctor()", new Site(205, 0x04000E7E, true), new Site(216, 0x04000E7F, true), new Site(576, 0x04000EDF, true), new Site(609, 0x04000EF3, true)),
        new Target(0x06001D05, "System.Int32 StoreClientManager::GetNormalCustomerCount()", new Site(160, 0x04000EDF, false)),
        new Target(0x06001ECC, "ItemFeature ItemFeatureList::AddictionBuyPenalty()", new Site(80, 0x04000EDF, false)),
        new Target(0x06001ECD, "ItemFeature ItemFeatureList::AddictionSellPenalty()", new Site(80, 0x04000EDF, false)),
        new Target(0x06002037, "System.Void StoreShutterButton::EndAndClose()", new Site(78, 0x04000EDF, false)),
        new Target(0x06002428, "System.Void AdvCalendarUIManager::OnStatusButtonClicked()", new Site(272, 0x04000EF3, false)),
        new Target(0x060024D6, "System.Void DebugPanel::SetActiveAlcoholAddiction()", new Site(12, 0x04000EF3, false), new Site(32, 0x04000EDF, false), new Site(53, 0x04000EDF, false)),
        new Target(0x060026BD, "System.Void MapUIManager::OnGoingOutside(AfterhourLocation)", new Site(89, 0x04000EDF, false)),
        new Target(0x060026C9, "System.Void MapUIManager::UpdateScavUI()", new Site(20, 0x04000EDF, false)),
        new Target(0x06002825, "System.Void RunSummaryUI::BuildOverview(CustomUIBuilder,PlayerStore,RunStats)", new Site(1, 0x04000EF3, false), new Site(12, 0x04000EF3, false), new Site(87, 0x04000EF3, false)),
        new Target(0x060030D0, "System.Void GameItem::OnAddedToClientArea()", new Site(69, 0x04000EDF, false)),
        new Target(0x060030D2, "System.Void GameItem::OnAddedToWeightedArea(System.Boolean)", new Site(159, 0x04000EDF, false), new Site(290, 0x04000EDF, false)),
        new Target(0x06003BB9, "System.Boolean ModHelper::IsStartingPerkActive(System.String)", new Site(12, 0x04000EF3, false)),
        new Target(0x06003BBA, "System.Collections.Generic.List`1<System.String> ModHelper::GetStartingPerkIds()", new Site(18, 0x04000EF3, false), new Site(32, 0x04000EF3, false)),
        new Target(0x060040C7, "System.Void AquacultureItems/<>c::<InitMedicalRoe>b__54_3(GameItem,GameInventory,SlotMarker)", new Site(14, 0x04000EDF, false), new Site(30, 0x04000EDF, false), new Site(41, 0x04000EDF, false), new Site(74, 0x04000EDF, false)),
        new Target(0x060040C8, "System.Boolean AquacultureItems/<>c::<TilapiaSkinGraft>b__59_0(GameItem,GameInventory,SlotMarker)", new Site(13, 0x04000EDF, false)),
        new Target(0x060040C9, "System.Boolean AquacultureItems/<>c::<TilapiaSkinGraft>b__59_1(GameItem,GameInventory,SlotMarker)", new Site(13, 0x04000EDF, false)),
        new Target(0x060040CA, "System.Void AquacultureItems/<>c::<TilapiaSkinGraft>b__59_2(GameItem,GameInventory,SlotMarker)", new Site(5, 0x04000EDF, false), new Site(21, 0x04000EDF, false), new Site(32, 0x04000EDF, false), new Site(65, 0x04000EDF, false)),
        new Target(0x06004100, "System.Void FoodItemDirectory/<>c__DisplayClass9_0::<RedBeer>b__0(GameItem,GameInventory,SlotMarker)", new Site(5, 0x04000EDF, false)),
        new Target(0x060041D9, "System.Boolean MedsItemDirectory/<>c::<Bandage>b__15_0(GameItem,GameInventory,SlotMarker)", new Site(13, 0x04000EDF, false)),
        new Target(0x060041DA, "System.Boolean MedsItemDirectory/<>c::<Bandage>b__15_1(GameItem,GameInventory,SlotMarker)", new Site(13, 0x04000EDF, false)),
        new Target(0x060041DB, "System.Void MedsItemDirectory/<>c::<Bandage>b__15_2(GameItem,GameInventory,SlotMarker)", new Site(5, 0x04000EDF, false), new Site(27, 0x04000EDF, false)),
        new Target(0x060041DC, "System.Boolean MedsItemDirectory/<>c::<HemostaticBandage>b__16_0(GameItem,GameInventory,SlotMarker)", new Site(13, 0x04000EDF, false)),
        new Target(0x060041DD, "System.Boolean MedsItemDirectory/<>c::<HemostaticBandage>b__16_1(GameItem,GameInventory,SlotMarker)", new Site(13, 0x04000EDF, false)),
        new Target(0x060041DE, "System.Void MedsItemDirectory/<>c::<HemostaticBandage>b__16_2(GameItem,GameInventory,SlotMarker)", new Site(5, 0x04000EDF, false), new Site(21, 0x04000EDF, false), new Site(50, 0x04000EDF, false)),
        new Target(0x060041DF, "System.Boolean MedsItemDirectory/<>c::<TopicalBandage>b__17_0(GameItem,GameInventory,SlotMarker)", new Site(13, 0x04000EDF, false)),
        new Target(0x060041E0, "System.Boolean MedsItemDirectory/<>c::<TopicalBandage>b__17_1(GameItem,GameInventory,SlotMarker)", new Site(13, 0x04000EDF, false)),
        new Target(0x060041E1, "System.Void MedsItemDirectory/<>c::<TopicalBandage>b__17_2(GameItem,GameInventory,SlotMarker)", new Site(5, 0x04000EDF, false), new Site(21, 0x04000EDF, false), new Site(50, 0x04000EDF, false)),
        new Target(0x060047A8, "System.Void ConsumableHelper/<>c::<InitNarcotic>b__3_3(GameItem,GameInventory,SlotMarker)", new Site(5, 0x04000EDF, false)),
        new Target(0x060047AD, "System.Void ConsumableHelper/<>c::<InitAlcohol>b__5_3(GameItem,GameInventory,SlotMarker)", new Site(5, 0x04000EDF, false)),
        new Target(0x060047B0, "System.Void ConsumableHelper/<>c::<InitNicotine>b__6_3(GameItem,GameInventory,SlotMarker)", new Site(5, 0x04000EDF, false)),
        new Target(0x060047B3, "System.Void ConsumableHelper/<>c::<InitSynaprest>b__7_2(GameItem,GameInventory,SlotMarker)", new Site(5, 0x04000EDF, false)),
        new Target(0x060047B6, "System.Void ConsumableHelper/<>c::<InitImmunivax>b__8_2(GameItem,GameInventory,SlotMarker)", new Site(5, 0x04000EDF, false)),
        new Target(0x060047B8, "System.Void ConsumableHelper/<>c__DisplayClass4_0::<InitNarcoticRelief>b__2(GameItem,GameInventory,SlotMarker)", new Site(5, 0x04000EDF, false)),
        new Target(0x06004F72, "System.Void WineHelper/<>c::<InitDrinkableWine>b__39_0(GameItem,GameInventory,SlotMarker)", new Site(5, 0x04000EDF, false)),
        new Target(0x06005C2A, "System.Void DebugPanel/<>c::<AddProceduralDebugFunction>b__115_15()", new Site(10, 0x04000E7B, false), new Site(21, 0x04000E7B, true)),
    };

    // Audited against VERSION 101-Rev2 / Steam build 27211094; 83 methods / 162 field operands.
    private static Target[] BetaManifest() => NativePlatform.IsBetaRev4 ? Rev4Manifest() : new[]
    {
        new Target(0x060000C6, "System.Void EmporiumAnalytics::TrackStartingPerks()", new Site(86, 0x040012C5, false)),
        new Target(0x06000151, "System.Void DumpingGroundLocation::RefreshLabels()", new Site(27, 0x040012B1, false)),
        new Target(0x06000171, "System.Int32 HealthData::GetLuck()", new Site(12, 0x040012B1, false)),
        new Target(0x06000174, "System.Boolean HealthData::IsSeriouslyWounded()", new Site(5, 0x040012B1, false)),
        new Target(0x06000175, "System.Void HealthData::HandleNightlyWound()", new Site(5, 0x040012B1, false), new Site(21, 0x040012B1, false), new Site(38, 0x040012B1, false), new Site(55, 0x040012B1, false), new Site(74, 0x040012B1, false), new Site(91, 0x040012B1, false), new Site(108, 0x040012B1, false), new Site(154, 0x040012B1, false), new Site(178, 0x040012B1, false), new Site(198, 0x040012B1, false), new Site(214, 0x040012B1, false), new Site(237, 0x040012B1, false), new Site(255, 0x040012B1, false), new Site(271, 0x040012B1, false), new Site(288, 0x040012B1, false), new Site(339, 0x040012B1, false), new Site(431, 0x040012B1, false), new Site(454, 0x040012B1, false), new Site(503, 0x040012B1, false), new Site(592, 0x040012B1, false)),
        new Target(0x06000176, "System.Void HealthData::ReceiveMinorWound()", new Site(5, 0x040012B1, false), new Site(21, 0x040012B1, false), new Site(44, 0x040012B1, false)),
        new Target(0x06000177, "System.Void HealthData::ReceiveMajorWound()", new Site(5, 0x040012B1, false), new Site(21, 0x040012B1, false), new Site(44, 0x040012B1, false)),
        new Target(0x06000178, "System.Boolean HealthData::IsNicotineAddicted()", new Site(5, 0x040012C5, false)),
        new Target(0x06000179, "System.Boolean HealthData::IsAlcoholAddicted()", new Site(5, 0x040012C5, false)),
        new Target(0x0600017A, "System.Boolean HealthData::IsNarcoticAddicted()", new Site(5, 0x040012C5, false)),
        new Target(0x0600017B, "System.Boolean HealthData::IsGamblingAddicted()", new Site(5, 0x040012C5, false)),
        new Target(0x0600017C, "System.Boolean HealthData::IsSentinel()", new Site(5, 0x040012C5, false)),
        new Target(0x0600036B, "System.Boolean AquacultureItems::<InitMedicalRoe>g__CanUse|54_0(GameItem)", new Site(26, 0x040012B1, false)),
        new Target(0x06000A5E, "System.String AppraisalDebug::Block(System.String,System.Boolean)", new Site(258, 0x0400124C, false), new Site(280, 0x0400124C, true)),
        new Target(0x06000A77, "System.Boolean AppraisalItemRegistry::IsBlocked(AppraisalItemType,System.Int32)", new Site(5, 0x0400124C, false)),
        new Target(0x06000A7D, "System.Void AppraisalItemsWindow::SetAllowed(AppraisalItemType,System.Boolean)", new Site(34, 0x0400124C, false), new Site(55, 0x0400124C, true)),
        new Target(0x06000A7E, "System.Int32 AppraisalRankHelper::GetRank()", new Site(5, 0x04001248, false)),
        new Target(0x06000A8B, "System.Boolean AppraisalRankHelper::CanProgress()", new Site(13, 0x0400124A, false)),
        new Target(0x06000A8D, "System.Boolean AppraisalRankHelper::IsPromotionReady()", new Site(12, 0x04001249, false)),
        new Target(0x06000A8E, "System.Int32 AppraisalRankHelper::GetProgressPercent()", new Site(22, 0x04001249, false)),
        new Target(0x06000A8F, "System.Void AppraisalRankHelper::AddProgress(System.Single)", new Site(85, 0x04001249, false), new Site(103, 0x04001249, true), new Site(113, 0x04001249, false), new Site(138, 0x0400124B, true)),
        new Target(0x06000A93, "System.Void AppraisalRankHelper::HandlePromotionClient(StoreClientManager)", new Site(25, 0x0400124B, false)),
        new Target(0x06000A94, "System.Void AppraisalRankHelper::Promote()", new Site(20, 0x04001248, true), new Site(39, 0x04001249, true), new Site(50, 0x0400124B, true)),
        new Target(0x06000A96, "System.Void AppraisalRankHelper::SetRank(System.Int32)", new Site(27, 0x04001248, true), new Site(46, 0x04001249, true), new Site(57, 0x0400124B, true), new Site(68, 0x0400124A, true)),
        new Target(0x06000A97, "System.Void AppraisalRankHelper::DeclinePromotionForNow()", new Site(17, 0x0400124B, true)),
        new Target(0x06000A98, "System.Void AppraisalRankHelper::DeclinePromotionForGood()", new Site(6, 0x0400124A, true), new Site(17, 0x0400124B, true)),
        new Target(0x06000F4A, "System.Void LiquidLuckHelper::Drink(GameItem,GameInventory)", new Site(24, 0x040012B1, false), new Site(37, 0x040012B1, false)),
        new Target(0x06000FD2, "System.String LouOperativeHelper::PlayerName()", new Site(5, 0x040011E1, false)),
        new Target(0x060010C0, "StartingPerk MindReprogrammerHelper::FindIncompatibleActivePerk(StartingPerk)", new Site(5, 0x040012C5, false)),
        new Target(0x060010C3, "System.Void MindReprogrammerHelper::Apply(GameItem,StartingPerk)", new Site(70, 0x040012C5, false)),
        new Target(0x060010C4, "System.Void MindReprogrammerHelper::OnPerkAdded(System.String)", new Site(18, 0x040012B1, false), new Site(47, 0x040012B1, false), new Site(76, 0x040012B1, false), new Site(92, 0x040012B1, false)),
        new Target(0x060010C5, "System.Void MindReprogrammerHelper::OnPerkRemoved(System.String)", new Site(18, 0x040012B1, false), new Site(47, 0x040012B1, false), new Site(76, 0x040012B1, false), new Site(92, 0x040012B1, false)),
        new Target(0x06001427, "System.Void ScavHelper::ScavengeDumpingGrounds()", new Site(13, 0x04001282, false), new Site(27, 0x04001281, false), new Site(305, 0x04001282, false), new Site(312, 0x04001282, true), new Site(326, 0x04001281, false), new Site(333, 0x04001281, true), new Site(344, 0x04001280, false), new Site(351, 0x04001280, true)),
        new Target(0x06001431, "System.Void ScavHelper::ResetScavenging()", new Site(6, 0x04001280, true)),
        new Target(0x06001432, "System.Boolean ScavHelper::CanScavenge()", new Site(19, 0x040012B1, false)),
        new Target(0x06001434, "System.Int32 ScavHelper::GetScavTimeLeft()", new Site(10, 0x04001280, false)),
        new Target(0x06001435, "System.Single ScavHelper::GetMinorWoundChance()", new Site(46, 0x04001280, false)),
        new Target(0x06001436, "System.Single ScavHelper::GetMajorWoundChance()", new Site(46, 0x04001280, false)),
        new Target(0x06001498, "System.Boolean SpecialistHelper::IsActive()", new Site(12, 0x040012C5, false)),
        new Target(0x06001A3F, "System.Boolean StartingPerk::IsPerkActive(System.String)", new Site(9, 0x040012C5, false), new Site(45, 0x040012C5, false)),
        new Target(0x06001A40, "System.Void StartingPerk::RemovePerk(System.String)", new Site(9, 0x040012C5, false), new Site(38, 0x040012C5, false), new Site(60, 0x040012C5, false)),
        new Target(0x06001A41, "StartingPerk StartingPerk::GetPerkById(System.String)", new Site(9, 0x040012C5, false), new Site(38, 0x040012C5, false), new Site(60, 0x040012C5, false)),
        new Target(0x06001AB9, "System.Void StartingPerkContent::HandleNewGamePerk()", new Site(453, 0x040012B1, false), new Site(484, 0x040012B1, false)),
        new Target(0x06001AC9, "System.Void StartingPerkContent::HandleSecretAdmirerOnOpenShutter()", new Site(232, 0x040012B1, false)),
        new Target(0x06001C9A, "System.Void PlayerStore::.ctor()", new Site(205, 0x0400124B, true), new Site(216, 0x0400124C, true), new Site(598, 0x040012B1, true), new Site(631, 0x040012C5, true)),
        new Target(0x06001C9B, "System.Void PlayerStore::StartNewGame()", new Site(284, 0x040012B1, true), new Site(640, 0x04001281, true), new Site(648, 0x04001282, true), new Site(664, 0x040012C5, true), new Site(694, 0x040012B1, false)),
        new Target(0x06001CCA, "System.Void PlayerStore::EndNight()", new Site(531, 0x040012B1, false)),
        new Target(0x06001CD8, "System.Void PlayerStore::HandleAfterhourDebuff()", new Site(1, 0x040012B1, false)),
        new Target(0x06002203, "System.Int32 StoreClientManager::GetNormalCustomerCount()", new Site(149, 0x040012B1, false)),
        new Target(0x060023CF, "ItemFeature ItemFeatureList::AddictionBuyPenalty()", new Site(80, 0x040012B1, false)),
        new Target(0x060023D0, "ItemFeature ItemFeatureList::AddictionSellPenalty()", new Site(80, 0x040012B1, false)),
        new Target(0x06002556, "System.Void StoreShutterButton::EndAndClose()", new Site(78, 0x040012B1, false)),
        new Target(0x06002954, "System.Void AdvCalendarUIManager::OnStatusButtonClicked()", new Site(272, 0x040012C5, false)),
        new Target(0x06002A02, "System.Void DebugPanel::SetActiveAlcoholAddiction()", new Site(12, 0x040012C5, false), new Site(32, 0x040012B1, false), new Site(53, 0x040012B1, false)),
        new Target(0x06002BF1, "System.Void MapUIManager::OnGoingOutside(AfterhourLocation)", new Site(89, 0x040012B1, false)),
        new Target(0x06002BFD, "System.Void MapUIManager::UpdateScavUI()", new Site(20, 0x040012B1, false)),
        new Target(0x06002D61, "System.Void RunSummaryUI::BuildOverview(CustomUIBuilder,PlayerStore,RunStats)", new Site(1, 0x040012C5, false), new Site(12, 0x040012C5, false), new Site(87, 0x040012C5, false)),
        new Target(0x0600361F, "System.Void GameItem::OnAddedToClientArea()", new Site(69, 0x040012B1, false)),
        new Target(0x06003621, "System.Void GameItem::OnAddedToWeightedArea(System.Boolean)", new Site(159, 0x040012B1, false), new Site(296, 0x040012B1, false)),
        new Target(0x06004153, "System.Boolean ModHelper::IsStartingPerkActive(System.String)", new Site(12, 0x040012C5, false)),
        new Target(0x06004154, "System.Collections.Generic.List`1<System.String> ModHelper::GetStartingPerkIds()", new Site(18, 0x040012C5, false), new Site(32, 0x040012C5, false)),
        new Target(0x060046FE, "System.Void AquacultureItems/<>c::<InitMedicalRoe>b__54_3(GameItem,GameInventory,SlotMarker)", new Site(14, 0x040012B1, false), new Site(30, 0x040012B1, false), new Site(41, 0x040012B1, false), new Site(74, 0x040012B1, false)),
        new Target(0x060046FF, "System.Boolean AquacultureItems/<>c::<TilapiaSkinGraft>b__59_0(GameItem,GameInventory,SlotMarker)", new Site(13, 0x040012B1, false)),
        new Target(0x06004700, "System.Boolean AquacultureItems/<>c::<TilapiaSkinGraft>b__59_1(GameItem,GameInventory,SlotMarker)", new Site(13, 0x040012B1, false)),
        new Target(0x06004701, "System.Void AquacultureItems/<>c::<TilapiaSkinGraft>b__59_2(GameItem,GameInventory,SlotMarker)", new Site(5, 0x040012B1, false), new Site(21, 0x040012B1, false), new Site(32, 0x040012B1, false), new Site(65, 0x040012B1, false)),
        new Target(0x06004732, "System.Void FoodItemDirectory/<>c__DisplayClass9_0::<RedBeer>b__0(GameItem,GameInventory,SlotMarker)", new Site(5, 0x040012B1, false)),
        new Target(0x0600481A, "System.Boolean MedsItemDirectory/<>c::<Bandage>b__15_0(GameItem,GameInventory,SlotMarker)", new Site(13, 0x040012B1, false)),
        new Target(0x0600481B, "System.Boolean MedsItemDirectory/<>c::<Bandage>b__15_1(GameItem,GameInventory,SlotMarker)", new Site(13, 0x040012B1, false)),
        new Target(0x0600481C, "System.Void MedsItemDirectory/<>c::<Bandage>b__15_2(GameItem,GameInventory,SlotMarker)", new Site(5, 0x040012B1, false), new Site(27, 0x040012B1, false)),
        new Target(0x0600481D, "System.Boolean MedsItemDirectory/<>c::<HemostaticBandage>b__16_0(GameItem,GameInventory,SlotMarker)", new Site(13, 0x040012B1, false)),
        new Target(0x0600481E, "System.Boolean MedsItemDirectory/<>c::<HemostaticBandage>b__16_1(GameItem,GameInventory,SlotMarker)", new Site(13, 0x040012B1, false)),
        new Target(0x0600481F, "System.Void MedsItemDirectory/<>c::<HemostaticBandage>b__16_2(GameItem,GameInventory,SlotMarker)", new Site(5, 0x040012B1, false), new Site(21, 0x040012B1, false), new Site(50, 0x040012B1, false)),
        new Target(0x06004820, "System.Boolean MedsItemDirectory/<>c::<TopicalBandage>b__17_0(GameItem,GameInventory,SlotMarker)", new Site(13, 0x040012B1, false)),
        new Target(0x06004821, "System.Boolean MedsItemDirectory/<>c::<TopicalBandage>b__17_1(GameItem,GameInventory,SlotMarker)", new Site(13, 0x040012B1, false)),
        new Target(0x06004822, "System.Void MedsItemDirectory/<>c::<TopicalBandage>b__17_2(GameItem,GameInventory,SlotMarker)", new Site(5, 0x040012B1, false), new Site(21, 0x040012B1, false), new Site(50, 0x040012B1, false)),
        new Target(0x06004EAA, "System.Void ConsumableHelper/<>c::<InitNarcotic>b__3_3(GameItem,GameInventory,SlotMarker)", new Site(5, 0x040012B1, false)),
        new Target(0x06004EAF, "System.Void ConsumableHelper/<>c::<InitAlcohol>b__5_3(GameItem,GameInventory,SlotMarker)", new Site(5, 0x040012B1, false)),
        new Target(0x06004EB2, "System.Void ConsumableHelper/<>c::<InitNicotine>b__6_3(GameItem,GameInventory,SlotMarker)", new Site(5, 0x040012B1, false)),
        new Target(0x06004EB5, "System.Void ConsumableHelper/<>c::<InitSynaprest>b__7_2(GameItem,GameInventory,SlotMarker)", new Site(5, 0x040012B1, false)),
        new Target(0x06004EB8, "System.Void ConsumableHelper/<>c::<InitImmunivax>b__8_2(GameItem,GameInventory,SlotMarker)", new Site(5, 0x040012B1, false)),
        new Target(0x06004EBA, "System.Void ConsumableHelper/<>c__DisplayClass4_0::<InitNarcoticRelief>b__2(GameItem,GameInventory,SlotMarker)", new Site(5, 0x040012B1, false)),
        new Target(0x0600582C, "System.Void WineHelper/<>c::<InitDrinkableWine>b__39_0(GameItem,GameInventory,SlotMarker)", new Site(5, 0x040012B1, false)),
        new Target(0x0600658A, "System.Void DebugPanel/<>c::<AddProceduralDebugFunction>b__129_15()", new Site(10, 0x04001248, false), new Site(21, 0x04001248, true)),
    };

    // Steam public 27316719 (1.0.1.5). The whole-assembly scan includes generated methods.
    private static Target[] Public102Manifest() => new[]
    {
        new Target(0x060000C6, "System.Void EmporiumAnalytics::TrackStartingPerks()", new Site(86, 0x0400133F, false)),
        new Target(0x06000151, "System.Void DumpingGroundLocation::RefreshLabels()", new Site(27, 0x0400131E, false)),
        new Target(0x06000171, "System.Int32 HealthData::GetLuck()", new Site(12, 0x0400131E, false)),
        new Target(0x06000174, "System.Boolean HealthData::IsSeriouslyWounded()", new Site(5, 0x0400131E, false)),
        new Target(0x06000175, "System.Void HealthData::HandleNightlyWound()", new Site(5, 0x0400131E, false), new Site(21, 0x0400131E, false), new Site(38, 0x0400131E, false), new Site(55, 0x0400131E, false), new Site(74, 0x0400131E, false), new Site(91, 0x0400131E, false), new Site(108, 0x0400131E, false), new Site(154, 0x0400131E, false), new Site(178, 0x0400131E, false), new Site(198, 0x0400131E, false), new Site(214, 0x0400131E, false), new Site(237, 0x0400131E, false), new Site(255, 0x0400131E, false), new Site(271, 0x0400131E, false), new Site(288, 0x0400131E, false), new Site(339, 0x0400131E, false), new Site(431, 0x0400131E, false), new Site(454, 0x0400131E, false), new Site(503, 0x0400131E, false), new Site(592, 0x0400131E, false)),
        new Target(0x06000176, "System.Void HealthData::ReceiveMinorWound()", new Site(5, 0x0400131E, false), new Site(21, 0x0400131E, false), new Site(44, 0x0400131E, false)),
        new Target(0x06000177, "System.Void HealthData::ReceiveMajorWound()", new Site(5, 0x0400131E, false), new Site(21, 0x0400131E, false), new Site(44, 0x0400131E, false)),
        new Target(0x06000178, "System.Boolean HealthData::IsNicotineAddicted()", new Site(5, 0x0400133F, false)),
        new Target(0x06000179, "System.Boolean HealthData::IsAlcoholAddicted()", new Site(5, 0x0400133F, false)),
        new Target(0x0600017A, "System.Boolean HealthData::IsNarcoticAddicted()", new Site(5, 0x0400133F, false)),
        new Target(0x0600017B, "System.Boolean HealthData::IsGamblingAddicted()", new Site(5, 0x0400133F, false)),
        new Target(0x0600017C, "System.Boolean HealthData::IsSentinel()", new Site(5, 0x0400133F, false)),
        new Target(0x06000371, "System.Boolean AquacultureItems::<InitMedicalRoe>g__CanUse|54_0(GameItem)", new Site(26, 0x0400131E, false)),
        new Target(0x06004837, "System.Void AquacultureItems/<>c::<InitMedicalRoe>b__54_3(GameItem,GameInventory,SlotMarker)", new Site(14, 0x0400131E, false), new Site(30, 0x0400131E, false), new Site(41, 0x0400131E, false), new Site(74, 0x0400131E, false)),
        new Target(0x06004838, "System.Boolean AquacultureItems/<>c::<TilapiaSkinGraft>b__59_0(GameItem,GameInventory,SlotMarker)", new Site(13, 0x0400131E, false)),
        new Target(0x06004839, "System.Boolean AquacultureItems/<>c::<TilapiaSkinGraft>b__59_1(GameItem,GameInventory,SlotMarker)", new Site(13, 0x0400131E, false)),
        new Target(0x0600483A, "System.Void AquacultureItems/<>c::<TilapiaSkinGraft>b__59_2(GameItem,GameInventory,SlotMarker)", new Site(5, 0x0400131E, false), new Site(21, 0x0400131E, false), new Site(32, 0x0400131E, false), new Site(65, 0x0400131E, false)),
        new Target(0x0600486B, "System.Void FoodItemDirectory/<>c__DisplayClass9_0::<RedBeer>b__0(GameItem,GameInventory,SlotMarker)", new Site(5, 0x0400131E, false)),
        new Target(0x0600494D, "System.Boolean MedsItemDirectory/<>c::<Bandage>b__15_0(GameItem,GameInventory,SlotMarker)", new Site(13, 0x0400131E, false)),
        new Target(0x0600494E, "System.Boolean MedsItemDirectory/<>c::<Bandage>b__15_1(GameItem,GameInventory,SlotMarker)", new Site(13, 0x0400131E, false)),
        new Target(0x0600494F, "System.Void MedsItemDirectory/<>c::<Bandage>b__15_2(GameItem,GameInventory,SlotMarker)", new Site(5, 0x0400131E, false), new Site(27, 0x0400131E, false)),
        new Target(0x06004950, "System.Boolean MedsItemDirectory/<>c::<HemostaticBandage>b__16_0(GameItem,GameInventory,SlotMarker)", new Site(13, 0x0400131E, false)),
        new Target(0x06004951, "System.Boolean MedsItemDirectory/<>c::<HemostaticBandage>b__16_1(GameItem,GameInventory,SlotMarker)", new Site(13, 0x0400131E, false)),
        new Target(0x06004952, "System.Void MedsItemDirectory/<>c::<HemostaticBandage>b__16_2(GameItem,GameInventory,SlotMarker)", new Site(5, 0x0400131E, false), new Site(21, 0x0400131E, false), new Site(50, 0x0400131E, false)),
        new Target(0x06004953, "System.Boolean MedsItemDirectory/<>c::<TopicalBandage>b__17_0(GameItem,GameInventory,SlotMarker)", new Site(13, 0x0400131E, false)),
        new Target(0x06004954, "System.Boolean MedsItemDirectory/<>c::<TopicalBandage>b__17_1(GameItem,GameInventory,SlotMarker)", new Site(13, 0x0400131E, false)),
        new Target(0x06004955, "System.Void MedsItemDirectory/<>c::<TopicalBandage>b__17_2(GameItem,GameInventory,SlotMarker)", new Site(5, 0x0400131E, false), new Site(21, 0x0400131E, false), new Site(50, 0x0400131E, false)),
        new Target(0x06000A5A, "System.String AppraisalDebug::Block(System.String,System.Boolean)", new Site(258, 0x040012B7, false), new Site(280, 0x040012B7, true)),
        new Target(0x06000A73, "System.Boolean AppraisalItemRegistry::IsBlocked(AppraisalItemType,System.Int32)", new Site(5, 0x040012B7, false)),
        new Target(0x06000A79, "System.Void AppraisalItemsWindow::SetAllowed(AppraisalItemType,System.Boolean)", new Site(34, 0x040012B7, false), new Site(55, 0x040012B7, true)),
        new Target(0x06000A7A, "System.Int32 AppraisalRankHelper::GetRank()", new Site(5, 0x040012B3, false)),
        new Target(0x06000A87, "System.Boolean AppraisalRankHelper::CanProgress()", new Site(13, 0x040012B5, false)),
        new Target(0x06000A89, "System.Boolean AppraisalRankHelper::IsPromotionReady()", new Site(12, 0x040012B4, false)),
        new Target(0x06000A8A, "System.Int32 AppraisalRankHelper::GetProgressPercent()", new Site(22, 0x040012B4, false)),
        new Target(0x06000A8B, "System.Void AppraisalRankHelper::AddProgress(System.Single)", new Site(85, 0x040012B4, false), new Site(103, 0x040012B4, true), new Site(113, 0x040012B4, false), new Site(138, 0x040012B6, true)),
        new Target(0x06000A8F, "System.Void AppraisalRankHelper::HandlePromotionClient(StoreClientManager)", new Site(25, 0x040012B6, false)),
        new Target(0x06000A90, "System.Void AppraisalRankHelper::Promote()", new Site(20, 0x040012B3, true), new Site(39, 0x040012B4, true), new Site(50, 0x040012B6, true)),
        new Target(0x06000A92, "System.Void AppraisalRankHelper::SetRank(System.Int32)", new Site(27, 0x040012B3, true), new Site(46, 0x040012B4, true), new Site(57, 0x040012B6, true), new Site(68, 0x040012B5, true)),
        new Target(0x06000A93, "System.Void AppraisalRankHelper::DeclinePromotionForNow()", new Site(17, 0x040012B6, true)),
        new Target(0x06000A94, "System.Void AppraisalRankHelper::DeclinePromotionForGood()", new Site(6, 0x040012B5, true), new Site(17, 0x040012B6, true)),
        new Target(0x06004FE7, "System.Void ConsumableHelper/<>c::<InitNarcotic>b__3_3(GameItem,GameInventory,SlotMarker)", new Site(5, 0x0400131E, false)),
        new Target(0x06004FEC, "System.Void ConsumableHelper/<>c::<InitAlcohol>b__5_3(GameItem,GameInventory,SlotMarker)", new Site(5, 0x0400131E, false)),
        new Target(0x06004FEF, "System.Void ConsumableHelper/<>c::<InitNicotine>b__6_3(GameItem,GameInventory,SlotMarker)", new Site(5, 0x0400131E, false)),
        new Target(0x06004FF2, "System.Void ConsumableHelper/<>c::<InitSynaprest>b__7_2(GameItem,GameInventory,SlotMarker)", new Site(5, 0x0400131E, false)),
        new Target(0x06004FF5, "System.Void ConsumableHelper/<>c::<InitImmunivax>b__8_2(GameItem,GameInventory,SlotMarker)", new Site(5, 0x0400131E, false)),
        new Target(0x06004FF7, "System.Void ConsumableHelper/<>c__DisplayClass4_0::<InitNarcoticRelief>b__2(GameItem,GameInventory,SlotMarker)", new Site(5, 0x0400131E, false)),
        new Target(0x06000F74, "System.Void LiquidLuckHelper::Drink(GameItem,GameInventory)", new Site(24, 0x0400131E, false), new Site(37, 0x0400131E, false)),
        new Target(0x06001000, "System.String LouOperativeHelper::PlayerName()", new Site(5, 0x0400124B, false)),
        new Target(0x060010F2, "StartingPerk MindReprogrammerHelper::FindIncompatibleActivePerk(StartingPerk)", new Site(5, 0x0400133F, false)),
        new Target(0x060010F5, "System.Void MindReprogrammerHelper::Apply(GameItem,StartingPerk)", new Site(70, 0x0400133F, false)),
        new Target(0x060010F6, "System.Void MindReprogrammerHelper::OnPerkAdded(System.String)", new Site(18, 0x0400131E, false), new Site(47, 0x0400131E, false), new Site(76, 0x0400131E, false), new Site(92, 0x0400131E, false)),
        new Target(0x060010F7, "System.Void MindReprogrammerHelper::OnPerkRemoved(System.String)", new Site(18, 0x0400131E, false), new Site(47, 0x0400131E, false), new Site(76, 0x0400131E, false), new Site(92, 0x0400131E, false)),
        new Target(0x0600145E, "System.Void ScavHelper::ScavengeDumpingGrounds()", new Site(13, 0x040012ED, false), new Site(27, 0x040012EC, false), new Site(305, 0x040012ED, false), new Site(312, 0x040012ED, true), new Site(326, 0x040012EC, false), new Site(333, 0x040012EC, true), new Site(344, 0x040012EB, false), new Site(351, 0x040012EB, true)),
        new Target(0x06001468, "System.Void ScavHelper::ResetScavenging()", new Site(6, 0x040012EB, true)),
        new Target(0x06001469, "System.Boolean ScavHelper::CanScavenge()", new Site(19, 0x0400131E, false)),
        new Target(0x0600146B, "System.Int32 ScavHelper::GetScavTimeLeft()", new Site(10, 0x040012EB, false)),
        new Target(0x0600146C, "System.Single ScavHelper::GetMinorWoundChance()", new Site(46, 0x040012EB, false)),
        new Target(0x0600146D, "System.Single ScavHelper::GetMajorWoundChance()", new Site(46, 0x040012EB, false)),
        new Target(0x060014D2, "System.Boolean SpecialistHelper::IsActive()", new Site(12, 0x0400133F, false)),
        new Target(0x060059A6, "System.Void WineHelper/<>c::<InitDrinkableWine>b__39_0(GameItem,GameInventory,SlotMarker)", new Site(5, 0x0400131E, false)),
        new Target(0x06001AE4, "System.Boolean StartingPerk::IsPerkActive(System.String)", new Site(9, 0x0400133F, false), new Site(45, 0x0400133F, false)),
        new Target(0x06001AE5, "System.Void StartingPerk::RemovePerk(System.String)", new Site(9, 0x0400133F, false), new Site(38, 0x0400133F, false), new Site(60, 0x0400133F, false)),
        new Target(0x06001AE6, "StartingPerk StartingPerk::GetPerkById(System.String)", new Site(9, 0x0400133F, false), new Site(38, 0x0400133F, false), new Site(60, 0x0400133F, false)),
        new Target(0x06001B5E, "System.Void StartingPerkContent::HandleNewGamePerk()", new Site(458, 0x0400131E, false), new Site(489, 0x0400131E, false)),
        new Target(0x06001B6E, "System.Void StartingPerkContent::HandleSecretAdmirerOnOpenShutter()", new Site(242, 0x0400131E, false)),
        new Target(0x06001D4C, "System.Void PlayerStore::.ctor()", new Site(216, 0x040012B6, true), new Site(227, 0x040012B7, true), new Site(620, 0x0400131E, true), new Site(653, 0x0400133F, true)),
        new Target(0x06001D4D, "System.Void PlayerStore::StartNewGame()", new Site(295, 0x0400131E, true), new Site(651, 0x040012EC, true), new Site(659, 0x040012ED, true), new Site(675, 0x0400133F, true), new Site(705, 0x0400131E, false)),
        new Target(0x06001D7E, "System.Void PlayerStore::EndNight()", new Site(549, 0x0400131E, false)),
        new Target(0x06001D8C, "System.Void PlayerStore::HandleAfterhourDebuff()", new Site(1, 0x0400131E, false)),
        new Target(0x060022C2, "System.Int32 StoreClientManager::GetNormalCustomerCount()", new Site(149, 0x0400131E, false)),
        new Target(0x06002496, "ItemFeature ItemFeatureList::AddictionBuyPenalty()", new Site(80, 0x0400131E, false)),
        new Target(0x06002497, "ItemFeature ItemFeatureList::AddictionSellPenalty()", new Site(80, 0x0400131E, false)),
        new Target(0x0600263C, "System.Void StoreShutterButton::EndAndClose()", new Site(78, 0x0400131E, false)),
        new Target(0x06002A41, "System.Void AdvCalendarUIManager::OnStatusButtonClicked()", new Site(272, 0x0400133F, false)),
        new Target(0x06002AFA, "System.Void DebugPanel::SetActiveAlcoholAddiction()", new Site(12, 0x0400133F, false), new Site(32, 0x0400131E, false), new Site(53, 0x0400131E, false)),
        new Target(0x06006737, "System.Void DebugPanel/<>c::<AddProceduralDebugFunction>b__129_15()", new Site(10, 0x040012B3, false), new Site(21, 0x040012B3, true)),
        new Target(0x06002CF0, "System.Void MapUIManager::OnGoingOutside(AfterhourLocation)", new Site(89, 0x0400131E, false)),
        new Target(0x06002CFC, "System.Void MapUIManager::UpdateScavUI()", new Site(20, 0x0400131E, false)),
        new Target(0x06002E61, "System.Void RunSummaryUI::BuildOverview(CustomUIBuilder,PlayerStore,RunStats)", new Site(1, 0x0400133F, false), new Site(12, 0x0400133F, false), new Site(76, 0x0400133F, false), new Site(157, 0x0400133F, false)),
        new Target(0x06003724, "System.Void GameItem::OnAddedToClientArea()", new Site(69, 0x0400131E, false)),
        new Target(0x06003726, "System.Void GameItem::OnAddedToWeightedArea(System.Boolean)", new Site(159, 0x0400131E, false), new Site(296, 0x0400131E, false)),
        new Target(0x0600425E, "System.Boolean ModHelper::IsStartingPerkActive(System.String)", new Site(12, 0x0400133F, false)),
        new Target(0x0600425F, "System.Collections.Generic.List`1<System.String> ModHelper::GetStartingPerkIds()", new Site(18, 0x0400133F, false), new Site(32, 0x0400133F, false)),
    };

    private static Target[] Rev5Manifest() => new[]
    {
        new Target(0x060000C6, "System.Void EmporiumAnalytics::TrackStartingPerks()", new Site(86, 0x040012D3, false)),
        new Target(0x06000151, "System.Void DumpingGroundLocation::RefreshLabels()", new Site(27, 0x040012BF, false)),
        new Target(0x06000171, "System.Int32 HealthData::GetLuck()", new Site(12, 0x040012BF, false)),
        new Target(0x06000174, "System.Boolean HealthData::IsSeriouslyWounded()", new Site(5, 0x040012BF, false)),
        new Target(0x06000175, "System.Void HealthData::HandleNightlyWound()", new Site(5, 0x040012BF, false), new Site(21, 0x040012BF, false), new Site(38, 0x040012BF, false), new Site(55, 0x040012BF, false), new Site(74, 0x040012BF, false), new Site(91, 0x040012BF, false), new Site(108, 0x040012BF, false), new Site(154, 0x040012BF, false), new Site(178, 0x040012BF, false), new Site(198, 0x040012BF, false), new Site(214, 0x040012BF, false), new Site(237, 0x040012BF, false), new Site(255, 0x040012BF, false), new Site(271, 0x040012BF, false), new Site(288, 0x040012BF, false), new Site(339, 0x040012BF, false), new Site(431, 0x040012BF, false), new Site(454, 0x040012BF, false), new Site(503, 0x040012BF, false), new Site(592, 0x040012BF, false)),
        new Target(0x06000176, "System.Void HealthData::ReceiveMinorWound()", new Site(5, 0x040012BF, false), new Site(21, 0x040012BF, false), new Site(44, 0x040012BF, false)),
        new Target(0x06000177, "System.Void HealthData::ReceiveMajorWound()", new Site(5, 0x040012BF, false), new Site(21, 0x040012BF, false), new Site(44, 0x040012BF, false)),
        new Target(0x06000178, "System.Boolean HealthData::IsNicotineAddicted()", new Site(5, 0x040012D3, false)),
        new Target(0x06000179, "System.Boolean HealthData::IsAlcoholAddicted()", new Site(5, 0x040012D3, false)),
        new Target(0x0600017A, "System.Boolean HealthData::IsNarcoticAddicted()", new Site(5, 0x040012D3, false)),
        new Target(0x0600017B, "System.Boolean HealthData::IsGamblingAddicted()", new Site(5, 0x040012D3, false)),
        new Target(0x0600017C, "System.Boolean HealthData::IsSentinel()", new Site(5, 0x040012D3, false)),
        new Target(0x0600036B, "System.Boolean AquacultureItems::<InitMedicalRoe>g__CanUse|54_0(GameItem)", new Site(26, 0x040012BF, false)),
        new Target(0x06000A58, "System.String AppraisalDebug::Block(System.String,System.Boolean)", new Site(258, 0x04001258, false), new Site(280, 0x04001258, true)),
        new Target(0x06000A71, "System.Boolean AppraisalItemRegistry::IsBlocked(AppraisalItemType,System.Int32)", new Site(5, 0x04001258, false)),
        new Target(0x06000A77, "System.Void AppraisalItemsWindow::SetAllowed(AppraisalItemType,System.Boolean)", new Site(34, 0x04001258, false), new Site(55, 0x04001258, true)),
        new Target(0x06000A78, "System.Int32 AppraisalRankHelper::GetRank()", new Site(5, 0x04001254, false)),
        new Target(0x06000A85, "System.Boolean AppraisalRankHelper::CanProgress()", new Site(13, 0x04001256, false)),
        new Target(0x06000A87, "System.Boolean AppraisalRankHelper::IsPromotionReady()", new Site(12, 0x04001255, false)),
        new Target(0x06000A88, "System.Int32 AppraisalRankHelper::GetProgressPercent()", new Site(22, 0x04001255, false)),
        new Target(0x06000A89, "System.Void AppraisalRankHelper::AddProgress(System.Single)", new Site(85, 0x04001255, false), new Site(103, 0x04001255, true), new Site(113, 0x04001255, false), new Site(138, 0x04001257, true)),
        new Target(0x06000A8D, "System.Void AppraisalRankHelper::HandlePromotionClient(StoreClientManager)", new Site(25, 0x04001257, false)),
        new Target(0x06000A8E, "System.Void AppraisalRankHelper::Promote()", new Site(20, 0x04001254, true), new Site(39, 0x04001255, true), new Site(50, 0x04001257, true)),
        new Target(0x06000A90, "System.Void AppraisalRankHelper::SetRank(System.Int32)", new Site(27, 0x04001254, true), new Site(46, 0x04001255, true), new Site(57, 0x04001257, true), new Site(68, 0x04001256, true)),
        new Target(0x06000A91, "System.Void AppraisalRankHelper::DeclinePromotionForNow()", new Site(17, 0x04001257, true)),
        new Target(0x06000A92, "System.Void AppraisalRankHelper::DeclinePromotionForGood()", new Site(6, 0x04001256, true), new Site(17, 0x04001257, true)),
        new Target(0x06000F4D, "System.Void LiquidLuckHelper::Drink(GameItem,GameInventory)", new Site(24, 0x040012BF, false), new Site(37, 0x040012BF, false)),
        new Target(0x06000FD5, "System.String LouOperativeHelper::PlayerName()", new Site(5, 0x040011EC, false)),
        new Target(0x060010C3, "StartingPerk MindReprogrammerHelper::FindIncompatibleActivePerk(StartingPerk)", new Site(5, 0x040012D3, false)),
        new Target(0x060010C6, "System.Void MindReprogrammerHelper::Apply(GameItem,StartingPerk)", new Site(70, 0x040012D3, false)),
        new Target(0x060010C7, "System.Void MindReprogrammerHelper::OnPerkAdded(System.String)", new Site(18, 0x040012BF, false), new Site(47, 0x040012BF, false), new Site(76, 0x040012BF, false), new Site(92, 0x040012BF, false)),
        new Target(0x060010C8, "System.Void MindReprogrammerHelper::OnPerkRemoved(System.String)", new Site(18, 0x040012BF, false), new Site(47, 0x040012BF, false), new Site(76, 0x040012BF, false), new Site(92, 0x040012BF, false)),
        new Target(0x0600142D, "System.Void ScavHelper::ScavengeDumpingGrounds()", new Site(13, 0x0400128E, false), new Site(27, 0x0400128D, false), new Site(305, 0x0400128E, false), new Site(312, 0x0400128E, true), new Site(326, 0x0400128D, false), new Site(333, 0x0400128D, true), new Site(344, 0x0400128C, false), new Site(351, 0x0400128C, true)),
        new Target(0x06001437, "System.Void ScavHelper::ResetScavenging()", new Site(6, 0x0400128C, true)),
        new Target(0x06001438, "System.Boolean ScavHelper::CanScavenge()", new Site(19, 0x040012BF, false)),
        new Target(0x0600143A, "System.Int32 ScavHelper::GetScavTimeLeft()", new Site(10, 0x0400128C, false)),
        new Target(0x0600143B, "System.Single ScavHelper::GetMinorWoundChance()", new Site(46, 0x0400128C, false)),
        new Target(0x0600143C, "System.Single ScavHelper::GetMajorWoundChance()", new Site(46, 0x0400128C, false)),
        new Target(0x060014A1, "System.Boolean SpecialistHelper::IsActive()", new Site(12, 0x040012D3, false)),
        new Target(0x06001A4D, "System.Boolean StartingPerk::IsPerkActive(System.String)", new Site(9, 0x040012D3, false), new Site(45, 0x040012D3, false)),
        new Target(0x06001A4E, "System.Void StartingPerk::RemovePerk(System.String)", new Site(9, 0x040012D3, false), new Site(38, 0x040012D3, false), new Site(60, 0x040012D3, false)),
        new Target(0x06001A4F, "StartingPerk StartingPerk::GetPerkById(System.String)", new Site(9, 0x040012D3, false), new Site(38, 0x040012D3, false), new Site(60, 0x040012D3, false)),
        new Target(0x06001AC7, "System.Void StartingPerkContent::HandleNewGamePerk()", new Site(458, 0x040012BF, false), new Site(489, 0x040012BF, false)),
        new Target(0x06001AD7, "System.Void StartingPerkContent::HandleSecretAdmirerOnOpenShutter()", new Site(232, 0x040012BF, false)),
        new Target(0x06001CAE, "System.Void PlayerStore::.ctor()", new Site(216, 0x04001257, true), new Site(227, 0x04001258, true), new Site(609, 0x040012BF, true), new Site(642, 0x040012D3, true)),
        new Target(0x06001CAF, "System.Void PlayerStore::StartNewGame()", new Site(295, 0x040012BF, true), new Site(651, 0x0400128D, true), new Site(659, 0x0400128E, true), new Site(675, 0x040012D3, true), new Site(705, 0x040012BF, false)),
        new Target(0x06001CDF, "System.Void PlayerStore::EndNight()", new Site(531, 0x040012BF, false)),
        new Target(0x06001CED, "System.Void PlayerStore::HandleAfterhourDebuff()", new Site(1, 0x040012BF, false)),
        new Target(0x0600221C, "System.Int32 StoreClientManager::GetNormalCustomerCount()", new Site(149, 0x040012BF, false)),
        new Target(0x060023E8, "ItemFeature ItemFeatureList::AddictionBuyPenalty()", new Site(80, 0x040012BF, false)),
        new Target(0x060023E9, "ItemFeature ItemFeatureList::AddictionSellPenalty()", new Site(80, 0x040012BF, false)),
        new Target(0x0600256F, "System.Void StoreShutterButton::EndAndClose()", new Site(78, 0x040012BF, false)),
        new Target(0x0600296E, "System.Void AdvCalendarUIManager::OnStatusButtonClicked()", new Site(272, 0x040012D3, false)),
        new Target(0x06002A1C, "System.Void DebugPanel::SetActiveAlcoholAddiction()", new Site(12, 0x040012D3, false), new Site(32, 0x040012BF, false), new Site(53, 0x040012BF, false)),
        new Target(0x06002C0B, "System.Void MapUIManager::OnGoingOutside(AfterhourLocation)", new Site(89, 0x040012BF, false)),
        new Target(0x06002C17, "System.Void MapUIManager::UpdateScavUI()", new Site(20, 0x040012BF, false)),
        new Target(0x06002D7C, "System.Void RunSummaryUI::BuildOverview(CustomUIBuilder,PlayerStore,RunStats)", new Site(1, 0x040012D3, false), new Site(12, 0x040012D3, false), new Site(76, 0x040012D3, false), new Site(157, 0x040012D3, false)),
        new Target(0x0600363B, "System.Void GameItem::OnAddedToClientArea()", new Site(69, 0x040012BF, false)),
        new Target(0x0600363D, "System.Void GameItem::OnAddedToWeightedArea(System.Boolean)", new Site(159, 0x040012BF, false), new Site(296, 0x040012BF, false)),
        new Target(0x06004170, "System.Boolean ModHelper::IsStartingPerkActive(System.String)", new Site(12, 0x040012D3, false)),
        new Target(0x06004171, "System.Collections.Generic.List`1<System.String> ModHelper::GetStartingPerkIds()", new Site(18, 0x040012D3, false), new Site(32, 0x040012D3, false)),
        new Target(0x06004729, "System.Void AquacultureItems/<>c::<InitMedicalRoe>b__54_3(GameItem,GameInventory,SlotMarker)", new Site(14, 0x040012BF, false), new Site(30, 0x040012BF, false), new Site(41, 0x040012BF, false), new Site(74, 0x040012BF, false)),
        new Target(0x0600472A, "System.Boolean AquacultureItems/<>c::<TilapiaSkinGraft>b__59_0(GameItem,GameInventory,SlotMarker)", new Site(13, 0x040012BF, false)),
        new Target(0x0600472B, "System.Boolean AquacultureItems/<>c::<TilapiaSkinGraft>b__59_1(GameItem,GameInventory,SlotMarker)", new Site(13, 0x040012BF, false)),
        new Target(0x0600472C, "System.Void AquacultureItems/<>c::<TilapiaSkinGraft>b__59_2(GameItem,GameInventory,SlotMarker)", new Site(5, 0x040012BF, false), new Site(21, 0x040012BF, false), new Site(32, 0x040012BF, false), new Site(65, 0x040012BF, false)),
        new Target(0x0600475D, "System.Void FoodItemDirectory/<>c__DisplayClass9_0::<RedBeer>b__0(GameItem,GameInventory,SlotMarker)", new Site(5, 0x040012BF, false)),
        new Target(0x06004845, "System.Boolean MedsItemDirectory/<>c::<Bandage>b__15_0(GameItem,GameInventory,SlotMarker)", new Site(13, 0x040012BF, false)),
        new Target(0x06004846, "System.Boolean MedsItemDirectory/<>c::<Bandage>b__15_1(GameItem,GameInventory,SlotMarker)", new Site(13, 0x040012BF, false)),
        new Target(0x06004847, "System.Void MedsItemDirectory/<>c::<Bandage>b__15_2(GameItem,GameInventory,SlotMarker)", new Site(5, 0x040012BF, false), new Site(27, 0x040012BF, false)),
        new Target(0x06004848, "System.Boolean MedsItemDirectory/<>c::<HemostaticBandage>b__16_0(GameItem,GameInventory,SlotMarker)", new Site(13, 0x040012BF, false)),
        new Target(0x06004849, "System.Boolean MedsItemDirectory/<>c::<HemostaticBandage>b__16_1(GameItem,GameInventory,SlotMarker)", new Site(13, 0x040012BF, false)),
        new Target(0x0600484A, "System.Void MedsItemDirectory/<>c::<HemostaticBandage>b__16_2(GameItem,GameInventory,SlotMarker)", new Site(5, 0x040012BF, false), new Site(21, 0x040012BF, false), new Site(50, 0x040012BF, false)),
        new Target(0x0600484B, "System.Boolean MedsItemDirectory/<>c::<TopicalBandage>b__17_0(GameItem,GameInventory,SlotMarker)", new Site(13, 0x040012BF, false)),
        new Target(0x0600484C, "System.Boolean MedsItemDirectory/<>c::<TopicalBandage>b__17_1(GameItem,GameInventory,SlotMarker)", new Site(13, 0x040012BF, false)),
        new Target(0x0600484D, "System.Void MedsItemDirectory/<>c::<TopicalBandage>b__17_2(GameItem,GameInventory,SlotMarker)", new Site(5, 0x040012BF, false), new Site(21, 0x040012BF, false), new Site(50, 0x040012BF, false)),
        new Target(0x06004ED5, "System.Void ConsumableHelper/<>c::<InitNarcotic>b__3_3(GameItem,GameInventory,SlotMarker)", new Site(5, 0x040012BF, false)),
        new Target(0x06004EDA, "System.Void ConsumableHelper/<>c::<InitAlcohol>b__5_3(GameItem,GameInventory,SlotMarker)", new Site(5, 0x040012BF, false)),
        new Target(0x06004EDD, "System.Void ConsumableHelper/<>c::<InitNicotine>b__6_3(GameItem,GameInventory,SlotMarker)", new Site(5, 0x040012BF, false)),
        new Target(0x06004EE0, "System.Void ConsumableHelper/<>c::<InitSynaprest>b__7_2(GameItem,GameInventory,SlotMarker)", new Site(5, 0x040012BF, false)),
        new Target(0x06004EE3, "System.Void ConsumableHelper/<>c::<InitImmunivax>b__8_2(GameItem,GameInventory,SlotMarker)", new Site(5, 0x040012BF, false)),
        new Target(0x06004EE5, "System.Void ConsumableHelper/<>c__DisplayClass4_0::<InitNarcoticRelief>b__2(GameItem,GameInventory,SlotMarker)", new Site(5, 0x040012BF, false)),
        new Target(0x0600585F, "System.Void WineHelper/<>c::<InitDrinkableWine>b__39_0(GameItem,GameInventory,SlotMarker)", new Site(5, 0x040012BF, false)),
        new Target(0x060065D0, "System.Void DebugPanel/<>c::<AddProceduralDebugFunction>b__129_15()", new Site(10, 0x04001254, false), new Site(21, 0x04001254, true)),
    };

    // Audited against Steam build 27276218 (1.0.1.4).
    private static Target[] Rev4Manifest() => new[]
    {
        new Target(0x060000C6, "System.Void EmporiumAnalytics::TrackStartingPerks()", new Site(86, 0x040012D2, false)),
        new Target(0x06000151, "System.Void DumpingGroundLocation::RefreshLabels()", new Site(27, 0x040012BE, false)),
        new Target(0x06000171, "System.Int32 HealthData::GetLuck()", new Site(12, 0x040012BE, false)),
        new Target(0x06000174, "System.Boolean HealthData::IsSeriouslyWounded()", new Site(5, 0x040012BE, false)),
        new Target(0x06000175, "System.Void HealthData::HandleNightlyWound()", new Site(5, 0x040012BE, false), new Site(21, 0x040012BE, false), new Site(38, 0x040012BE, false), new Site(55, 0x040012BE, false), new Site(74, 0x040012BE, false), new Site(91, 0x040012BE, false), new Site(108, 0x040012BE, false), new Site(154, 0x040012BE, false), new Site(178, 0x040012BE, false), new Site(198, 0x040012BE, false), new Site(214, 0x040012BE, false), new Site(237, 0x040012BE, false), new Site(255, 0x040012BE, false), new Site(271, 0x040012BE, false), new Site(288, 0x040012BE, false), new Site(339, 0x040012BE, false), new Site(431, 0x040012BE, false), new Site(454, 0x040012BE, false), new Site(503, 0x040012BE, false), new Site(592, 0x040012BE, false)),
        new Target(0x06000176, "System.Void HealthData::ReceiveMinorWound()", new Site(5, 0x040012BE, false), new Site(21, 0x040012BE, false), new Site(44, 0x040012BE, false)),
        new Target(0x06000177, "System.Void HealthData::ReceiveMajorWound()", new Site(5, 0x040012BE, false), new Site(21, 0x040012BE, false), new Site(44, 0x040012BE, false)),
        new Target(0x06000178, "System.Boolean HealthData::IsNicotineAddicted()", new Site(5, 0x040012D2, false)),
        new Target(0x06000179, "System.Boolean HealthData::IsAlcoholAddicted()", new Site(5, 0x040012D2, false)),
        new Target(0x0600017A, "System.Boolean HealthData::IsNarcoticAddicted()", new Site(5, 0x040012D2, false)),
        new Target(0x0600017B, "System.Boolean HealthData::IsGamblingAddicted()", new Site(5, 0x040012D2, false)),
        new Target(0x0600017C, "System.Boolean HealthData::IsSentinel()", new Site(5, 0x040012D2, false)),
        new Target(0x0600036B, "System.Boolean AquacultureItems::<InitMedicalRoe>g__CanUse|54_0(GameItem)", new Site(26, 0x040012BE, false)),
        new Target(0x06000A60, "System.String AppraisalDebug::Block(System.String,System.Boolean)", new Site(258, 0x04001257, false), new Site(280, 0x04001257, true)),
        new Target(0x06000A79, "System.Boolean AppraisalItemRegistry::IsBlocked(AppraisalItemType,System.Int32)", new Site(5, 0x04001257, false)),
        new Target(0x06000A7F, "System.Void AppraisalItemsWindow::SetAllowed(AppraisalItemType,System.Boolean)", new Site(34, 0x04001257, false), new Site(55, 0x04001257, true)),
        new Target(0x06000A80, "System.Int32 AppraisalRankHelper::GetRank()", new Site(5, 0x04001253, false)),
        new Target(0x06000A8D, "System.Boolean AppraisalRankHelper::CanProgress()", new Site(13, 0x04001255, false)),
        new Target(0x06000A8F, "System.Boolean AppraisalRankHelper::IsPromotionReady()", new Site(12, 0x04001254, false)),
        new Target(0x06000A90, "System.Int32 AppraisalRankHelper::GetProgressPercent()", new Site(22, 0x04001254, false)),
        new Target(0x06000A91, "System.Void AppraisalRankHelper::AddProgress(System.Single)", new Site(85, 0x04001254, false), new Site(103, 0x04001254, true), new Site(113, 0x04001254, false), new Site(138, 0x04001256, true)),
        new Target(0x06000A95, "System.Void AppraisalRankHelper::HandlePromotionClient(StoreClientManager)", new Site(25, 0x04001256, false)),
        new Target(0x06000A96, "System.Void AppraisalRankHelper::Promote()", new Site(20, 0x04001253, true), new Site(39, 0x04001254, true), new Site(50, 0x04001256, true)),
        new Target(0x06000A98, "System.Void AppraisalRankHelper::SetRank(System.Int32)", new Site(27, 0x04001253, true), new Site(46, 0x04001254, true), new Site(57, 0x04001256, true), new Site(68, 0x04001255, true)),
        new Target(0x06000A99, "System.Void AppraisalRankHelper::DeclinePromotionForNow()", new Site(17, 0x04001256, true)),
        new Target(0x06000A9A, "System.Void AppraisalRankHelper::DeclinePromotionForGood()", new Site(6, 0x04001255, true), new Site(17, 0x04001256, true)),
        new Target(0x06000F55, "System.Void LiquidLuckHelper::Drink(GameItem,GameInventory)", new Site(24, 0x040012BE, false), new Site(37, 0x040012BE, false)),
        new Target(0x06000FDD, "System.String LouOperativeHelper::PlayerName()", new Site(5, 0x040011EC, false)),
        new Target(0x060010CB, "StartingPerk MindReprogrammerHelper::FindIncompatibleActivePerk(StartingPerk)", new Site(5, 0x040012D2, false)),
        new Target(0x060010CE, "System.Void MindReprogrammerHelper::Apply(GameItem,StartingPerk)", new Site(70, 0x040012D2, false)),
        new Target(0x060010CF, "System.Void MindReprogrammerHelper::OnPerkAdded(System.String)", new Site(18, 0x040012BE, false), new Site(47, 0x040012BE, false), new Site(76, 0x040012BE, false), new Site(92, 0x040012BE, false)),
        new Target(0x060010D0, "System.Void MindReprogrammerHelper::OnPerkRemoved(System.String)", new Site(18, 0x040012BE, false), new Site(47, 0x040012BE, false), new Site(76, 0x040012BE, false), new Site(92, 0x040012BE, false)),
        new Target(0x06001435, "System.Void ScavHelper::ScavengeDumpingGrounds()", new Site(13, 0x0400128D, false), new Site(27, 0x0400128C, false), new Site(305, 0x0400128D, false), new Site(312, 0x0400128D, true), new Site(326, 0x0400128C, false), new Site(333, 0x0400128C, true), new Site(344, 0x0400128B, false), new Site(351, 0x0400128B, true)),
        new Target(0x0600143F, "System.Void ScavHelper::ResetScavenging()", new Site(6, 0x0400128B, true)),
        new Target(0x06001440, "System.Boolean ScavHelper::CanScavenge()", new Site(19, 0x040012BE, false)),
        new Target(0x06001442, "System.Int32 ScavHelper::GetScavTimeLeft()", new Site(10, 0x0400128B, false)),
        new Target(0x06001443, "System.Single ScavHelper::GetMinorWoundChance()", new Site(46, 0x0400128B, false)),
        new Target(0x06001444, "System.Single ScavHelper::GetMajorWoundChance()", new Site(46, 0x0400128B, false)),
        new Target(0x060014A6, "System.Boolean SpecialistHelper::IsActive()", new Site(12, 0x040012D2, false)),
        new Target(0x06001A52, "System.Boolean StartingPerk::IsPerkActive(System.String)", new Site(9, 0x040012D2, false), new Site(45, 0x040012D2, false)),
        new Target(0x06001A53, "System.Void StartingPerk::RemovePerk(System.String)", new Site(9, 0x040012D2, false), new Site(38, 0x040012D2, false), new Site(60, 0x040012D2, false)),
        new Target(0x06001A54, "StartingPerk StartingPerk::GetPerkById(System.String)", new Site(9, 0x040012D2, false), new Site(38, 0x040012D2, false), new Site(60, 0x040012D2, false)),
        new Target(0x06001ACC, "System.Void StartingPerkContent::HandleNewGamePerk()", new Site(458, 0x040012BE, false), new Site(489, 0x040012BE, false)),
        new Target(0x06001ADC, "System.Void StartingPerkContent::HandleSecretAdmirerOnOpenShutter()", new Site(232, 0x040012BE, false)),
        new Target(0x06001CB2, "System.Void PlayerStore::.ctor()", new Site(205, 0x04001256, true), new Site(216, 0x04001257, true), new Site(598, 0x040012BE, true), new Site(631, 0x040012D2, true)),
        new Target(0x06001CB3, "System.Void PlayerStore::StartNewGame()", new Site(284, 0x040012BE, true), new Site(640, 0x0400128C, true), new Site(648, 0x0400128D, true), new Site(664, 0x040012D2, true), new Site(694, 0x040012BE, false)),
        new Target(0x06001CE3, "System.Void PlayerStore::EndNight()", new Site(531, 0x040012BE, false)),
        new Target(0x06001CF1, "System.Void PlayerStore::HandleAfterhourDebuff()", new Site(1, 0x040012BE, false)),
        new Target(0x0600221E, "System.Int32 StoreClientManager::GetNormalCustomerCount()", new Site(149, 0x040012BE, false)),
        new Target(0x060023EA, "ItemFeature ItemFeatureList::AddictionBuyPenalty()", new Site(80, 0x040012BE, false)),
        new Target(0x060023EB, "ItemFeature ItemFeatureList::AddictionSellPenalty()", new Site(80, 0x040012BE, false)),
        new Target(0x06002571, "System.Void StoreShutterButton::EndAndClose()", new Site(78, 0x040012BE, false)),
        new Target(0x06002970, "System.Void AdvCalendarUIManager::OnStatusButtonClicked()", new Site(272, 0x040012D2, false)),
        new Target(0x06002A1E, "System.Void DebugPanel::SetActiveAlcoholAddiction()", new Site(12, 0x040012D2, false), new Site(32, 0x040012BE, false), new Site(53, 0x040012BE, false)),
        new Target(0x06002C0D, "System.Void MapUIManager::OnGoingOutside(AfterhourLocation)", new Site(89, 0x040012BE, false)),
        new Target(0x06002C19, "System.Void MapUIManager::UpdateScavUI()", new Site(20, 0x040012BE, false)),
        new Target(0x06002D7E, "System.Void RunSummaryUI::BuildOverview(CustomUIBuilder,PlayerStore,RunStats)", new Site(1, 0x040012D2, false), new Site(12, 0x040012D2, false), new Site(76, 0x040012D2, false), new Site(157, 0x040012D2, false)),
        new Target(0x0600363D, "System.Void GameItem::OnAddedToClientArea()", new Site(69, 0x040012BE, false)),
        new Target(0x0600363F, "System.Void GameItem::OnAddedToWeightedArea(System.Boolean)", new Site(159, 0x040012BE, false), new Site(296, 0x040012BE, false)),
        new Target(0x06004172, "System.Boolean ModHelper::IsStartingPerkActive(System.String)", new Site(12, 0x040012D2, false)),
        new Target(0x06004173, "System.Collections.Generic.List`1<System.String> ModHelper::GetStartingPerkIds()", new Site(18, 0x040012D2, false), new Site(32, 0x040012D2, false)),
        new Target(0x0600472B, "System.Void AquacultureItems/<>c::<InitMedicalRoe>b__54_3(GameItem,GameInventory,SlotMarker)", new Site(14, 0x040012BE, false), new Site(30, 0x040012BE, false), new Site(41, 0x040012BE, false), new Site(74, 0x040012BE, false)),
        new Target(0x0600472C, "System.Boolean AquacultureItems/<>c::<TilapiaSkinGraft>b__59_0(GameItem,GameInventory,SlotMarker)", new Site(13, 0x040012BE, false)),
        new Target(0x0600472D, "System.Boolean AquacultureItems/<>c::<TilapiaSkinGraft>b__59_1(GameItem,GameInventory,SlotMarker)", new Site(13, 0x040012BE, false)),
        new Target(0x0600472E, "System.Void AquacultureItems/<>c::<TilapiaSkinGraft>b__59_2(GameItem,GameInventory,SlotMarker)", new Site(5, 0x040012BE, false), new Site(21, 0x040012BE, false), new Site(32, 0x040012BE, false), new Site(65, 0x040012BE, false)),
        new Target(0x0600475F, "System.Void FoodItemDirectory/<>c__DisplayClass9_0::<RedBeer>b__0(GameItem,GameInventory,SlotMarker)", new Site(5, 0x040012BE, false)),
        new Target(0x06004847, "System.Boolean MedsItemDirectory/<>c::<Bandage>b__15_0(GameItem,GameInventory,SlotMarker)", new Site(13, 0x040012BE, false)),
        new Target(0x06004848, "System.Boolean MedsItemDirectory/<>c::<Bandage>b__15_1(GameItem,GameInventory,SlotMarker)", new Site(13, 0x040012BE, false)),
        new Target(0x06004849, "System.Void MedsItemDirectory/<>c::<Bandage>b__15_2(GameItem,GameInventory,SlotMarker)", new Site(5, 0x040012BE, false), new Site(27, 0x040012BE, false)),
        new Target(0x0600484A, "System.Boolean MedsItemDirectory/<>c::<HemostaticBandage>b__16_0(GameItem,GameInventory,SlotMarker)", new Site(13, 0x040012BE, false)),
        new Target(0x0600484B, "System.Boolean MedsItemDirectory/<>c::<HemostaticBandage>b__16_1(GameItem,GameInventory,SlotMarker)", new Site(13, 0x040012BE, false)),
        new Target(0x0600484C, "System.Void MedsItemDirectory/<>c::<HemostaticBandage>b__16_2(GameItem,GameInventory,SlotMarker)", new Site(5, 0x040012BE, false), new Site(21, 0x040012BE, false), new Site(50, 0x040012BE, false)),
        new Target(0x0600484D, "System.Boolean MedsItemDirectory/<>c::<TopicalBandage>b__17_0(GameItem,GameInventory,SlotMarker)", new Site(13, 0x040012BE, false)),
        new Target(0x0600484E, "System.Boolean MedsItemDirectory/<>c::<TopicalBandage>b__17_1(GameItem,GameInventory,SlotMarker)", new Site(13, 0x040012BE, false)),
        new Target(0x0600484F, "System.Void MedsItemDirectory/<>c::<TopicalBandage>b__17_2(GameItem,GameInventory,SlotMarker)", new Site(5, 0x040012BE, false), new Site(21, 0x040012BE, false), new Site(50, 0x040012BE, false)),
        new Target(0x06004ED7, "System.Void ConsumableHelper/<>c::<InitNarcotic>b__3_3(GameItem,GameInventory,SlotMarker)", new Site(5, 0x040012BE, false)),
        new Target(0x06004EDC, "System.Void ConsumableHelper/<>c::<InitAlcohol>b__5_3(GameItem,GameInventory,SlotMarker)", new Site(5, 0x040012BE, false)),
        new Target(0x06004EDF, "System.Void ConsumableHelper/<>c::<InitNicotine>b__6_3(GameItem,GameInventory,SlotMarker)", new Site(5, 0x040012BE, false)),
        new Target(0x06004EE2, "System.Void ConsumableHelper/<>c::<InitSynaprest>b__7_2(GameItem,GameInventory,SlotMarker)", new Site(5, 0x040012BE, false)),
        new Target(0x06004EE5, "System.Void ConsumableHelper/<>c::<InitImmunivax>b__8_2(GameItem,GameInventory,SlotMarker)", new Site(5, 0x040012BE, false)),
        new Target(0x06004EE7, "System.Void ConsumableHelper/<>c__DisplayClass4_0::<InitNarcoticRelief>b__2(GameItem,GameInventory,SlotMarker)", new Site(5, 0x040012BE, false)),
        new Target(0x06005860, "System.Void WineHelper/<>c::<InitDrinkableWine>b__39_0(GameItem,GameInventory,SlotMarker)", new Site(5, 0x040012BE, false)),
        new Target(0x060065CF, "System.Void DebugPanel/<>c::<AddProceduralDebugFunction>b__129_15()", new Site(10, 0x04001253, false), new Site(21, 0x04001253, true)),
    };
}
