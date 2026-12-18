using System;
using System.IO;
using System.Threading;
using PGST;

static class CampaignCoordinatorTests
{
    const string Rules = "1,1,1,0,15,2,2,30,16,3,2,63,17,3,3";
    const string Final = "5,1,413219,15,13,15,15,2,28,31";

    static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    static string Field(CampaignCoordinator client, int field) { return client.LocalState.Split(',')[field]; }
    static int Phase(CampaignCoordinator client) { return Int32.Parse(Field(client,2)); }
    static string Generation(CampaignCoordinator client) { return Field(client,1); }
    static void Local(CampaignCoordinator client, string command, string data)
    {
        client.Local(command+","+Generation(client)+(data == null ? "" : ","+data));
    }
    static void Exchange(CampaignCoordinator host, CampaignCoordinator guest)
    {
        host.Tick();
        guest.Tick();
        host.Receive(guest.Outbound);
        guest.Receive(host.Outbound);
    }
    static void Enter(CampaignCoordinator host, CampaignCoordinator guest)
    {
        Exchange(host,guest);
        Check(Phase(host)==1 && Phase(guest)==1,"scene permitted for both before rules");
        Local(host,"rules",Rules);
        Local(guest,"rules",Rules);
        Exchange(host,guest);
        Check(Phase(host)==2 && Phase(guest)==2,"application gates are closed");
        Local(host,"applied",Field(host,7)+","+Field(host,12)+","+Field(host,8)+","+Field(host,9));
        Local(guest,"applied",Field(guest,12)+","+Field(guest,7)+","+Field(guest,8)+","+Field(guest,9));
        Exchange(host,guest);
        Check(Phase(host)==3 && Phase(guest)==3,"both readbacks accepted");
    }
    static void WaitForSave(CampaignCoordinator host, CampaignCoordinator guest)
    {
        Exchange(host,guest);
        for (int i=0;i<100 && Phase(guest)!=6 && Phase(guest)!=7 && Phase(guest)!=8;i++)
        {
            Exchange(host,guest);
            Thread.Sleep(10);
        }
    }
    static void Main(string[] args)
    {
        string root=Path.Combine(Path.GetFullPath(args[0]),Guid.NewGuid().ToString("N"));
        var store=new CampaignStore(root,"101",CampaignCoordinator.Ruleset);
        var host=new CampaignCoordinator(1,id => store);
        var guest=new CampaignCoordinator(2,id => { throw new Exception("guest opened the host world"); });
        host.Open(101,102);
        guest.Open(101,102);
        Check(!Directory.Exists(root),"host opened world before negotiation");
        Enter(host,guest);
        Check(Field(host,4)=="0" && Field(guest,4)=="0","new participants start at zero XP");
        string generation=Generation(guest);
        Local(guest,"final",Final);
        Exchange(host,guest);
        Check(Phase(guest)==4 && store.Load().Revision==1,"one report is insufficient");
        string previousFinal=guest.Outbound;
        Local(host,"final",Final);
        WaitForSave(host,guest);
        Check(Phase(host)==6 && Phase(guest)==6,"commit receipt received");
        Check(Field(host,4)=="28" && Field(guest,4)=="31","independent XP");
        Check(Field(host,6)=="1" && Field(guest,6)=="2" && Field(guest,7)=="16","native thresholds yield different limits");
        Check(Field(guest,16)=="31" && Field(guest,17)=="1" && Field(guest,18)=="15","visible progression receipt");
        host.Receive(previousFinal);
        Check(store.Load().Revision==2,"duplicate final did not commit twice");
        Local(guest,"next",null);
        Exchange(host,guest);
        Check(Phase(host)==6,"guest alone cannot start the next duel");
        Local(host,"next",null);
        Enter(host,guest);
        Check(Generation(guest)!=generation && Field(guest,7)=="16","rematch applied new profiles");
        host.Receive(previousFinal);
        guest.Local("final,"+generation+","+Final);
        Check(Phase(host)==3 && Phase(guest)==3,"old match and generation ignored");

        Local(host,"final","3,1,23,12,16,15,16,1,2,2");
        Local(guest,"final","3,1,23,12,16,15,16,1,2,2");
        host.Receive(guest.Outbound);
        Check(Phase(host)==5,"durable commit reported pending");
        host.Close();
        guest.Close();
        Check(store.Load().Revision==3,"commit finished through disconnect before receipt");
        host=new CampaignCoordinator(1,id => store);
        guest=new CampaignCoordinator(2,null);
        host.Open(101,102);
        guest.Open(101,102);
        Enter(host,guest);
        Check(Field(host,4)=="30" && Field(guest,4)=="33","rejoined from persistent profiles");

        Local(host,"final",Final);
        Local(guest,"final","5,1,413219,15,13,15,15,2,28,32");
        Exchange(host,guest);
        Check(Phase(host)==8 && Phase(guest)==8 && store.Load().Revision==3,"mismatched reports did not award XP");
        host.Close();
        guest.Close();
        host.Open(101,103);
        guest.Open(101,103);
        Enter(host,guest);
        Check(Field(host,4)=="30" && Field(guest,4)=="0" && store.Load().Players["102"].Xp==33,
            "new friend has a distinct profile");

        store.OnWrite=after => { if (!after) throw new IOException("Injected failure before replace"); };
        Local(host,"final",Final);
        Local(guest,"final",Final);
        WaitForSave(host,guest);
        Check(Phase(host)==7 && Phase(guest)==7 && store.Load().Revision==4,"both clients see an uncommitted save failure");
        store.OnWrite=null;
        Local(host,"retry",null);
        WaitForSave(host,guest);
        Check(Phase(guest)==6 && store.Load().Revision==5,"retry committed exactly once");
        Console.WriteLine("PASS coordination, asymmetric XP, rematch, stale data, reopen, disconnect, peer identity and write retry");
    }
}
