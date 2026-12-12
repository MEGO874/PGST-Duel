using System;
using System.IO;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace PGST
{
    internal sealed class Install
    {
        public const string Name="PUKEY_GODDESS_SHOT_TRICK";
        public const string Exe=Name+"-Win64-Shipping.exe";
        public const string Bin=Name+@"\Binaries\Win64\";
        const string Api=@"Engine\Binaries\ThirdParty\Steamworks\Steamv164\Win64\steam_api64.dll";
        const string Original="AAE6CB98BA6A8CC109CA9708174995A997B34C9E2D7AD2C29D2068F2975AE1B7";
        const string Redirected="821412C624816E337F442A91640A2078871C0EA06FFBB06E7F50AE5E1161FC5E";
        const string Marker="PGST-Native-27263398";
        public readonly string Source,Data,Game;
        public string SteamDll { get { return Path.Combine(Source,Api); } }
        public bool Installed { get { return File.Exists(Path.Combine(Game,Bin+Exe)); } }
        public string Live { get { return Path.Combine(Game,Bin); } }

        public Install(string source,string directory)
        {
            Source=Path.GetFullPath(source).TrimEnd('\\');
            Data=Path.GetFullPath(directory).TrimEnd('\\');
            Game=Path.Combine(Data,"Table");
            if ((Data+"\\").StartsWith(Source+"\\",StringComparison.OrdinalIgnoreCase) ||
                (Source+"\\").StartsWith(Data+"\\",StringComparison.OrdinalIgnoreCase))
                throw new IOException(Setup.T("Keep PGST Native outside the Steam game folder.","Не размещайте PGST Native в папке игры Steam."));
        }
        public static string Find()
        {
            var roots=new List<string>();
            foreach(string path in new []{
                Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam","SteamPath","") as string,
                Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam","InstallPath","") as string,
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),"Steam")})
            {
                if(String.IsNullOrEmpty(path)) continue;
                roots.Add(path);
                string file=Path.Combine(path,"steamapps","libraryfolders.vdf");
                if(File.Exists(file))
                    foreach(Match m in Regex.Matches(File.ReadAllText(file),"\"path\"\\s+\"([^\"]+)\""))
                        roots.Add(m.Groups[1].Value.Replace(@"\\",@"\"));
            }
            foreach(string root in roots)
            {
                string apps=Path.Combine(root,"steamapps");
                string acf=Path.Combine(apps,"appmanifest_4150720.acf");
                if(!File.Exists(acf)) continue;
                Match title=Regex.Match(File.ReadAllText(acf),"\"installdir\"\\s+\"([^\"]+)\"");
                string path=Path.Combine(apps,"common",title.Success ? title.Groups[1].Value : Name);
                if(File.Exists(Path.Combine(path,Bin+Exe))) return path;
            }
            return null;
        }
        static string Hash(Stream stream)
        {
            using(var sha=SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","");
        }
        static string Hash(string path) { using(var s=File.OpenRead(path)) return Hash(s); }
        static byte[] Resource(string key)
        {
            using(var s=Assembly.GetExecutingAssembly().GetManifestResourceStream(key))
            using(var memory=new MemoryStream())
            {
                if(s==null) throw new IOException(Setup.T("Missing embedded file "+key,"Отсутствует встроенный файл "+key));
                s.CopyTo(memory); return memory.ToArray();
            }
        }
        static IEnumerable<string> Entries()
        {
            foreach(string line in Encoding.ASCII.GetString(Resource("manifest")).Split('\n'))
                if(line.Trim().Length>65) yield return line.Trim();
        }
        static Dictionary<string,string> Files()
        {
            return new Dictionary<string,string>{
                {"dwmapi.dll","proxy"},{@"ue4ss\UE4SS.dll","loader"},
                {@"ue4ss\LICENSE","license"},{@"ue4ss\UE4SS-settings.ini","settings"},
                {@"ue4ss\UE4SS_SDK_Backends\UE4SS.json","backend"},
                {@"ue4ss\Mods\mods.txt","enabled"},{@"ue4ss\Mods\Duel\Scripts\main.lua","duel"}};
        }
        // No links to a user's store files. Only packaged, hash-identified paths are managed.
        static void CheckPath(string path)
        {
            for(string p=path; p!=null; p=Path.GetDirectoryName(p))
                if((File.Exists(p)||Directory.Exists(p)) && (File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)
                    throw new IOException(Setup.T("Choose a local folder without links for PGST Native.","Выберите локальную папку без символических ссылок."));
        }
        public void Validate()
        {
            string path=Path.Combine(Source,Bin+Exe);
            if(!File.Exists(path) || Hash(path)!=Original || !File.Exists(SteamDll) ||
                Hash(SteamDll)!="711B03B7A971C5DDEC556C503CBF43DA29BFD0F4D89ABCA1B54953019D96B6CD")
                throw new IOException(Setup.T("Requires Steam build 27263398 (1.0.1.3088). Verify the game in Steam or use a matching mod build.","Нужна сборка Steam 27263398 (1.0.1.3088). Проверьте файлы в Steam или используйте совместимую версию мода."));
        }
        void CheckOwner(bool create)
        {
            CheckPath(Data);
            string flag=Path.Combine(Data,"duel.id");
            if(!Directory.Exists(Data) && create)
            {
                Directory.CreateDirectory(Data);
                File.WriteAllText(flag,Marker);
            }
            if(!File.Exists(flag)||File.ReadAllText(flag)!=Marker) throw new IOException(Setup.T("The duel data folder is not recognized. Move the app to an empty folder.","Не удалось определить папку дуэли. Укажите пустую папку установки."));
            CheckPath(Game);
        }
        void Backup(string path)
        {
            if(!File.Exists(path)) return;
            string dest=Path.Combine(Data,"Previous",Guid.NewGuid().ToString("N")+"-"+Path.GetFileName(path));
            CheckPath(dest);
            Directory.CreateDirectory(Path.GetDirectoryName(dest));
            File.Move(path,dest);
        }
        // The Steam Cloud path lives outside Unreal's -UserDir. Only the copy gets a new
        // save-folder name. Check the exact input literal and the entire resulting image.
        static void RedirectSave(string path)
        {
            const int offset=0x793b998;
            var check=Encoding.Unicode.GetBytes("AllianceArts\0");
            var folder=Encoding.Unicode.GetBytes("PGSTNative01\0");
            using(var f=new FileStream(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
            {
                f.Position=offset;
                foreach(var b in check) if(f.ReadByte()!=b) throw new InvalidDataException(Setup.T("Save location could not be isolated.","Не удалось отделить сохранения дуэли."));
                f.Position=offset;
                f.Write(folder,0,folder.Length);
            }
            if(Hash(path)!=Redirected) throw new InvalidDataException(Setup.T("Copy failed save isolation check.","Проверка отдельного пути сохранений не пройдена."));
        }
        public string SavedSource { get { return Path.Combine(Data,"game.path"); } }
        const string Portable04="0D56ADF4E50506C21963ECD3F21D9E980497ADEB3A2B40975925C95A8562754E";
        bool OwnsLauncher(string exe,string hash)
        {
            string receipt=Path.Combine(Data,"launcher.sha256");
            CheckPath(receipt);
            return File.Exists(exe) && (hash==Portable04 ||
                (File.Exists(receipt) && File.ReadAllText(receipt)==hash));
        }
        void SaveSetting(string path,string value)
        {
            CheckPath(path);
            if(File.Exists(path) && File.ReadAllText(path)==value) return;
            Backup(path);
            using(var output=new StreamWriter(new FileStream(path,FileMode.CreateNew,FileAccess.Write)))
                output.Write(value);
        }
        internal void PrepareSetup(string exe,string self)
        {
            CheckPath(exe);
            string current=File.Exists(exe) ? Hash(exe) : null;
            string wanted=Hash(self);
            if(current!=null && current!=wanted && !OwnsLauncher(exe,current))
                throw new IOException(Setup.T("An unknown PGST-Native.exe exists here. Choose a different folder.",
                    "В этой папке уже есть неизвестный PGST-Native.exe. Выберите другую папку."));
            Prepare();
            if(current!=wanted)
            {
                string temp=exe+"."+Guid.NewGuid().ToString("N")+".part";
                try
                {
                    File.Copy(self,temp);
                    if(Hash(temp)!=wanted) throw new IOException(Setup.T("Launcher verification failed.","Проверка файла запуска не пройдена."));
                    if(current!=null) Backup(exe);
                    File.Move(temp,exe);
                }
                finally { if(File.Exists(temp)) File.Delete(temp); }
            }
            SaveSetting(Path.Combine(Data,"launcher.sha256"),wanted);
            SaveSetting(SavedSource,Source);
        }
        internal void RemoveSetup(string exe,string self)
        {
            CheckPath(exe);
            Remove();
            if(!String.Equals(exe,self,StringComparison.OrdinalIgnoreCase) &&
               File.Exists(exe) && OwnsLauncher(exe,Hash(exe))) File.Delete(exe);
        }
        public void Prepare()
        {
            Validate();
            EnsureStopped();
            CheckOwner(true);
            foreach(string line in Entries())
            {
                string name=line.Substring(65), expected=line.Substring(0,64);
                string src=Path.Combine(Source,name), dest=Path.Combine(Game,name);
                CheckPath(dest);
                if(File.Exists(dest) && Hash(dest)==(name==Bin+Exe ? Redirected:expected)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(dest));
                string temp=Path.Combine(Data,Guid.NewGuid().ToString("N")+".part");
                try
                {
                    File.Copy(src,temp);
                    if(Hash(temp)!=expected) throw new IOException(Setup.T("Unexpected game file "+name+". Verify Steam build 27263398.","Неожиданный файл "+name+". Проверьте сборку Steam 27263398."));
                    if(name==Bin+Exe) RedirectSave(temp);
                    Backup(dest);
                    File.Move(temp,dest);
                }
                finally { if(File.Exists(temp)) File.Delete(temp); }
            }
            foreach(var item in Files())
            {
                byte[] bytes=Resource(item.Value);
                string path=Path.Combine(Live,item.Key);
                CheckPath(path);
                using(var ms=new MemoryStream(bytes))
                    if(File.Exists(path) && Hash(path)==Hash(ms)) continue;
                Backup(path);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                using(var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write)) output.Write(bytes,0,bytes.Length);
            }
        }
        public static void EnsureStopped()
        {
            if(Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Exe)).Length>0)
                throw new IOException(Setup.T("Close the running game before starting or updating the duel copy.","Закройте игру перед запуском или обновлением дуэли."));
        }
        public ProcessStartInfo LaunchInfo(string session)
        {
            EnsureStopped();
            string image=Path.Combine(Live,Exe);
            CheckPath(image);
            if(Hash(image)!=Redirected) throw new IOException(Setup.T("Duel copy not verified.","Проверка копии дуэли не пройдена."));
            string user=Path.Combine(Data,"Profile");
            CheckPath(user);
            Directory.CreateDirectory(user);
            var start=new ProcessStartInfo(image,"-nosteam -NoSplash -UserDir=\""+user+"\"");
            start.UseShellExecute=false;
            start.WorkingDirectory=Live;
            start.EnvironmentVariables["SteamAppId"]="4150720";
            start.EnvironmentVariables["SteamGameId"]="4150720";
            start.EnvironmentVariables["PGST_DUEL_SESSION"]=session;
            // Relative IPC also works under non-ASCII Windows user profile paths.
            start.EnvironmentVariables["PGST_DUEL_DIR"]=".";
            return start;
        }
        public void Remove()
        {
            EnsureStopped();
            CheckOwner(false);
            foreach(var item in Files())
            {
                string path=Path.Combine(Live,item.Key);
                CheckPath(path);
                using(var ms=new MemoryStream(Resource(item.Value)))
                    if(File.Exists(path)&&Hash(path)==Hash(ms)) File.Delete(path);
            }
            foreach(string line in Entries())
            {
                string name=line.Substring(65), path=Path.Combine(Game,name);
                CheckPath(path);
                if(File.Exists(path) && Hash(path)==(name==Bin+Exe?Redirected:line.Substring(0,64)))
                    File.Delete(path);
            }
        }
    }
}
