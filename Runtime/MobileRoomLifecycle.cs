using System;
using UnityEngine;

namespace ProbablyCoop;

internal sealed class MobileRoomLifecycle
{
    private bool active, paused, resumePending, keepAwakeRequested;
    private bool focused = true;
    private int? previousTimeout;

    internal void Focus(bool value)
    {
        focused = value;
        if (!value) Suspend();
    }

    internal void Pause(bool value)
    {
        paused = value;
        if (value) Suspend();
    }

    private void Suspend()
    {
        if (!active) return;
        resumePending = true;
        SetKeepAwake(false);
    }

    // Focus and pause callbacks may arrive in either order. Consume both once
    // on the first foreground frame, even if no Update ran while suspended.
    internal bool Tick(bool roomActive, bool keepAwake)
    {
        if (!roomActive)
        {
            Reset();
            return false;
        }
        if (!NativePlatform.IsAndroid) return false;
        active = true;
        if (paused || !focused) return false;
        SetKeepAwake(keepAwake);
        if (!resumePending) return false;
        resumePending = false;
        return true;
    }

    internal void Reset()
    {
        active = resumePending = false;
        SetKeepAwake(false);
    }

    private void SetKeepAwake(bool requested)
    {
        if (requested == keepAwakeRequested) return;
        keepAwakeRequested = requested;
        try
        {
            if (requested)
            {
                int original = Screen.sleepTimeout;
                if (original == SleepTimeout.NeverSleep) return;
                Screen.sleepTimeout = SleepTimeout.NeverSleep;
                previousTimeout = original;
            }
            else if (previousTimeout is int restore)
            {
                previousTimeout = null;
                // Respect a later change made by the game or another mod.
                if (Screen.sleepTimeout == SleepTimeout.NeverSleep)
                    Screen.sleepTimeout = restore;
            }
        }
        catch (Exception error)
        {
            Debug.LogWarning("[probably_coop] Android sleep timeout unavailable: " + error.GetType().Name);
        }
    }
}
