using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace ProbablyCoop;

// Dr. Jackson's original code reads the same native fields as the shop.
// Bind his own grids and customer for authority calls, and bind the same
// grids to the two original windows only when the host actually visits.
internal sealed class NativeExpeditionCounters
{
    private static readonly PropertyInfo FrontField = AccessTools.Property(typeof(EmporiumEntry), nameof(EmporiumEntry.frontInvinvElement));
    private static readonly PropertyInfo BackField = AccessTools.Property(typeof(EmporiumEntry), nameof(EmporiumEntry.backInvinvElement));
    private static readonly PropertyInfo BufferField = AccessTools.Property(typeof(EmporiumEntry), nameof(EmporiumEntry.backInvinvElementCounter));
    private static readonly FieldInfo TabletSelection = AccessTools.Field(typeof(NegociationUIManager), "selectedItem");

    private sealed class Counters
    {
        internal readonly GameGridInventory Front, Back, Buffer;
        internal PlayerStore.PlayerLocation Location;
        internal StoreClientInstance Customer, PreviousCustomer;
        internal GameItem DealItem, TabletItem, SelectedItem;
        internal StockPages Pages;
        internal bool Arrived;

        internal Counters(GameGridInventory front, GameGridInventory back, GameGridInventory buffer, PlayerStore.PlayerLocation location)
        {
            Front = front;
            Back = back;
            Buffer = buffer;
            Location = location;
        }
    }

    // The native stock pages are global to the current counters and client.
    // Keep the two bindings' grids apart without clearing either client's stock.
    private sealed class StockPages
    {
        private static readonly Type Helper = typeof(StockPageHelper);

        private readonly EmporiumEntry owner = ModReflect.GetStatic<EmporiumEntry>(Helper, "owner");
        private readonly StoreClient client = ModReflect.GetStatic<StoreClient>(Helper, "client");
        private readonly GameGridInventory[] pool = ModReflect.GetStatic<List<GameGridInventory>>(Helper, "pool").ToArray();
        private readonly GameGridInventory[] pages = ModReflect.GetStatic<List<GameGridInventory>>(Helper, "pages").ToArray();
        private readonly int current = ModReflect.GetStatic<int>(Helper, "current");
        private readonly bool stockingAhead = ModReflect.GetStatic<bool>(Helper, "stockingAhead");

        internal static void Restore(StockPages state)
        {
            ModReflect.SetStatic(Helper, "owner", state?.owner);
            ModReflect.SetStatic(Helper, "client", state?.client);
            ModReflect.SetStatic(Helper, "current", state?.current ?? 0);
            ModReflect.SetStatic(Helper, "stockingAhead", state?.stockingAhead ?? false);
            ReplaceGrids("pool", state?.pool);
            ReplaceGrids("pages", state?.pages);
        }

        private static void ReplaceGrids(string member, GameGridInventory[] grids)
        {
            var list = ModReflect.GetStatic<List<GameGridInventory>>(Helper, member);
            list.Clear();
            if (grids != null) list.AddRange(grids);
        }

        internal void DestroyEmptyPool()
        {
            if (pages.Length != 0 || pool.Any(grid => grid.childItems.Count != 0))
                throw new InvalidOperationException("Cannot release the engineering shop's occupied stock pages.");
            foreach (var grid in pool)
                UnityEngine.Object.Destroy(grid.handler.gameObject);
        }
    }

    private sealed class Binding : IDisposable
    {
        private readonly NativeExpeditionCounters owner;
        private readonly Counters previous;

        internal Binding(NativeExpeditionCounters owner, Counters previous)
        {
            this.owner = owner;
            this.previous = previous;
        }

        public void Dispose() => owner.Bind(previous);
    }

    private readonly EmporiumEntry entry;
    private readonly PlayerStore store;
    private readonly TreeNodeRender parked;
    private readonly Counters shop;
    private readonly bool stockPaging;
    private Counters merchant, bound, shown;
    private bool stockingMerchant;

    internal bool IsOffscreen => !ReferenceEquals(bound, shown);

    internal NativeExpeditionCounters(EmporiumEntry entry, TreeNodeRender parked)
    {
        this.entry = entry;
        this.parked = parked;
        store = PlayerStore.Instance;
        stockPaging = NativePlatform.IsAudited101Runtime;
        shop = new Counters(entry.frontInvinvElement, entry.backInvinvElement, entry.backInvinvElementCounter, store.playerLocation);
        bound = shown = shop;
    }

    internal bool OpenMerchant()
    {
        if (merchant != null)
        {
            RequireDetachedMerchant();
            return false;
        }
        merchant = new Counters(Create(shop.Front), Create(shop.Back), Create(shop.Buffer), PlayerStore.PlayerLocation.INVENTOR);
        merchant.Front.SetTransparency(0.99f);
        merchant.Back.SetTransparency(0.85f);
        merchant.Back.HideBorder();
        return true;
    }

    private GameGridInventory Create(GameGridInventory original)
    {
        var grid = new GameGridInventory(original.inventoryShape.width, original.inventoryShape.height);
        grid.handler.SetParent(parked);
        grid.slotPriorityFunc = original.slotPriorityFunc;
        grid.mayInventoryAddItemFunc = original.mayInventoryAddItemFunc;
        return grid;
    }

    internal IDisposable Enter(bool atMerchant)
    {
        var next = ForLocation(atMerchant);
        if (ReferenceEquals(bound, next)) return null;
        var previous = bound;
        Bind(next);
        return new Binding(this, previous);
    }

    private Counters ForLocation(bool atMerchant) => atMerchant
        ? merchant ?? throw new InvalidOperationException("The engineering shop has no expedition counters.")
        : shop;

    private void Bind(Counters next)
    {
        if (ReferenceEquals(bound, next)) return;
        var tablet = NegociationUIManager.Instance;
        bound.Location = store.playerLocation;
        bound.Customer = store.currentClientInstance;
        bound.PreviousCustomer = store.lastVisitedClient;
        bound.DealItem = store.currentNegociatedItem;
        bound.Arrived = store.isClientArrived;
        bound.TabletItem = tablet.currentNegociatedItem;
        bound.SelectedItem = (GameItem)TabletSelection.GetValue(tablet);
        if (stockPaging)
        {
            bound.Pages = new StockPages();
            StockPages.Restore(next.Pages);
            next.Pages = null;
        }

        FrontField.SetValue(entry, next.Front);
        BackField.SetValue(entry, next.Back);
        BufferField.SetValue(entry, next.Buffer);
        store.playerLocation = next.Location;
        store.currentClientInstance = next.Customer;
        store.lastVisitedClient = next.PreviousCustomer;
        store.currentNegociatedItem = next.DealItem;
        store.isClientArrived = next.Arrived;
        tablet.currentNegociatedItem = next.TabletItem;
        TabletSelection.SetValue(tablet, next.SelectedItem);
        bound = next;
    }

    internal void Show(bool atMerchant)
    {
        var next = ForLocation(atMerchant);
        if (ReferenceEquals(shown, next)) return;
        SwapWindow(entry.frontInvWindow, shown.Front, next.Front);
        SwapWindow(entry.backInvWindow, shown.Back, next.Back);
        Bind(next);
        shown = next;
    }

    private void SwapWindow(PixelWindow window, GameGridInventory oldGrid, GameGridInventory next)
    {
        if (!ReferenceEquals(window.childElement, oldGrid))
            throw new InvalidOperationException("The original counter window was rebound by another operation.");
        window.Attach(next);
        oldGrid.handler.SetParent(parked);
    }

    internal void StockMerchant()
    {
        if (merchant == null || !ReferenceEquals(bound, merchant))
            throw new InvalidOperationException("Native merchant stock needs its own bound counters.");

        // These are the authority steps in DrJacksonLocation.Arrive. Its
        // window activation, sprite and stage positioning run in presentation.
        entry.ExpandFrontCounterGrid();
        if (stockPaging)
        {
            FitMerchantCounterAboveBag();
            StockPageHelper.BeginStockingAhead();
        }
        stockingMerchant = true;
        try
        {
            if (AfterhourEvents.IsActive("special_stock")) StoreClientList.PlaceInventorSpecialStock();
            else StoreClientList.PlaceInventorInventory();
        }
        finally
        {
            stockingMerchant = false;
            if (stockPaging) StockPageHelper.EndStockingAhead();
        }
        store.currentClientInstance = StoreClientInstance.CreateClientInstance(StoreClientList.CreateInventor());
        if (stockPaging) StockPageHelper.AdoptPages(store.currentClientInstance?.GetClientBlueprint());
        store.isClientArrived = true;
        store.daySinceLastBrowseUpgrade = 0;
    }

    private void FitMerchantCounterAboveBag()
    {
        var canvas = RenderHandler.current?.windowUICanvasObject?.GetComponent<RectTransform>();
        var bag = entry.afterhourWindow;
        var frontWindow = entry.frontInvWindow;
        if (canvas == null || bag == null || frontWindow?.childElement == null) return;
        var size = canvas.sizeDelta;
        var pitch = UISettings.current.gridSize;
        if (size.x <= 0 || size.y <= 0 || pitch <= 0) return;
        int width = (int)size.x, height = (int)size.y;
        var location = MapUIManager.Instance.Current as DrJacksonLocation;
        var front = location?.GetFrontCounterPosition(width, height);
        if (!front.HasValue) return;

        // The window can still be attached to the home counter while the
        // merchant is stocked. Measure its padding and the new grid separately.
        var frontGrid = merchant.Front;
        int widthPadding = frontWindow.widthPixels - frontWindow.childElement.widthPixels;
        int heightPadding = frontWindow.heightPixels - frontWindow.childElement.heightPixels;
        var bagPosition = entry.GetAfterhourWindowPosition(width, height);
        int rows = MerchantCounterRows(frontGrid.inventoryShape.height, pitch, front.Value,
            frontGrid.widthPixels + widthPadding, heightPadding, bagPosition, bag.widthPixels);
        if (rows < frontGrid.inventoryShape.height)
        {
            frontGrid.SetShape(frontGrid.inventoryShape.width, rows);
            frontGrid.Validate();
        }
    }

    private static int MerchantCounterRows(int rows, int pitch, Vector2 frontPosition, int frontWidth,
        int heightPadding, Vector2 bagPosition, int bagWidth)
    {
        if (pitch <= 0 || rows <= 10 || bagPosition.x + bagWidth <= frontPosition.x ||
            frontPosition.x + frontWidth <= bagPosition.x) return rows;
        int availableRows = (int)Math.Floor((frontPosition.y - bagPosition.y - 4f - heightPadding) / pitch);
        return Math.Min(rows, Math.Max(10, availableRows));
    }

    internal void OpenMerchantPages()
    {
        if (!stockPaging || merchant == null || !ReferenceEquals(shown, merchant) || !ReferenceEquals(bound, merchant)) return;
        var customer = store.currentClientInstance?.GetClientBlueprint();
        if (StockPageHelper.GetPageCount(customer) > 1) NegociationUIManager.Instance?.OpenUI();
    }

    internal void IncludeShopCounterGoods(List<GameItem> owned)
    {
        if (!stockingMerchant) return;
        // The original arrival parks the home's back counter in the native
        // buffer before stock generation, so one-off offers still see it.
        var existing = new HashSet<GameItem>(owned);
        foreach (var grid in new[] { shop.Front, shop.Back, shop.Buffer })
            foreach (var item in GraphUtils.FindAllChildrenType<GameItem>(grid))
                if (GeneralHelper.IsItemOwned(item) && existing.Add(item)) owned.Add(item);
    }

    internal GameItem[] OwnedMerchantItems(GameGridInventory ground)
    {
        if (merchant == null) return Array.Empty<GameItem>();
        return merchant.Front.childItems.Concat(merchant.Back.childItems).Concat(merchant.Buffer.childItems)
            .Where(GeneralHelper.IsItemOwned).Concat(ground.childItems).ToArray();
    }

    internal bool ReturnMerchantItems(GameGridInventory ground)
    {
        // Native merchant returns prioritize the shop back counter. Keep
        // leftovers at the merchant if the actual shared shop is full.
        if (!ReferenceEquals(bound, shop)) throw new InvalidOperationException("Return engineering goods into the shared shop.");
        var goods = OwnedMerchantItems(ground);
        bool complete = true;
        foreach (var item in goods)
        {
            var previous = item.parentInventory;
            int left = GraphUtils.TryAcceptAll(shop.Back, item);
            if (left > 0) left = GraphUtils.TryAcceptAll(entry.invElement, item, left);
            if (left > 0) left = GraphUtils.TryAcceptAll(entry.showcaseElement, item, left);
            if (left > 0) left = GraphUtils.TryAcceptAll(shop.Front, item, left);
            if (left == 0) continue;
            if (!ReferenceEquals(item.parentInventory, previous))
                throw new InvalidOperationException("A partial merchant return lost an item from its original grid.");
            complete = false;
        }
        return complete;
    }

    internal void ClearMerchantStock()
    {
        if (merchant == null || !ReferenceEquals(bound, merchant))
            throw new InvalidOperationException("Native merchant cleanup needs its own bound counters.");
        if (stockPaging) StockPageHelper.Clear();
        entry.ClearFrontInvNonOwned();
        entry.ClearBackInvNonOwned();
    }

    internal void CloseMerchant()
    {
        RequireDetachedMerchant();
        if (merchant.Front.childItems.Count != 0 || merchant.Back.childItems.Count != 0 || merchant.Buffer.childItems.Count != 0)
            throw new InvalidOperationException("Cannot release an engineering shop with items.");
        merchant.Pages?.DestroyEmptyPool();
        UnityEngine.Object.Destroy(merchant.Front.handler.gameObject);
        UnityEngine.Object.Destroy(merchant.Back.handler.gameObject);
        UnityEngine.Object.Destroy(merchant.Buffer.handler.gameObject);
        merchant = null;
    }

    internal void ParkMerchant()
    {
        RequireDetachedMerchant();
        // Keep the goods and merchant, but retire the last visitor's quote.
        merchant.DealItem = merchant.TabletItem = merchant.SelectedItem = null;
    }

    internal void CloseParkedMerchant()
    {
        if (merchant == null) return;
        RequireDetachedMerchant();
        using (Enter(true)) ClearMerchantStock();
        CloseMerchant();
    }

    private void RequireDetachedMerchant()
    {
        if (merchant == null || ReferenceEquals(shown, merchant) || ReferenceEquals(bound, merchant))
            throw new InvalidOperationException("The engineering shop must be detached.");
    }
}

[HarmonyPatch(typeof(EmporiumEntry), nameof(EmporiumEntry.GetAllOwnedItems))]
internal static class ExpeditionMerchantStockOwnership
{
    private static void Postfix(List<GameItem> __result) =>
        NativeWorld.Host?.ExpeditionCounters?.IncludeShopCounterGoods(__result);
}

[HarmonyPatch]
internal static class ExpeditionLocalTradeWindow
{
    private static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(NegociationUIManager), nameof(NegociationUIManager.OpenUI));
        yield return AccessTools.Method(typeof(NegociationUIManager), nameof(NegociationUIManager.CloseUI));
    }

    private static bool Prefix() => NativeWorld.Host?.ExpeditionCounters?.IsOffscreen != true;
}
