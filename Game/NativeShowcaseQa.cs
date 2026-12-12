#if PROBABLY_COOP_GRID_QA
using System;
using System.Linq;
using ProbablyCoop.Core;
using UnityEngine;

namespace ProbablyCoop;

internal sealed partial class NativeBackgroundQa
{
    private static readonly bool ShowcaseQa = Environment.GetCommandLineArgs().Contains("--probably-coop-qa-showcase");
    private readonly bool showcaseQaTierTwo = Environment.GetCommandLineArgs().Contains("--probably-coop-qa-showcase-tier2");
    private readonly bool showcaseQaRejoined = Environment.GetCommandLineArgs().Contains("--probably-coop-qa-showcase-rejoined");
    private const string ShowcaseQaItem = "QA showcase expansion coin";
    private const string ShowcaseRejoinAck = "qa-showcase-rejoin.txt";
    private GameItem showcaseQaCoin;

    private string CheckNativeShowcase()
    {
        var entry = EmporiumEntry.Instance;
        var shop = StoreUIManager.Instance;
        var grid = entry.showcaseElement;
        var art = showcaseQaTierTwo ? shop.showcaseLarge : shop.showcaseMedium;
        int width = showcaseQaTierTwo ? 9 : 8;
        int height = showcaseQaTierTwo ? 7 : 6;
        Require(grid.inventoryShape.width == width && grid.inventoryShape.height == height &&
            entry.showcaseWindow.childElement == grid && entry.showcaseWindow.IsVisible() && art != null &&
            shop.showcaseRenderer.sprite == art && entry.showcaseWindow.widthPixels >= width * UISettings.current.gridSize &&
            entry.showcaseWindow.heightPixels >= height * UISettings.current.gridSize,
            $"loaded showcase has the wrong grid, window or sprite: {grid.inventoryShape.width}x{grid.inventoryShape.height} sprite={shop.showcaseRenderer.sprite?.name}");
        Require(Mathf.Approximately(entry.displayCaseX, showcaseQaTierTwo ? 5.63f : 5.199f) &&
            Mathf.Approximately(entry.displayCaseY, showcaseQaTierTwo ? 24f : 27.9f),
            "loaded showcase has the wrong original fixture anchor");
        return $"grid={width}x{height} sprite={art.name} window={entry.showcaseWindow.widthPixels}x{entry.showcaseWindow.heightPixels}";
    }

    private bool IsNewShowcaseCell(int x, int y) =>
        showcaseQaTierTwo ? x >= 8 || y >= 6 : x >= 7 || y >= 5;

    private bool InShowcaseExpansion(GameItem item, GameGridInventory grid) =>
        ReferenceEquals(item.parentInventory, grid) && IsNewShowcaseCell(item.modifiedShape.minX, item.modifiedShape.minY);

    private SlotMarker FindExpandedShowcaseCell(GameGridInventory grid, GameItem item)
    {
        for (int y = grid.inventoryShape.height - 1; y >= 0; --y)
        for (int x = grid.inventoryShape.width - 1; x >= 0; --x)
        {
            if (!IsNewShowcaseCell(x, y)) continue;
            var shape = new GridShapeBuilder(item.modifiedShape).SetPosition(x, y);
            var slot = grid.TryInventorySlot(item, item.unitCount, shape, item.modifiedState);
            if (slot?.IsValid() == true && slot.targetItem == null && slot.numTransfer == item.unitCount) return slot;
        }
        throw new InvalidOperationException("The archived showcase has no free upgraded-only cell for the test coin");
    }

    private void TickShowcaseHost(RoomSelector room)
    {
        var session = NativeActorSession.Current;
        var world = NativeWorld.Host;
        var store = PlayerStore.Instance;
        if (session is not { Hydrating: false }) return;
        if (stage == 1)
        {
            int slot = showcaseQaTierTwo ? 14 : 27, day = showcaseQaTierTwo ? 96 : 9;
            Require(reloadQaCheckpoint.Slot == slot && reloadQaCheckpoint.Day == day && CoopRun.VerifyCheckpoint(store, day) &&
                store.networkUpgrade["SHOWCASE_I"].IsUnlocked() && store.networkUpgrade["SHOWCASE_II"].IsUnlocked() == showcaseQaTierTwo,
                "host did not load the expected saved showcase upgrade");
            Record("PASS host loaded showcase", CheckNativeShowcase());
            showcaseQaCoin = DirectoryMaster.Item(LotteryHelper.GAMBLERS_COIN_ID);
            PlaceReloadFixture(showcaseQaCoin, ShowcaseQaItem);
            Require(!ReferenceEquals(showcaseQaCoin.parentInventory, EmporiumEntry.Instance.showcaseElement),
                "test coin must start outside the display case");
            stage = 2;
        }
        if (room.Session?.State != LinkState.Connected ||
            ModHelper.ReadModDataFileText("probably_coop", ShowcaseRejoinAck) != reloadQaRoom) return;
        Require(InShowcaseExpansion(showcaseQaCoin, EmporiumEntry.Instance.showcaseElement) && showcaseQaCoin.unitCount == 1,
            "authority did not retain the same coin in the upgraded-only cell after rejoin");
        Record("PASS host retained expanded showcase cell", ShowcaseCoinEvidence(world, showcaseQaCoin));
        done = true;
    }

    private static string ShowcaseCoinEvidence(NativeWorld world, GameItem item) =>
        $"entity={world.PointerIdentity(item)} cell={item.modifiedShape.minX},{item.modifiedShape.minY}";

    private void TickShowcaseGuest(RoomSelector room)
    {
        var world = NativeWorld.Guest;
        var link = room.Session?.Native;
        if (link == null || world?.Ready != true || world.HasPendingWork || QaWaiting(link) || stage == 2) return;
        if (showcaseQaCoin == null)
        {
            showcaseQaCoin = world.Objects.Values.OfType<GameItem>().SingleOrDefault(item => GeneralHelper.GetCustomName(item) == ShowcaseQaItem);
            if (showcaseQaCoin == null) return;
            Record(showcaseQaRejoined ? "PASS guest reloaded showcase" : "PASS guest loaded showcase", CheckNativeShowcase());
        }
        var grid = EmporiumEntry.Instance.showcaseElement;
        if (stage == 0 && !showcaseQaRejoined)
        {
            FindExpandedShowcaseCell(grid, showcaseQaCoin).TryAcceptOnce();
            Require(QaWaiting(link), "placing the coin in an expanded cell did not send the original inventory command");
            stage = 1;
            return;
        }
        Require(InShowcaseExpansion(showcaseQaCoin, grid) && showcaseQaCoin.unitCount == 1 &&
            PlayerStore.Instance.saveSlotId < 0 && (showcaseQaRejoined || QaResult(link) == (ushort)ShopResult.Applied),
            "guest lost the exact expanded placement or opened a native save slot");
        Record(showcaseQaRejoined ? "PASS guest retained expanded showcase cell" : "PASS guest placed in expanded showcase cell",
            ShowcaseCoinEvidence(world, showcaseQaCoin));
        stage = 2;
    }
}
#endif
