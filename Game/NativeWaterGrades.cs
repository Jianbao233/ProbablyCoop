using System;
using System.Collections.Generic;
using HarmonyLib;

namespace ProbablyCoop;

// The native customer factories build their acceptance lists from names cached
// at startup. An item's displayed grade is translated using the current locale.
internal static class NativeWaterGrades
{
    private static string CachedName(int grade) => grade switch
    {
        0 => WaterFeatureHelper.PURE_WATER_DISPLAY,
        1 => WaterFeatureHelper.HIGH_QUALITY_WATER_DISPLAY,
        2 => WaterFeatureHelper.BASE_WATER_DISPLAY,
        3 => WaterFeatureHelper.GHOSTWATER_DISPLAY,
        4 => WaterFeatureHelper.RUST_WATER_DISPLAY,
        5 => WaterFeatureHelper.GUTTERFLOW_WATER_DISPLAY,
        _ => null
    };

    [HarmonyPatch(typeof(WaterFeatureHelper), nameof(WaterFeatureHelper.GetWaterDisplayName), new[] { typeof(int) })]
    private static class LocalizedGrade
    {
        private static void Postfix(int purity, string __result)
        {
            var cutoffs = WaterFeatureHelper.WATER_PURITIES;
            int grade = WaterFeatureHelper.GetPurityArrayIndex(purity);
            if ((uint)grade >= (uint)cutoffs.Length || purity < cutoffs[grade] ||
                string.IsNullOrEmpty(__result) || CachedName(grade) == __result) return;
            switch (grade)
            {
                case 0: WaterFeatureHelper.PURE_WATER_DISPLAY = __result; break;
                case 1: WaterFeatureHelper.HIGH_QUALITY_WATER_DISPLAY = __result; break;
                case 2: WaterFeatureHelper.BASE_WATER_DISPLAY = __result; break;
                case 3: WaterFeatureHelper.GHOSTWATER_DISPLAY = __result; break;
                case 4: WaterFeatureHelper.RUST_WATER_DISPLAY = __result; break;
                case 5: WaterFeatureHelper.GUTTERFLOW_WATER_DISPLAY = __result; break;
                default: return;
            }
            var names = WaterFeatureHelper.WATER_DISPLAY;
            if (names != null && grade < names.Length) names[grade] = __result;
        }
    }

    [HarmonyPatch(typeof(WaterHelper), nameof(WaterHelper.WillAcceptWater))]
    private static class NativeOffer
    {
        private static void Prefix(GameItem targetItem, ref List<string> acceptedDisplays)
        {
            if (acceptedDisplays == null || targetItem == null || !targetItem.IsTag("WATER") ||
                !targetItem.IsTag("LIQUID_CONTAINER_TAG")) return;
            var feature = targetItem.FindItemFeatureByCategory("CATEGORY_WATER_PURITY");
            if (feature == null) return;
            // Until the label is exposed, the original shop judges the declared quality.
            int purity = feature.IsExposed() ? WaterHelper.GetWaterPurity(targetItem)
                : feature.GetCurrentItemCondition().customValue;
            int grade = WaterFeatureHelper.GetPurityArrayIndex(purity);
            var cutoffs = WaterFeatureHelper.WATER_PURITIES;
            if ((uint)grade >= (uint)cutoffs.Length || purity < cutoffs[grade]) return;
            string cached = CachedName(grade);
            if (string.IsNullOrEmpty(cached) || !acceptedDisplays.Contains(cached)) return;
            string current = WaterFeatureHelper.GetWaterDisplayName(purity);
            if (!string.IsNullOrEmpty(current) && current != cached && !acceptedDisplays.Contains(current))
                acceptedDisplays = new List<string>(acceptedDisplays) { current };
        }
    }

    // Localize vanilla grade captions when they are drawn. Serialized conditions,
    // exposed/hidden state and third-party display overrides remain the caller's data.
    private static void Localize(ItemCondition condition, int start, ref string caption)
    {
        if (condition?.category != "CATEGORY_WATER_PURITY" || string.IsNullOrEmpty(condition.display) ||
            caption == null || start < 0 || start > caption.Length - condition.display.Length ||
            string.CompareOrdinal(caption, start, condition.display, 0, condition.display.Length) != 0 ||
            Array.IndexOf(WaterFeatureHelper.WATER_PURITIES, condition.customValue) < 0) return;
        var localized = WaterFeatureHelper.GetWaterDisplayName(condition.customValue);
        if (!string.IsNullOrEmpty(localized) && localized != condition.display)
            caption = caption.Substring(0, start) + localized + caption.Substring(start + condition.display.Length);
    }

    [HarmonyPatch(typeof(ItemFeature), nameof(ItemFeature.GetActualDisplay))]
    private static class RealCaption
    {
        private static void Postfix(ItemFeature __instance, ref string __result)
        {
            if (__instance.useCondition) Localize(__instance.realCondition, 1, ref __result);
        }
    }

    [HarmonyPatch(typeof(ItemFeature), nameof(ItemFeature.GetPublicDisplay))]
    private static class LabelCaption
    {
        private static void Postfix(ItemFeature __instance, ref string __result)
        {
            if (__instance.useCondition) Localize(__instance.fakeCondition, 1, ref __result);
        }
    }

    [HarmonyPatch(typeof(ItemFeature), nameof(ItemFeature.GetExposedString))]
    private static class ExposedCaption
    {
        private static void Postfix(ItemFeature __instance, ref string __result)
        {
            if (!__instance.useCondition || __instance.realCondition?.category != "CATEGORY_WATER_PURITY") return;
            int split = __result?.LastIndexOf('\n') ?? -1;
            if (split < 0) return;
            int start = split + 1;
            while (start < __result.Length && __result[start] == ' ') start++;
            Localize(__instance.realCondition, start, ref __result);
        }
    }
}
