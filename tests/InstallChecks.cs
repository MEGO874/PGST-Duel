using System;
using PGST;
using System.Drawing;
using System.Windows.Forms;
using System.IO;
internal class InstallChecks
{
    static void Require(bool ok,string s)
    { if(!ok)throw new Exception("FAIL "+s);Console.WriteLine("PASS "+s); }
    [STAThread]
    static void Main(string[] args)
    {
        string source=Install.Find();
        Require(!String.IsNullOrEmpty(source),"Steam detection");
        string data=Path.GetFullPath(args[0]);
        if(args.Length==2 && args[1]=="build")
        {
            Console.WriteLine(new Install(source,data).DetectBuildId());
            return;
        }
        if(args.Length==2 && args[1]=="setup")
        {
            SetupTest(source,data);
            return;
        }
        var d=new Install(source,data);
        if(args.Length==2 && args[1]=="prepare")
        {
            d.Prepare();
            Require(d.Installed,"prepared");
            return;
        }
        var mod=Path.Combine(d.Live,@"ue4ss\Mods\Duel\Scripts\main.lua");
        {
            Require(!Directory.Exists(data),"empty test directory");
            string wrong=data+"-wrong";
            string binary=Path.Combine(wrong,Install.Bin,Install.Exe);
            Directory.CreateDirectory(Path.GetDirectoryName(binary));
            File.WriteAllText(binary,"invalid");
            try {new Install(wrong,data).Prepare();throw new Exception("unexpected success");}
            catch(IOException) {Require(!Directory.Exists(data),"wrong build refused before writes");}
            d.Prepare();
            Require(d.Installed,"first install");
            var exe=Path.Combine(d.Live,Install.Exe);
            var timestamp=File.GetLastWriteTimeUtc(exe);
            string original=File.ReadAllText(mod);
            Require(original.Contains("PGST_DUEL_SESSION") && !original.Contains("cmd.lua"),"release contains no test hooks");
            d.Prepare();Require(File.GetLastWriteTimeUtc(exe)==timestamp,"repeat install");
            File.Copy(mod,mod+".original");
            File.WriteAllText(mod,"--previous version");
            d.Prepare();
            Require(File.ReadAllText(mod)==original && Directory.GetFiles(Path.Combine(data,"Previous")).Length==1,"update and backup");
        }
        string sentinel=Path.Combine(d.Live,"preserve.txt");File.WriteAllText(sentinel,"do not delete");
        d.Remove();
        Require(!d.Installed && !File.Exists(mod) && File.Exists(sentinel),"uninstall preserved unrelated files");
        Console.WriteLine("RESULT: PASS");
    }
    static void SetupTest(string source,string root)
    {
        Require(!Directory.Exists(root),"fresh setup directory");
        Application.EnableVisualStyles();
        Directory.CreateDirectory(root);
        string desktop=Directory.CreateDirectory(Path.Combine(root,"desktop")).FullName;
        string shortcut=Path.Combine(desktop,"PGST Native.lnk");
        string exe=Setup.Launcher(root);
        string self=Application.ExecutablePath;
        foreach(bool ru in new[]{false,true})
        {
            Setup.Russian=ru;
            using(var ui=new Setup(source,root,desktop))
            using(var bitmap=new Bitmap(ui.Width,ui.Height))
            {
                Require(ui.AcceptButton.ToString().Contains(ru?"Установить и играть":"Install and play"),"button translation");
                ui.ShowInTaskbar=false;
                ui.Opacity=0;
                ui.Show();
                ui.DrawToBitmap(bitmap,new Rectangle(0,0,bitmap.Width,bitmap.Height));
                ui.Close();
                bitmap.Save(Path.Combine(root,ru?"ru.png":"en.png"));
            }
        }
        try { Setup.Target(source,source,false);throw new Exception("accepted Steam folder"); }
        catch(IOException) { Require(true,"Steam destination blocked"); }
        var d=Setup.Target(source,root,false);
        File.WriteAllText(exe,"unrelated");
        try { d.PrepareSetup(exe,self);throw new Exception("unknown launcher replaced"); }
        catch(IOException) { Require(File.ReadAllText(exe)=="unrelated" && !Directory.Exists(d.Data),"preserve unrelated launcher"); }
        File.Delete(exe);
        using(var ui=new Setup(source,root,desktop))
        {
            ui.ShowInTaskbar=false;
            ui.Opacity=0;
            ui.Shown+=delegate { ui.AcceptButton.PerformClick(); };
            ui.ShowDialog();
            Require(ui.Ready!=null && ui.Ready.Installed,"Install and play returned launch target");
        }
        Require(File.Exists(exe) && d.Installed && File.ReadAllText(d.SavedSource)==d.Source,"GUI installation and saved source");
        Require(File.Exists(shortcut),"shortcut created");
        d.PrepareSetup(exe,self);
        Require(Setup.DefaultRoot(root)==root,"reuse installation");
        Setup.Shortcut(desktop,self,true);
        Require(File.Exists(shortcut),"unrelated shortcut preserved");
        Setup.Shortcut(desktop,exe,true);
        d.RemoveSetup(exe,self);
        Require(!File.Exists(exe) && !d.Installed && !File.Exists(shortcut),"remove launcher, shortcut and duel");
    }
}
