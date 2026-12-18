using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PGST
{
    internal sealed class Setup : Form
    {
        readonly ComboBox language = new ComboBox { DropDownStyle=ComboBoxStyle.DropDownList };
        readonly Label sourceLabel = new Label(), destLabel = new Label(), note = new Label(), status = new Label();
        readonly TextBox source = new TextBox(), dest = new TextBox();
        readonly Button remove = new Button(), play = new Button(), apply = new Button();
        readonly CheckBox shortcut = new CheckBox { Checked=true };
        readonly ProgressBar progress = new ProgressBar();
        readonly string desktop;
        bool busy;
        internal static bool Russian = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName=="ru";
        internal static string T(string en,string ru) { return Russian ? ru : en; }

        internal Setup(string game,string root,string desktopPath)
        {
            desktop=desktopPath;
            Text="PGST Native 0.5.1";
            Font=new Font("Segoe UI",10);
            AutoScaleMode=AutoScaleMode.Dpi;
            BackColor=Color.White;
            StartPosition=FormStartPosition.CenterScreen;
            FormBorderStyle=FormBorderStyle.FixedDialog;
            MaximizeBox=false;
            ClientSize=new Size(582,404);
            var title=new Label { Text="PGST  /  Native Duel", Font=new Font(Font.FontFamily,16,FontStyle.Bold) };
            Place(title,24,18,360,38);
            Place(language,426,22,132,32);
            language.Items.AddRange(new object[]{"English","Русский"});
            Place(note,26,62,534,46);
            Folder(sourceLabel,source,game,113);
            Folder(destLabel,dest,root,181);
            Place(shortcut,26,249,525,26);
            Place(progress,26,288,530,5);
            Place(status,26,301,530,41);
            Place(remove,23,345,116,39);
            Place(apply,148,345,183,39);
            Place(play,340,345,218,39);
            play.FlatStyle=FlatStyle.Flat;
            play.BackColor=Color.FromArgb(152,18,62);
            play.ForeColor=Color.White;
            AcceptButton=play;
            language.SelectedIndexChanged+=delegate { Russian=language.SelectedIndex==1; RefreshText(); };
            dest.TextChanged+=delegate { RefreshText(); };
            language.SelectedIndex=Russian ? 1 : 0;
            remove.Click+=delegate { Run(true,false); };
            apply.Click+=delegate { Run(false,false); };
            play.Click+=delegate { Run(false,true); };
            FormClosing+=delegate(object sender,FormClosingEventArgs e) { if(busy) e.Cancel=true; };
        }
        void Place(Control control,int x,int y,int w,int h)
        {
            control.SetBounds(x,y,w,h);
            Controls.Add(control);
        }
        void Folder(Label label,TextBox field,string value,int y)
        {
            Place(label,26,y,530,23);
            Place(field,26,y+25,480,29);
            field.Text=value ?? "";
            var browse=new Button { Text="…" };
            Place(browse,513,y+23,45,31);
            browse.Click+=delegate {
                using(var f=new FolderBrowserDialog { SelectedPath=field.Text, Description=label.Text })
                    if(f.ShowDialog(this)==DialogResult.OK) field.Text=f.SelectedPath;
            };
        }
        void RefreshText()
        {
            bool present=false;
            try { present=File.Exists(Path.Combine(dest.Text,@"local\PGST-Native\Table",Install.Bin,Install.Exe)); }
            catch(ArgumentException) { /* May be incomplete while typing. */ }
            note.Text=T("A private duel for two Steam friends. Setup makes a separate copy of the game and needs about 2 GB of free space.",
                        "Дуэль для двоих через Steam. Установщик создаст отдельную копию игры. Понадобится около 2 ГБ свободного места.");
            sourceLabel.Text=T("Original game folder in Steam","Папка оригинальной игры в Steam");
            destLabel.Text=T("Install folder for the duel","Куда установить дуэль");
            shortcut.Text=T("Create a desktop shortcut","Создать ярлык на рабочем столе");
            remove.Text=T("Uninstall","Удалить");
            remove.Enabled=present;
            apply.Text=present ? T("Update / repair","Обновить") : T("Install","Установить");
            play.Text=present ? T("Play","Играть") : T("Install and play","Установить и играть");
            status.Text=T("F5 hosts a room. Copy a friend's code and press F6 to join.",
                          "F5 создаёт комнату. Для входа скопируйте код друга и нажмите F6.");
        }
        internal static string DefaultRoot(string here)
        {
            return File.Exists(Path.Combine(here,@"local\PGST-Native\duel.id")) ? here :
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"PGST Native");
        }
        internal static string Launcher(string root) { return Path.Combine(root,"PGST-Native.exe"); }
        internal static void Shortcut(string folder,string launcher,bool deleting)
        {
            if(String.IsNullOrEmpty(folder)) throw new IOException(T("Desktop unavailable. Uncheck the shortcut option.","Рабочий стол недоступен. Снимите флажок создания ярлыка."));
            string file=Path.Combine(folder,"PGST Native.lnk");
            if(deleting && !File.Exists(file)) return;
            dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell",true));
            dynamic link=shell.CreateShortcut(file);
            if(File.Exists(file) && (!String.Equals((string)link.TargetPath,launcher,StringComparison.OrdinalIgnoreCase) ||
                (string)link.Arguments!=""))
            {
                if(deleting) return;
                throw new IOException(T("A different shortcut already exists. Uncheck the shortcut option.",
                                        "Есть другой ярлык с таким именем. Снимите флажок создания ярлыка."));
            }
            if(deleting) { File.Delete(file); return; }
            link.TargetPath=launcher;
            link.WorkingDirectory=Path.GetDirectoryName(launcher);
            link.Save();
        }
        internal static Install Target(string original,string folder,bool deleting)
        {
            if(String.IsNullOrWhiteSpace(folder) || !Path.IsPathRooted(folder))
                throw new IOException(T("Choose an install folder.","Выберите папку установки."));
            string root=Path.GetFullPath(folder);
            if(String.IsNullOrWhiteSpace(original))
            {
                if(!deleting) throw new IOException(T("Choose the game folder in Steam.","Выберите папку игры в Steam."));
                original=Path.Combine(root,"uninstalled");
            }
            string steam=Path.GetFullPath(original).TrimEnd('\\')+"\\";
            if((root.TrimEnd('\\')+"\\").StartsWith(steam,StringComparison.OrdinalIgnoreCase))
                throw new IOException(T("Choose an install folder outside the original game.","Выберите папку установки вне папки игры."));
            return new Install(original,Path.Combine(root,"local","PGST-Native"));
        }
        internal Install Ready;
        async void Run(bool deleting,bool launch)
        {
            if(busy) return;
            try
            {
                string root=dest.Text.Trim().Trim('"');
                var target=Target(source.Text.Trim().Trim('"'),root,deleting);
                string exe=Launcher(Path.GetFullPath(root));
                if(deleting && MessageBox.Show(this,T("Remove the duel copy and shortcut? Saves and backups will stay.","Удалить копию дуэли и ярлык? Сохранения и резервные копии останутся.")+
                    "\n\n"+target.Data,Text,MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes) return;
                busy=true;
                Enabled=false;
                progress.Style=ProgressBarStyle.Marquee;
                status.Text=deleting ? T("Removing the duel…","Удаление дуэли…") :
                    T("Verifying files and preparing the duel…","Проверка файлов и подготовка дуэли…");
                await Task.Run(delegate {
                    if(deleting) target.RemoveSetup(exe,Application.ExecutablePath);
                    else target.PrepareSetup(exe,Application.ExecutablePath);
                });
                if((deleting && !String.IsNullOrEmpty(desktop)) || (!deleting && shortcut.Checked)) Shortcut(desktop,exe,deleting);
                RefreshText();
                status.Text=deleting ? T("Removed. Profiles and backups were kept.","Удалено. Профили и резервные копии сохранены.") :
                    T("Ready. Start PGST-Native.exe to play.","Готово. Для запуска откройте PGST-Native.exe.");
                if(launch) { Ready=target; busy=false; Close(); }
            }
            catch(Exception e)
            {
                RefreshText();
                MessageBox.Show(this,e.Message,Text,MessageBoxButtons.OK,MessageBoxIcon.Error);
            }
            finally
            {
                busy=false;
                if(!IsDisposed) { Enabled=true; progress.Style=ProgressBarStyle.Blocks; }
            }
        }
    }
}
