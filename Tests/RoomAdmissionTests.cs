using ProbablyCoop.Core;

internal static class RoomAdmissionTests
{
    internal static void Run()
    {
        var toHost=new Queue<byte[]>();
        var toGuest=new Queue<byte[]>();
        var fingerprint=new byte[Wire.FingerprintSize];
        var host=new CoopSession(true,fingerprint,(bytes,_)=>{toGuest.Enqueue(bytes);return true;},requireApproval:true);
        var guest=new CoopSession(false,fingerprint,(bytes,_)=>{toHost.Enqueue(bytes);return true;});
        byte[] oldRejection;

        Start(0);
        Check(host.JoinPending && guest.JoinPending && guest.State==LinkState.Handshake &&
            host.Native.Revision==0 && guest.Native.Snapshot==null,"pending applicant received a session");
        host.DeclineJoin(.1);
        oldRejection=toGuest.Dequeue(); // Simulate losing the initial datagram.
        guest.Tick(1); Drain(1);
        Check(host.State==LinkState.JoinDeclined && guest.State==LinkState.JoinDeclined,"lost decline did not recover on Hello retry");

        Start(2);
        Check(!guest.Receive(oldRejection,false,2.1) && guest.JoinPending,"refusal from a previous attempt affected a new applicant");
        host.ApproveJoin();
        Check(guest.Receive(toGuest.Dequeue(),false,2.1) && toHost.Count==1,"approved applicant did not receive a Welcome");
        host.SetAcceptingJoins(false,2.2);
        Drain(2.2); // Ready from the earlier Welcome must lose to the pause.
        Check(host.State==LinkState.JoinClosed && guest.State==LinkState.JoinClosed,"paused join accepted a late Ready");

        Start(3);
        Check(host.State==LinkState.JoinClosed && guest.State==LinkState.JoinClosed && !host.JoinPending,"closed room offered a pending admission");
        host.SetAcceptingJoins(true,3.5);
        Start(4);
        host.ApproveJoin(); Drain(4.1);
        Check(host.State==LinkState.Connected && guest.State==LinkState.Connected,"reopened room did not admit an approved new attempt");
        host.SetAcceptingJoins(false,4.2);
        guest.Tick(4.3); host.Tick(4.3); Drain(4.3);
        Check(host.State==LinkState.Connected && guest.State==LinkState.Connected,
            "pausing new joins interrupted an admitted guest");

        RejoinAfterClosedPort(fingerprint);
        OneUseReturnCode(fingerprint);
        using var localHost=new LoopbackLink(fingerprint,0,requireApproval:true);
        using var localGuest=new LoopbackLink(fingerprint,0,localHost.Code);
        DriveUntil(()=>localGuest.Session.JoinPending && localHost.Session.JoinPending);
        Check(localHost.Session.State==LinkState.Handshake && localGuest.Session.State==LinkState.Handshake,
            "direct port connected before room approval");
        localHost.Session.ApproveJoin();
        DriveUntil(()=>localHost.Session.State==LinkState.Connected && localGuest.Session.State==LinkState.Connected);
        Check(localHost.IssueReturnCode(2)=="","non-IPv4 local host issued return code");
        Console.WriteLine("PASS room admission: pending without snapshot, reject and packet loss, fresh retries, pause vs late Ready, existing guest retained, real UDP approval");

        void Start(double now)
        {
            host.DropPeer(); host.Connect(now); guest.Connect(now);
            guest.Tick(now); Drain(now);
        }
        void Drain(double now)
        {
            for(int round=0;round<12 && toHost.Count+toGuest.Count>0;round++)
            {
                while(toHost.TryDequeue(out byte[] bytes)) host.Receive(bytes,false,now);
                while(toGuest.TryDequeue(out byte[] bytes)) guest.Receive(bytes,false,now);
            }
        }
        void DriveUntil(Func<bool> condition)
        {
            double now=0;
            for(int i=0;i<40 && !condition();i++)
            {
                now+=.05;
                localGuest.Tick(now); localHost.Tick(now); localGuest.Tick(now);
                Thread.Sleep(5);
            }
            Check(condition(),"real UDP did not reach the expected admission state");
        }
    }

    private static void OneUseReturnCode(byte[] build)
    {
        using var owner = new LoopbackLink(build, 0, bindAddress: System.Net.IPAddress.Loopback, requireApproval:true);
        double now = 0;
        string ordinary = owner.Code;
        Check(owner.IssueReturnCode(now)=="", "issued before approval");

        void Until(LoopbackLink client, Func<bool> done, string failure)
        {
            for(int i=0;i<90 && !done();i++)
            {
                now += .03;
                client?.Tick(now);
                owner.Tick(now);
                client?.Tick(now);
                Thread.Sleep(2);
            }
            Check(done(),failure);
        }
        void Waiting() => Until(null,()=>owner.Session.State==LinkState.Waiting,"owner did not release peer");
        void Connected(LoopbackLink client) => Until(client,()=>owner.Session.State==LinkState.Connected &&
            client.Session.State==LinkState.Connected,"connection was not established");
        void Rejected(string code)
        {
            Waiting();
            int count=owner.Received;
            using var guest = new LoopbackLink(build,now,code);
            Until(guest,()=>guest.Sent>=2,"invalid code was not retried");
            Check(owner.Session.State==LinkState.Waiting && owner.Received==count &&
                guest.Received==0 && guest.Session.State==LinkState.Handshake, "invalid code accepted or reserved peer");
        }
        string Grant(bool pause=false, bool issue=true)
        {
            Waiting();
            using var first = new LoopbackLink(build,now,ordinary);
            Until(first,()=>first.Session.JoinPending && owner.Session.JoinPending,"ordinary invite skipped approval");
            owner.Session.ApproveJoin();
            Check(owner.IssueReturnCode(now)=="","issued before Ready");
            Connected(first);
            Check(first.IssueReturnCode(now)=="","guest issued a return code");
            if (!issue) return "";
            string code=owner.IssueReturnCode(now);
            Check(owner.Code==ordinary && code!=ordinary && DirectRoomEndpoint.TryParseCode(code,out var ip,out int port,out _) &&
                owner.LocalEndpoint.Equals(new System.Net.IPEndPoint(ip,port)),"return code changed room or endpoint");
            if(pause)
            {
                owner.Session.SetAcceptingJoins(false,now);
                owner.Tick(now);
                Check(owner.IssueReturnCode(now)=="","paused room issued a return code");
                owner.Session.SetAcceptingJoins(true,now);
            }
            return code;
        }

        string expired=Grant();
        Waiting();
        now+=300;
        Rejected(expired);
        string revoked=Grant();
        owner.RevokeReturnCode();
        Rejected(revoked);
        Rejected(Grant(pause:true));
        string superseded=Grant();
        Grant(issue:false); // An ordinary approved guest invalidates the outstanding invitation.
        Rejected(superseded);
        string good=Grant();
        Waiting();
        var incompatible=(byte[])build.Clone();
        incompatible[0]^=1;
        using(var wrong = new LoopbackLink(incompatible,now,good))
            Until(wrong,()=>wrong.Session.State==LinkState.Incompatible,"return code bypassed build check");
        Waiting();
        string replaced,next;
        using(var returning = new LoopbackLink(build,now,good))
        {
            Connected(returning);
            Check(!owner.Session.JoinPending && !returning.Session.JoinPending,"approval state lingered");
            replaced=owner.IssueReturnCode(now);
            next=owner.IssueReturnCode(now);
            Check(replaced!="" && next!="" && replaced!=next && next!=good,"replacement not unique");
            // Issuance does not switch the active key. The current guest can still play.
            returning.Session.ChangeTile(2,now);
            Until(returning,()=>owner.Session.Tiles==4 && returning.Session.Tiles==4,"rejoined guest could not play");
        }
        Rejected(good);
        Rejected(replaced);
        using(var again = new LoopbackLink(build,now,next)) Connected(again);
        Rejected(next);
        string declined=Grant();
        Waiting();
        using(var other = new LoopbackLink(build,now,ordinary))
        {
            Until(other,()=>owner.Session.JoinPending,"ordinary code no longer requires approval");
            owner.Session.DeclineJoin(now);
            Until(other,()=>other.Session.State==LinkState.JoinDeclined,"manual decline did not work");
        }
        Rejected(declined);
        Console.WriteLine("PASS IPv4 one-use return: normal approval, expiry, revocation, pause, decline, replacement, build checks, fresh connection, play and replay rejection");
    }

    // A closed loopback UDP port can leave a reset indication per late datagram
    // on Windows. Other platforms can legitimately deliver no errors at all.
    private static void RejoinAfterClosedPort(byte[] fingerprint)
    {
        using var owner = new LoopbackLink(fingerprint, 0, bindAddress: System.Net.IPAddress.Loopback, requireApproval:true);
        using(var first = new LoopbackLink(fingerprint, 0, owner.Code))
        {
            for(int i=0;i<80 && first.Session.State!=LinkState.Connected;i++)
            {
                double t=i*0.01;
                first.Tick(t); owner.Tick(t);
                if(owner.Session.JoinPending) owner.Session.ApproveJoin();
                Thread.Sleep(3);
            }
            Check(first.Session.State==LinkState.Connected && owner.Session.State==LinkState.Connected,"setup for closed-port rejoin");
        }
        // The old client has exited but its goodbye has not been pumped yet.
        for(int i=0;i<96;i++)
        {
            owner.Session.MoveCursor((ushort)i,0,true,false);
            if((i&7)==7) Thread.Sleep(2);
        }
        owner.Tick(1);
        using var second = new LoopbackLink(fingerprint, 2, owner.Code);
        int ticks=0;
        for(;ticks<16 && !owner.Session.JoinPending;ticks++)
        {
            second.Tick(2+ticks*0.02);
            Thread.Sleep(4);
            owner.Tick(2+ticks*0.02);
        }
        Check(owner.Session.JoinPending && owner.Session.State==LinkState.Handshake,
            "new application stuck behind stale UDP errors after "+ticks+" ticks");
        Console.WriteLine("PASS direct IPv4 rejoin after 96 late datagrams; approval pending after "+ticks+" ticks");
    }

    private static void Check(bool pass,string message)
    { if(!pass) throw new Exception(message); }
}
