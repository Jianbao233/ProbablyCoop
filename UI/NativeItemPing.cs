using System.Collections.Generic;
using System.Linq;
using ProbablyCoop.Core;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace ProbablyCoop;

internal sealed class NativeItemPing
{
    private ReplicaLink.Stamp stamp;
    private ulong seen, context;
    private uint entity;
    private double until;
    private GameInventory markedInventory;
    private readonly List<(PixelElement Target, RectTransform Marker)> markers =
        new List<(PixelElement Target, RectTransform Marker)>();
    private readonly List<RaycastResult> hits=new List<RaycastResult>();

    internal void Tick(CoopSession session,bool canInput,Vector2 mouse,double now)
    {
        if(session==null || !stamp.IsCurrent(session.Native))
        {
            Clear();
            seen=0;
            if(session==null) return;
            stamp=session.Native.CaptureStamp();
        }

        var world=NativeGuest.Active ? NativeWorld.Guest : NativeWorld.Host;
        if(world==null || NativeGuest.Active && !world.Ready) { Clear(); return; }

        var incoming=session.RemoteItemPing;
        if(incoming.Serial>seen)
        {
            seen=incoming.Serial;
            if(incoming.Context==world.ItemPingContext) Mark(world,incoming.Entity,incoming.Context,now);
        }
        var key=CoopSettings.ItemPingKey;
        if(canInput && key!=KeyCode.None && Input.GetKeyDown(key)) TryMarkAt(session,world,mouse,now);

        if(entity==0) return;
        var target=now<until && world.ItemPingContext==context ? MarkableItem(world,entity) : null;
        if(target==null || !ReferenceEquals(target.parentInventory,markedInventory)) { Clear(); return; }
        for (int i = markers.Count - 1; i >= 0; i--)
        {
            var entry = markers[i];
            var marker = entry.Marker;
            if (marker == null || !IsRendered(entry.Target))
            {
                DestroyMarker(marker);
                markers.RemoveAt(i);
                continue;
            }
            var bounds=NativePointer.ElementBounds(entry.Target);
            marker.anchoredPosition=new Vector2(bounds.xMin,bounds.yMin)-Vector2.one;
            marker.sizeDelta=bounds.size+Vector2.one*2;
            marker.SetAsLastSibling();
        }
        if (markers.Count == 0) Clear();
    }

    internal bool TryMarkAt(CoopSession session, NativeWorld world, Vector2 mouse, double now)
    {
        var events = EventSystem.current;
        if (events == null || HasFocusedInput(events.currentSelectedGameObject)) return false;

        hits.Clear();
        events.RaycastAll(new PointerEventData(events) { position = mouse }, hits);
        var item = hits.Count == 0 ? null : ItemAt(hits[0].gameObject);
        uint id = item == null ? 0 : world.PointerIdentity(item);
        ulong current = world.ItemPingContext;
        if (!IsRendered(MarkableItem(world, id)) || !session.SendItemPing(id, current, now)) return false;
        Mark(world, id, current, now);
        return true;
    }

    private static bool HasFocusedInput(GameObject selected)
    {
        // Unity can retain a destroyed object in the selection or raycast list.
        // Use Unity's lifetime-aware equality before calling native APIs.
        if(selected==null || !selected.activeInHierarchy) return false;
        var textInput=selected.GetComponentInParent<TMP_InputField>();
        if(textInput!=null && textInput.isFocused) return true;
        var legacyInput=selected.GetComponentInParent<InputField>();
        return legacyInput!=null && legacyInput.isFocused;
    }

    private static GameItem ItemAt(GameObject hit)
    {
        if(hit==null || !hit.activeInHierarchy) return null;
        var node=hit.GetComponentInParent<TreeNodeRender>();
        return node!=null && node.FindParentElement() is GameItemElement item && IsRendered(item) ? item : null;
    }

    private static bool IsRendered(PixelElement target)
    {
        if(target==null || target is GameItemElement item && item.IsDestroyed()) return false;
        var handler=target.handler;
        return handler!=null && handler.gameObject.activeInHierarchy && target.rectTransform!=null;
    }

    private static GameItemElement MarkableItem(NativeWorld world,uint id)
    {
        if(id==0 || world.PointerElement(id) is not GameItemElement item || item.parentInventory==null ||
            NativeContainerAccess.BehindLock(item.parentInventory)) return null;
        return item;
    }

    private void Mark(NativeWorld world,uint id,ulong generation,double now)
    {
        var item=MarkableItem(world,id);
        if (item == null) return;
        bool showItem = IsRendered(item);
        if (!showItem && !NativeWorld.CanSeeItemPing(item)) return;

        Clear();
        entity=id;
        context=generation;
        markedInventory=item.parentInventory;
        until=now+3;
        var targets=new List<PixelElement>();
        if (showItem) targets.Add(item);
        foreach(var parent in GraphUtils.FindParentsType<GameItem>(markedInventory,passthrough:static _=>true))
        {
            if(parent is PixelElement element && !targets.Contains(element)) targets.Add(element);
            if(parent.contentWindow is PixelWindow window && IsRendered(window) && !targets.Contains(window))
                targets.Add(window);
        }
        if(showItem && markedInventory is PixelElement parentInventory && IsRendered(parentInventory))
            targets.Add(parentInventory);
        foreach(var target in targets.Distinct())
        {
            if(!IsRendered(target)) continue;
            if(target is GameItem game && NativeContainerAccess.BehindLock(game.parentInventory)) continue;
            var targetMarker=(RectTransform)new GameObject("ProbablyCoopItemPing",typeof(RectTransform)).transform;
            targetMarker.SetParent(target.rectTransform,false);
            targetMarker.anchorMin=targetMarker.anchorMax=target.rectTransform.pivot;
            targetMarker.pivot=Vector2.zero;
            AddEdge(targetMarker,new Vector2(0,0),new Vector2(1,0),new Vector2(0,2));
            AddEdge(targetMarker,new Vector2(0,1),new Vector2(1,1),new Vector2(0,2));
            AddEdge(targetMarker,new Vector2(0,0),new Vector2(0,1),new Vector2(2,0));
            AddEdge(targetMarker,new Vector2(1,0),new Vector2(1,1),new Vector2(2,0));
            markers.Add((target,targetMarker));
        }
        var notice = !showItem ? StoreUIManager.Instance : null;
        if (notice != null)
            notice.Notify(ModHelper.GetLocalized("probably_coop", "item_ping_notice", item.GetDisplayName()));
        if (notice != null || markers.Count > 0) EmporiumAudioPlayer.Instance?.Play();
        if (markers.Count == 0) Clear();
    }

    private static void AddEdge(RectTransform parent,Vector2 min,Vector2 max,Vector2 size)
    {
        var edge=new GameObject("Edge",typeof(RectTransform),typeof(Image)).GetComponent<Image>();
        edge.raycastTarget=false;
        edge.color=new Color(1f,0.84f,0.28f);
        var rect=edge.rectTransform;
        rect.SetParent(parent,false);
        rect.anchorMin=min;
        rect.anchorMax=max;
        rect.sizeDelta=size;
        rect.anchoredPosition=Vector2.zero;
    }

    internal void Clear()
    {
        foreach(var entry in markers)
            DestroyMarker(entry.Marker);
        markers.Clear();
        entity=0;
        markedInventory=null;
    }

    private static void DestroyMarker(RectTransform marker)
    {
        if (marker == null) return;
        marker.gameObject.SetActive(false);
        Object.Destroy(marker.gameObject);
    }
}
