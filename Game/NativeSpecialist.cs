using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace ProbablyCoop;

// The specialty belongs to the shared shop. Both of its starting careers
// qualify for the original owner's prices, services, and visitors.
internal static class NativeSpecialist
{
    [HarmonyPatch(typeof(SpecialistHelper), "IsProfession")]
    private static class Profession
    {
        private static bool Prepare() => NativePlatform.IsAudited101Runtime;

        private static void Postfix(NewGameData.StartType[] professions, ref bool __result)
        {
            var store = PlayerStore.Instance;
            if (!__result && store != null)
                __result = professions.Any(career => NativeOpening.UsesCareer(store, career));
        }
    }

    // The exchange rules bypass IsProfession and compare startType directly.
    [HarmonyPatch]
    private static class ExchangeProfession
    {
        private static bool Prepare() => NativePlatform.IsAudited101Runtime;

        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(SpecialistHelper), nameof(SpecialistHelper.IsUpgradeHidden));
            yield return AccessTools.Method(typeof(SpecialistHelper), nameof(SpecialistHelper.CanUseExchange));
            yield return AccessTools.Method(typeof(SpecialistHelper), nameof(SpecialistHelper.IsClientBlocked));
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> source)
        {
            var code = source.ToList();
            var original = AccessTools.Field(typeof(PlayerStore), nameof(PlayerStore.startType));
            var matches = code.Where(instruction => instruction.LoadsField(original)).ToArray();
            if (matches.Length != 1)
                throw new InvalidOperationException("Native specialist exchange profession query changed.");
            matches[0].opcode = OpCodes.Call;
            matches[0].operand = AccessTools.Method(typeof(NativeSpecialist), nameof(ExchangeCareer));
            return code;
        }
    }

    private static NewGameData.StartType ExchangeCareer(PlayerStore store)
    {
        return NativeOpening.UsesCareer(store, NewGameData.StartType.FENCE)
            ? NewGameData.StartType.FENCE : store.startType;
    }
}
