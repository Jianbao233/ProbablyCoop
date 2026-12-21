namespace ProbablyCoop.Core;

// Called at a regular capture opportunity, after the transport and stock audit.
// Keep an extra second at normal cadence for follow-up events after each action.
internal sealed class PassiveCaptureWindow
{
    private double last, fastUntil;
    private bool merged;
    private int steps=1;
    internal bool Defer(double now,bool changed,bool busy,bool eligible,bool customer,bool legacyIdle)
    {
        if(changed || busy) fastUntil=now+1;
        if(!changed && !busy && (legacyIdle || (eligible && now>=fastUntil && now-last<(customer ? 1.2 : 1.6))))
        {
            merged |= eligible && !legacyIdle;
            return true;
        }
        // Defer may be queried every frame. Count elapsed poll intervals only.
        steps=merged ? System.Math.Max(1,(int)(System.Math.Min(2,now-last)*4)) : 1;
        merged=false;
        last=now;
        return false;
    }
    // Several poll intervals can elapse between two passive captures. Scheduling
    // every overdue item at now + period collapses all buckets into one burst.
    // Realign only expired tickets, never beyond the original upper bound.
    internal static long NextAudit(long pass,long capture,uint id,int step,int period)
    {
        int buckets=(period+step-1)/step;
        uint mixed=unchecked(id * 2654435761u);
        int phase=(int)(((ulong)mixed*(uint)buckets)>>32);
        int distance=phase-(int)(capture%buckets);
        if(distance<=0) distance+=buckets;
        return pass+System.Math.Min(period,distance*step);
    }

    internal int AdvanceAudit()
    {
        int count=steps;
        steps=1;
        return count;
    }
}
