using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyVersion("0.4.1.0")]
[assembly: System.Reflection.AssemblyProduct("PGST Native")]
[assembly: System.Reflection.AssemblyTitle("PGST Native Duel")]
namespace PGST
{
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            try
            {
#if TEST
                if (args.Length != 3 || args[0] != "--bridge")
                    throw new ArgumentException("Test usage: --bridge <dir> <session>");
                using (var test = new Bridge(args[1], args[2], null))
                {
                    while (!File.Exists(Path.Combine(args[1], "bridge.stop")))
                    {
                        test.Tick();
                        Thread.Sleep(30);
                    }
                }
                return 0;
#else
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                bool uninstall = false, installOnly = false, setup = !String.Equals(Path.GetFileName(Application.ExecutablePath),
                    "PGST-Native.exe",StringComparison.OrdinalIgnoreCase);
                string game = null;
                for (int i = 0; i < args.Length; ++i)
                {
                    if (args[i] == "--uninstall") uninstall = true;
                    else if (args[i] == "--install") installOnly = true;
                    else if (args[i] == "--setup") setup = true;
                    else if (args[i] == "--play") setup = false;
                    else if ((args[i] == "--game" || args[i] == "--game-dir") && i + 1 < args.Length) game = args[++i];
                    else throw new ArgumentException("Usage: PGST-Native.exe [--game <Steam game folder>] [--setup | --play | --install | --uninstall]");
                }
                bool owner;
                using (var guard = new Mutex(true, @"Local\PGSTNative-27263398", out owner))
                {
                    if (!owner) throw new IOException(Setup.T("PGST Native is already running.","PGST Native уже запущен."));
                    string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                    string root = setup ? Setup.DefaultRoot(baseDir) : baseDir;
                    string data = Path.Combine(root, "local", "PGST-Native");
                    string saved = Path.Combine(data, "game.path");
                    if (game == null && File.Exists(saved))
                    {
                        string folder=File.ReadAllText(saved);
                        if(File.Exists(Path.Combine(folder,Install.Bin,Install.Exe))) game=folder;
                    }
                    if (game == null) game = Install.Find();
                    Install install;
                    if (uninstall || installOnly)
                    {
                        install=Setup.Target(game,root,uninstall);
                        if(uninstall)
                        {
                            install.RemoveSetup(Setup.Launcher(root),Application.ExecutablePath);
                            string desktop=Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                            if(!String.IsNullOrEmpty(desktop)) Setup.Shortcut(desktop,Setup.Launcher(root),true);
                        }
                        else install.PrepareSetup(Setup.Launcher(root),Application.ExecutablePath);
                        return 0;
                    }
                    if(setup || String.IsNullOrWhiteSpace(game))
                    {
                        using(var dialog=new Setup(game,root,Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)))
                        {
                            dialog.ShowDialog();
                            install=dialog.Ready;
                            if(install==null) return 0;
                        }
                    }
                    else
                    {
                        install=new Install(game,data);
                        install.Prepare();
                    }
                    string token = Guid.NewGuid().ToString("N");
                    using (var bridge = new Bridge(install.Live, token, install.SteamDll))
                    using (var process = Process.Start(install.LaunchInfo(token)))
                    {
                        if (process == null) throw new IOException(Setup.T("The game failed to start.","Не удалось запустить игру."));
                        while (!process.WaitForExit(30)) bridge.Tick();
                        return process.ExitCode;
                    }
                }
#endif
            }
            catch (Exception error)
            {
#if TEST
                Console.Error.WriteLine(error);
#else
                MessageBox.Show(error.Message, "PGST Native", MessageBoxButtons.OK, MessageBoxIcon.Error);
#endif
                return 1;
            }
        }
    }
}
