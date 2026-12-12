using System;
using PGST;
class PrivateSmoke {
 static int Main(string[] args){
  try{
   using(var host=Link.Host(args[0],false)){
    for(int i=0;i<40;i++){host.Tick();System.Threading.Thread.Sleep(30);}
    Console.WriteLine("Steam init, private host, callbacks: " + host.Status);
    return host.Code.StartsWith("PGST1.") ? 0 : 1;
   }
  } catch(Exception e){Console.WriteLine(e.Message);return 2;}
 }
}
