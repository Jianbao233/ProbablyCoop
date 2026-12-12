#if PROBABLY_COOP_GRID_QA
using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using ProbablyCoop.Core;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace ProbablyCoop;

internal sealed partial class NativeBackgroundQa
{
    private static readonly bool ItemPingQa = Environment.GetCommandLineArgs().Contains("--probably-coop-qa-item-ping");
    private const string PingBagName = "QA marked bag", PingItemName = "QA item inside marked bag";
    private static GameObject expiredPingHit;
    private static bool expiredPingHitSupplied;
    private static int activePingMark, pingButtonSounds;
    private GameItemElement pingBag, pingItem;
    private int pingAccepted;

    private void TickItemPingHost(RoomSelector room, double now)
    {
        if (room.Session?.State != LinkState.Connected || room.Session.Native.FullRevision == 0 ||
            NativeWorld.Host?.PartnerSetupRequiredForQa != false) return;
        if (stage == 1)
        {
            AdvCalendarUIManager.Instance?.CloseUI();
            pingBag = (GameItemElement)DirectoryMaster.Item("backpack_small");
            pingItem = (GameItemElement)DirectoryMaster.Item("small_bottled_water");
            PlaceReloadFixture(pingBag, PingBagName);
            GeneralHelper.SetCustomName(pingItem, PingItemName);
            GeneralHelper.SetItemOwned(pingItem, true);
            ActorGameplayPlace(pingBag.contentWindow.childElement as GameInventory, pingItem);
            ItemMouseDoubleClickHandler.current.OpenContentAction(pingBag, new Vector2(490, 315));
            stage = 2;
            return;
        }
        var ping = room.Session.RemoteItemPing;
        if (stage == 4)
        {
            if (now < next) return;
            Require(!HasPingOutline(pingBag) && !HasPingOutline(pingItem), "expired marker left a stale outline");
            Record("PASS host item ping expired", "closed-container outline and contents cleared after the original duration");
            done = true;
            return;
        }
        if (ping.Serial != (ulong)stage - 1) return;
        Require(ping.Entity == NativeWorld.Host.PointerIdentity(pingItem) && ping.Context == NativeWorld.Host.ItemPingContext,
            "host received a mark for another item or shop context");
        if (stage == 2)
        {
            Require(HasPingOutline(pingItem) && HasPingOutline(pingBag) && pingButtonSounds == 1,
                "open container needs both outlines and one original button sound");
            Record("PASS host open container ping", "real IPv4 mark found the original item and the enclosing bag");
            NativeOffscreenCapture.Capture("qa-ping-open-container");
            pingBag.contentWindow.Hide();
            stage = 3;
            return;
        }
        Require(!pingBag.contentWindow.IsVisible() && !HasPingOutline(pingItem) && HasPingOutline(pingBag) && pingButtonSounds == 2,
            "the closed container did not highlight its visible parent and ring once without opening the item window");
        Record("PASS host closed container ping", "the bag outline identifies the item without opening its private local window");
        NativeOffscreenCapture.Capture("qa-ping-closed-container");
        stage = 4;
        next = now + 3.2;
    }

    private void TickItemPingGuest(RoomSelector room, double now)
    {
        var session = room.Session;
        var world = NativeWorld.Guest;
        if (session?.State != LinkState.Connected || world?.Ready != true || now < next) return;
        if (stage == 0)
        {
            pingBag = world.Objects.Values.OfType<GameItemElement>().SingleOrDefault(item => GeneralHelper.GetCustomName(item) == PingBagName);
            pingItem = world.Objects.Values.OfType<GameItemElement>().SingleOrDefault(item => GeneralHelper.GetCustomName(item) == PingItemName);
            if (pingBag == null || pingItem == null) return;
            Require(CoopSettings.ItemPingKey == KeyCode.Mouse2, "the disposable QA profile needs the default mouse binding");
            AdvCalendarUIManager.Instance?.CloseUI();
            ItemMouseDoubleClickHandler.current.OpenContentAction(pingBag, new Vector2(490, 315));
            stage = 1;
            next = now + 1;
            return;
        }
        if (stage == 4)
        {
            Require(pingAccepted == 2 && pingButtonSounds == 2 && world.AuditProjection(out _),
                "stale pointer work altered the projection or original sound count");
            Finish("PASS guest item ping recovery");
            return;
        }
        var rect = pingItem.rectTransform;
        var canvas = rect.GetComponentInParent<Canvas>()?.rootCanvas;
        var camera = canvas == null || canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
        var mouse = RectTransformUtility.WorldToScreenPoint(camera, rect.TransformPoint(NativePointer.ElementBounds(pingItem).center));
        var marker = NativePointer.Current.QaItemPing;
        if (stage == 1)
        {
            NativeOffscreenCapture.Capture("qa-ping-guest-item");
            var selected = new GameObject("QA expired selected item");
            EventSystem.current.SetSelectedGameObject(selected);
            UnityEngine.Object.DestroyImmediate(selected);
            Require(selected == null && ReferenceEquals(EventSystem.current.currentSelectedGameObject, selected), "expired selection fixture disappeared from the native event system");
            try { Require(marker.TryMarkAt(session, world, mouse, now), "stale selection prevented a valid mark"); }
            finally { EventSystem.current.SetSelectedGameObject(null); }
            Require(HasPingOutline(pingItem) && HasPingOutline(pingBag), "guest failed to display its own original mark");
            Record("PASS guest expired selection", "Unity discarded a destroyed selected object and marked the real item using the original raycast");
            pingAccepted++;
        }
        else if (stage == 2)
        {
            expiredPingHit = new GameObject("QA expired mark hit");
            UnityEngine.Object.DestroyImmediate(expiredPingHit);
            try
            {
                Require(!marker.TryMarkAt(session, world, mouse, now) && expiredPingHitSupplied,
                    "destroyed raycast hit was not suppressed");
            }
            finally { expiredPingHit = null; }
            Record("PASS guest expired raycast", "destroyed top hit was ignored and sent no network mark");
        }
        else
        {
            Require(marker.TryMarkAt(session, world, mouse, now), "valid mark remained broken after the stale hit");
            pingAccepted++;
        }
        stage++;
        next = now + (stage == 4 ? 4 : 0.9);
    }

    private static bool HasPingOutline(GameItemElement item)
    {
        var root = item.rectTransform;
        if (root == null) return false;
        foreach (Transform outline in root)
            if (outline.name == "ProbablyCoopItemPing" && outline.gameObject.activeInHierarchy && outline.childCount == 4 &&
                outline.GetComponentsInChildren<Image>().All(edge => !edge.raycastTarget)) return true;
        return false;
    }

    [HarmonyPatch(typeof(EventSystem), nameof(EventSystem.RaycastAll))]
    private static class ItemPingExpiredRaycast
    {
        [HarmonyPrepare] private static bool Prepare() => ItemPingQa;
        private static void Postfix(List<RaycastResult> raycastResults)
        {
            if (ReferenceEquals(expiredPingHit, null)) return;
            raycastResults.Insert(0, new RaycastResult { gameObject = expiredPingHit });
            expiredPingHitSupplied = true;
        }
    }

    [HarmonyPatch(typeof(NativeItemPing), "Mark")]
    private static class ItemPingSoundScope
    {
        [HarmonyPrepare] private static bool Prepare() => ItemPingQa;
        private static void Prefix() => activePingMark++;
        private static void Finalizer() => activePingMark--;
    }

    [HarmonyPatch(typeof(EmporiumAudioPlayer), nameof(EmporiumAudioPlayer.Play), new Type[0])]
    private static class ItemPingButtonSound
    {
        [HarmonyPrepare] private static bool Prepare() => ItemPingQa;
        private static void Postfix(bool __runOriginal)
        {
            if (activePingMark > 0 && __runOriginal) pingButtonSounds++;
        }
    }
}
#endif
