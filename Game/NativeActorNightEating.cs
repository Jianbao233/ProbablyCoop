using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace ProbablyCoop;

// Keep vanilla food selection, pills and reporting. Only the hunger balance
// read/write and the night call's actor are different in an active co-op run.
[HarmonyPatch]
internal static class NativeActorNightEating
{
    private const string AddCalories = "AddNightEatingKcal";

    [HarmonyPrepare]
    private static bool Prepare() => NativePlatform.IsAudited101Runtime;

    private static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(StartingPerkContent), nameof(StartingPerkContent.HandleNightEating));
        yield return AccessTools.Method(typeof(StartingPerkContent), AddCalories, new[] { typeof(int) });
    }

    internal static void Run()
    {
        var session = NativeActorSession.Current;
        if (session == null || !session.NightActive)
        {
            StartingPerkContent.HandleNightEating();
            return;
        }

        foreach (var actor in new[] { NativeActorRun.Slot.Host, NativeActorRun.Slot.Partner })
        {
            using var scope = session.Enter(actor);
            using var report = NativeActorNightReport.EnterPersonal(session, actor);
            StartingPerkContent.HandleNightEating();
        }
    }

    private static int GetBalance(PlayerStore store)
    {
        if (ReferenceEquals(store, null)) throw new NullReferenceException();
        return PartnerScope(store)?.PartnerNightEatingBalance ?? store.nightEatingBalance;
    }

    private static void SetBalance(PlayerStore store, int value)
    {
        if (ReferenceEquals(store, null)) throw new NullReferenceException();
        var session = PartnerScope(store);
        if (session == null)
        {
            store.nightEatingBalance = value;
            return;
        }
        session.PartnerNightEatingBalance = NativeActorCheckpoint.ValidateNightEatingBalance(value);
    }

    private static NativeActorSession PartnerScope(PlayerStore store)
    {
        var session = NativeActorSession.Current;
        return session != null && ReferenceEquals(session.Store, store) &&
            session.Run.Resolve(store) != null ? session : null;
    }

    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> source, MethodBase __originalMethod)
    {
        var field = AccessTools.Field(typeof(PlayerStore), nameof(PlayerStore.nightEatingBalance));
        var get = AccessTools.Method(typeof(NativeActorNightEating), nameof(GetBalance));
        var set = AccessTools.Method(typeof(NativeActorNightEating), nameof(SetBalance));
        var code = source.Select(instruction => new CodeInstruction(instruction)).ToList();
        int reads = 0, writes = 0;
        for (int i = 0; i < code.Count; ++i)
        {
            var instruction = code[i];
            if (!Equals(instruction.operand, field)) continue;
            if (i > 0 && code[i - 1].opcode.OpCodeType == OpCodeType.Prefix)
                throw new InvalidOperationException("Prefixed native night eating balance access.");
            if (instruction.opcode == OpCodes.Ldfld)
            {
                ++reads;
                instruction.operand = get;
            }
            else if (instruction.opcode == OpCodes.Stfld)
            {
                ++writes;
                instruction.operand = set;
            }
            else throw new InvalidOperationException("Unexpected native night eating balance access.");
            instruction.opcode = OpCodes.Call;
        }

        int expectedReads = __originalMethod.Name == AddCalories ? 1 : 2;
        if (reads != expectedReads || writes != 1)
            throw new InvalidOperationException("Native night eating balance changed: " + __originalMethod.Name);
        return code;
    }
}
