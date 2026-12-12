#if PROBABLY_COOP_GRID_QA
using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;

namespace ProbablyCoop;

internal sealed partial class NativeBackgroundQa
{
    private static readonly bool Rev5StockQa = Environment.GetCommandLineArgs().Contains("--probably-coop-qa-rev5-stock");
    private const string JunkerId = "rm_scav";
    private const string JunkerSignId = "sign_ruined_machine";
    private const string MetalModuleId = "printer_module_metal";
    private const string CncModuleId = "printer_module_cnc";
    private const int MissedJunkerVisits = 2;
    private const int JunkerChance = 90;

    private bool rev5ForecastRequested;
    private int rev5NextMetalWait;
    private int rev5NextCncWait;

    private static Dictionary<string, int> Rev5PrinterWait(PlayerStore store) =>
        (Dictionary<string, int>)AccessTools.Method(typeof(PlayerStore), "PrinterModuleWaitDays").Invoke(store, null);

    private static int Rev5JunkerWait(PlayerStore store) =>
        (int)AccessTools.Field(typeof(StoreClientManager), "junkerSignDaysMissed").GetValue(store.storeClientManager);

    private void StageRev5Stock(PlayerStore store)
    {
        var entry = EmporiumEntry.Instance;
        if (entry.GetItemCountById("printer") == 0)
            PlaceReloadFixture(DirectoryMaster.Item("printer"), "QA Rev5 printer");
        Require(entry.GetItemCountById("printer") > 0, "the printer fixture was not placed in the store");

        if (entry.showcaseElement.childItems.All(item => item.identifier != JunkerSignId))
        {
            var sign = DirectoryMaster.Item(JunkerSignId);
            var slot = entry.showcaseElement.TryFindOneValidInventorySlot(sign);
            Require(slot?.IsValid() == true && slot.targetItem == null && slot.TryAcceptOnce() == sign.unitCount,
                "could not place the Junker sign in the display case");
        }

        var waits = Rev5PrinterWait(store);
        waits[MetalModuleId] = 4;
        waits[CncModuleId] = 7;
        rev5NextMetalWait = entry.GetItemCountById(MetalModuleId) == 0 ? 5 : 0;
        rev5NextCncWait = entry.GetItemCountById(CncModuleId) == 0 ? 8 : 0;
        AccessTools.Field(typeof(StoreClientManager), "junkerSignDaysMissed").SetValue(store.storeClientManager, MissedJunkerVisits);
        Require(HasRev5JunkerForecast(), "the original Junker forecast did not reflect the authority's two missed visits");
        Record("PASS host Rev5 Junker forecast", "misses=2 chance=90% suffix=*");
    }

    private static bool HasRev5JunkerForecast() =>
        ShowcaseHelper.GetDisplayCasePrediction().Any(row => row.Item1 == JunkerId && row.Item2 == JunkerChance && row.Item3 == JunkerSignId)
        && ShowcaseHelper.GetChanceSuffix(JunkerId) == "*";

    private bool WaitForRev5GuestForecast(NativeWorld world, PlayerStore store)
    {
        if (!rev5ForecastRequested)
        {
            Require(Rev5JunkerWait(store) == MissedJunkerVisits, "guest rejoin did not project the host's Junker counter");
            world.PrepareClientele();
            rev5ForecastRequested = true;
            return false;
        }
        if (!HasRev5JunkerForecast()) return false;
        Record("PASS guest Rev5 Junker forecast", "rejoined misses=2 chance=90% suffix=*");
        return true;
    }

    private void VerifyRev5StockSave(PlayerStore store)
    {
        var current = Rev5PrinterWait(store);
        Require(current[MetalModuleId] == rev5NextMetalWait && current[CncModuleId] == rev5NextCncWait,
            "native day settlement did not advance or reset each printer module counter exactly once");

        var saved = ES3.Load<PlayerStore>("playerStore", SaveFiles.Slot(store.saveSlotId));
        var persisted = Rev5PrinterWait(saved);
        Require(saved.runID == store.runID && saved.saveSlotId == store.saveSlotId
            && persisted[MetalModuleId] == rev5NextMetalWait && persisted[CncModuleId] == rev5NextCncWait
            && Rev5JunkerWait(saved) == MissedJunkerVisits,
            "official ES3 slot did not preserve both Rev5 mechanic counters");
        Record("PASS host Rev5 stock save",
            $"native slot reread; metal 4->{rev5NextMetalWait} CNC 7->{rev5NextCncWait} Junker misses={MissedJunkerVisits}");
    }
}
#endif
