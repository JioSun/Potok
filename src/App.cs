using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Reflection;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Potok {
internal sealed partial class App {
    internal readonly Window window;
    T Get<T>(string name) where T:class { return (T)window.FindName(name); }
    TextBlock Label(string name) { return Get<TextBlock>(name); }
    Button Btn(string name) { return Get<Button>(name); }
    readonly TextBox url;
    readonly ComboBox quality;
    readonly ListBox rows;
    readonly string config=Path.Combine(Components.Home,"settings.txt");
    readonly List<Item> items=new List<Item>();
    readonly string[] heights={"0","2160","1440","1080","720","480","360"};
    readonly string[] rates={"320","256","192","128"};
    int videoChoice=3, audioChoice=2;
    bool audio, running, closing;
    string folder;
    Components tools;
    [STAThread] public static void Main() {
        try {
            var application=new Application();
            var app=new App();
            application.Run(app.window);
        } catch(Exception e) { MessageBox.Show(e.GetBaseException().Message,"Поток",MessageBoxButton.OK,MessageBoxImage.Error); }
    }

    internal App() {
        using (var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Main.xaml"))
            window=(Window)XamlReader.Load(stream);
        window.Height=Math.Min(window.Height,SystemParameters.WorkArea.Height);
        InitGlass();
        tools=Components.Detect();
        url=Get<TextBox>("Url"); quality=Get<ComboBox>("Quality"); rows=Get<ListBox>("Rows");
        folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Downloads");
        try {
            var downloads=Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders","{374DE290-123F-4565-9164-39C4925E467B}",null) as string;
            if (!String.IsNullOrEmpty(downloads)) folder=Environment.ExpandEnvironmentVariables(downloads);
            #if !TEST
            if (File.Exists(config)) {
                string[] info=File.ReadAllLines(config);
                if (info.Length>=3) {
                    if (Directory.Exists(info[0])) folder=info[0];
                    videoChoice=Math.Max(0,Array.IndexOf(heights,info[1]));
                    audioChoice=Math.Max(0,Array.IndexOf(rates,info[2]));
                    audio=info.Length>=4 && info[3]=="mp3";
                }
            }
#endif
        } catch {}
        Get<RadioButton>(audio?"Audio":"Video").IsChecked=true;
        Get<RadioButton>("Audio").Checked+=(s,e)=>Switch(true);
        Get<RadioButton>("Video").Checked+=(s,e)=>Switch(false);
        Switch(audio);
        quality.SelectionChanged+=(s,e)=>{
            if (quality.SelectedIndex<0) return;
            if (audio) audioChoice=quality.SelectedIndex; else videoChoice=quality.SelectedIndex;
        };
        ShowPath();
        Btn("OpenFolder").Click+=(s,e)=>{
            if(!Directory.Exists(folder)) {Info("Папка недоступна. Выберите другую папку для загрузок.");return;}
            try {Process.Start(new ProcessStartInfo(folder){UseShellExecute=true,Verb="open"});}
            catch(Exception ex) {Info("Не удалось открыть папку.\n"+ex.Message);}
        };
        Btn("Browse").Click+=(s,e)=>{
            try {
                string path=FolderPicker.Choose(new WindowInteropHelper(window).Handle,folder);
                if (path!=null) { folder=path; ShowPath(); Save(); }
            } catch (Exception ex) { Info(ex.Message); }
        };
        Btn("Paste").Click+=(s,e)=>{
            try {
                string clip=Clipboard.GetText().Trim();
                if (clip.Length==0) { Warn("В буфере обмена нет текста. Скопируйте ссылку с YouTube."); return; }
                url.Text=clip; url.Focus(); url.CaretIndex=url.Text.Length;
                if (SourceLink.Read(clip)==null) Warn("Скопируйте ссылку на видео или плейлист YouTube.");
            } catch { Warn("Не удалось прочитать буфер обмена. Вставьте ссылку через Ctrl+V."); }
        };
        Btn("Reset").Click+=(s,e)=>{url.Clear();url.Focus();};
        url.TextChanged+=(s,e)=>{
            Label("Hint").Visibility=url.Text.Length==0?Visibility.Visible:Visibility.Collapsed;
            Btn("Reset").Visibility=url.Text.Length>0?Visibility.Visible:Visibility.Collapsed;
            Warn(null);
        };
        url.GotKeyboardFocus+=(s,e)=>StyleEntry();
        url.LostKeyboardFocus+=(s,e)=>StyleEntry();
        url.KeyDown+=(s,e)=>{if (e.Key==Key.Enter) { e.Handled=true; Add(); }};
        Btn("Download").Click+=(s,e)=>Add();
        Btn("Tools").Click+=(s,e)=>Settings();
        SetupLogin();
        SetupLogs();
        SetupUpdates();
        SetupBatch();
        Btn("Clear").Click+=(s,e)=>{
            foreach (var item in items.Where(i=>i.Done).ToList()) {rows.Items.Remove(item.Card);items.Remove(item);}
            Refresh();
        };
        window.Loaded+=(s,e)=>url.Focus();
        window.Closing+=(s,e)=>{
            if (inserting) {e.Cancel=true;return;}
            if(importing!=null){importing.Cancel();e.Cancel=true;return;}
            if (installing!=null) { installing.Cancel();e.Cancel=true;return; }
            if(running) {
                e.Cancel=true;
                if(closing || MessageBox.Show(window,"Отменить все загрузки и закрыть приложение?","Поток",MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes) return;
                closing=true;window.IsEnabled=false;
                foreach(var i in items.Where(i=>!i.Done)) i.Stop.Cancel();
            }
            Save();
        };
    }

    void StyleEntry() {
        Get<Border>("Entry").BorderBrush=Art.Ink(Label("Warning").IsVisible?"BA493A":url.IsKeyboardFocused?"428FF7":"EFFFFFFF");
    }
    void Warn(string message) {
        Label("Warning").Text=message??"";
        Label("Warning").Visibility=message==null?Visibility.Collapsed:Visibility.Visible;
        StyleEntry();
    }
    void ShowPath() {
        string name=Path.GetFileName(folder.TrimEnd('\\','/'));
        Label("Folder").Text=String.IsNullOrEmpty(name)?folder:name;
        Btn("OpenFolder").ToolTip="Открыть папку\n"+folder;
    }
    void Save() {
#if !TEST
        try {
            Directory.CreateDirectory(Components.Home);
            File.WriteAllLines(config,new[]{folder,heights[videoChoice],rates[audioChoice],audio?"mp3":"mp4"});
        } catch {}
#endif
    }
    void Switch(bool isAudio) {
        audio=isAudio;
        Slide(true);
        quality.ItemsSource=audio?rates.Select(q=>q+" кбит/с").ToArray():new[]{"Максимальное","До 2160p  ·  4K","До 1440p  ·  QHD","До 1080p  ·  Full HD","До 720p  ·  HD","До 480p","До 360p"};
        quality.SelectedIndex=audio?audioChoice:videoChoice;
        UpdateAction();
    }
    void Info(string text) { MessageBox.Show(window,text,"Поток",MessageBoxButton.OK,MessageBoxImage.Information); }

    internal void Enqueue(Request r) {
        Register(r);
        Pump();
    }
    internal Item Register(Request r,bool refresh=true) {
        var item=new Item(this,r);
        items.Add(item); rows.Items.Add(item.Card);
        if(refresh) Refresh();
        return item;
    }
    void Refresh() {
        Label("Count").Text=items.Count.ToString();
        Get<StackPanel>("Empty").Visibility=items.Count==0?Visibility.Visible:Visibility.Collapsed;
        Btn("Clear").Visibility=items.Any(i=>i.Done)?Visibility.Visible:Visibility.Collapsed;
        Btn("Tools").IsEnabled=!running;
        if(Get<Grid>("UpdatePanel").Visibility==Visibility.Visible) RenderQuickUpdate();
        Btn("StopAll").Visibility=items.Count(i=>!i.Done)>1?Visibility.Visible:Visibility.Collapsed;
    }
    internal class Item {
        public readonly Request Req;
        public readonly int Number;
        public readonly CancellationTokenSource Stop=new CancellationTokenSource();
        public bool Done, Started;
        public readonly Border Card;
        readonly TextBlock title,status,icon;
        readonly Border badge;
        readonly Button action;
        readonly ProgressBar bar;
        readonly App app;
        string file,error;
        bool needsLogin;
        public Item(App owner,Request request) {
            app=owner; Req=request;Number=++app.sequence;
            var grid=new DockPanel();
            Card=new Border{Background=Art.Ink("C4FFFFFF"),BorderBrush=Art.Ink("95FFFFFF"),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(19),Padding=new Thickness(16,12,16,12),Child=grid,Margin=new Thickness(0,0,0,8)};
            icon=new TextBlock{Text=Req.Audio?"\uE8D6":"\uE714",Foreground=Art.Ink("0667E6"),FontFamily=new FontFamily("Segoe MDL2 Assets"),FontSize=18,VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center};
            badge=new Border{Width=42,Height=42,Margin=new Thickness(0,0,14,0),CornerRadius=new CornerRadius(11),Background=Art.Ink(Req.Audio?"EFE6FF":"E1EEFF"),Child=icon};
            if(Req.Audio)icon.Foreground=Art.Ink("7843C8");
            grid.Children.Add(badge);
            action=new Button{Content="Отменить",VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(14,0,0,0)};
            action.Click+=(s,e)=>Act();
            DockPanel.SetDock(action,Dock.Right);grid.Children.Add(action);
            var center=new StackPanel{VerticalAlignment=VerticalAlignment.Center};grid.Children.Add(center);
            title=new TextBlock{Text=Req.Prefix+(String.IsNullOrEmpty(Req.Title)?"YouTube · "+Req.Id:Req.Title),TextTrimming=TextTrimming.CharacterEllipsis,FontWeight=FontWeights.SemiBold};
            status=new TextBlock{FontSize=12,Margin=new Thickness(0,3,0,0),Text=Req.Label+"    ·    В очереди",TextTrimming=TextTrimming.CharacterEllipsis,Foreground=Art.Ink("384D71")};
            bar=new ProgressBar{Minimum=0,Maximum=100,Height=4,Foreground=Art.Ink("1178F9"),Background=Art.Ink("293D609D"),BorderThickness=new Thickness(0),Margin=new Thickness(0,8,0,1)};
            center.Children.Add(title);center.Children.Add(status);center.Children.Add(bar);
        }
        public void Show(Update u) {
            if (u.Title!=null) {title.Text=Req.Prefix+u.Title;title.ToolTip=u.Title;}
            if (u.Text!=null) {
                status.Text=u.Percent>=0?u.Text:Req.Label+"   ·   "+u.Text;
                status.ToolTip=u.Percent>=0?Req.Label+"   ·   "+u.Text:status.Text;
            }
            bar.IsIndeterminate=u.Percent<0;
            if(u.Percent>=0) bar.Value=Math.Min(100,u.Percent);
        }
        public void Finish(string path,string problem,bool loginRequired=false) {
            string job="Загрузка №"+Number+" · "+Req.Label;
            if(path!=null)app.Log(Level.Success,job+" · сохранено");
            else if(problem==null)app.Log(Level.Warning,job+" · отменена");
            else app.Log(Level.Error,job+(loginRequired?" · проверьте вход":" · сбой"),LogEntry.Reason(problem,loginRequired));
            needsLogin=loginRequired;
            Done=true; file=path;error=problem;
            bar.IsIndeterminate=false;bar.Visibility=Visibility.Collapsed;
            action.IsEnabled=true;
            if(file!=null) {
                title.Text=Path.GetFileName(file);title.ToolTip=file;
                icon.Text="\uE73E";action.Content="В папке";
                status.Text=Req.Label+"    ·    Скачано";
                badge.Background=Art.Ink("D8F7EA");
                icon.Foreground=status.Foreground=Art.Ink("007354");status.ToolTip=file;
            } else {
                action.Content=needsLogin?"Войти и повторить":"Повторить";
                if(needsLogin) {action.Background=Art.Ink("0667E6"); action.Foreground=Brushes.White;}
                icon.Text=error!=null?"\uE7BA":"\uE711";
                status.Text=error!=null?error.Split('\n')[0]:"Отменено";
                badge.Background=Art.Ink(error!=null?"FFE7E6":"E9EDF5");
                if(error==null) icon.Foreground=Art.Ink("566680");
                if (error!=null) {
                    icon.Foreground=status.Foreground=Art.Ink("A52522");
                    status.Cursor=Cursors.Hand;
                    status.MouseLeftButtonUp+=(s,e)=>app.Info(error+"\n\nПрофиль: "+(Req.Session==null?"без входа":Req.Session.Name)+
                        "\nФормат: "+Req.Label+"\nyt-dlp: "+(app.updates.Installed??"версия неизвестна"));
                }
                status.ToolTip=error??Req.Label;
            }
            UpdateAction();
            Stop.Dispose();if(!app.cancelling)app.Refresh();
        }
        bool SuggestUpdate { get {return Done && error!=null && !needsLogin && app.HasYtUpdate &&
            (error.Contains("yt-dlp") || error.Contains("извлечь") || error.Contains("формат"));} }
        internal void UpdateAction() {
            if(!Done || file!=null || needsLogin)return;
            action.Content=SuggestUpdate?"Обновить и повторить":"Повторить";
        }
        void Act() {
            if (!Done) {
                Stop.Cancel();action.IsEnabled=false;status.Text="Отменяем…";
                if (!Started) Finish(null,null);
            } else if (file!=null) {
                if (!File.Exists(file)) {app.Info("Файл перемещён или удалён.");return;}
                try {Process.Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe"),"/select,\""+file+"\"");}
                catch(Exception e){app.Info(e.Message);}
            } else if (needsLogin) app.ShowLogin(this);
            else if(SuggestUpdate) {
                if(app.running){app.Info("Дождитесь окончания других загрузок, чтобы обновить yt-dlp.");return;}
                app.Settings(this);
            } else Retry(app.activeSession);
        }
        internal void Retry(BrowserSession session) {
            Req.Session=session;
            app.items.Remove(this); app.rows.Items.Remove(Card);
            app.Enqueue(Req);
        }
    }

}

internal static class FolderPicker {
    [ComImport,Guid("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7")] class FileOpenDialog {}
    [ComImport,Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItem {
        void BindToHandler();void GetParent();
        void GetDisplayName(uint sigdn,[MarshalAs(UnmanagedType.LPWStr)]out string path);
    }
    [ComImport,Guid("42f85136-db7e-439c-85f1-e4075d135fc8"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFileDialog {
        [PreserveSig] int Show(IntPtr owner);
        void SetFileTypes();void SetFileTypeIndex();void GetFileTypeIndex();void Advise();void Unadvise();
        void SetOptions(uint flags);void GetOptions(out uint flags);
        void SetDefaultFolder();void SetFolder(IShellItem item);void GetFolder();void GetCurrentSelection();
        void SetFileName();void GetFileName();
        void SetTitle([MarshalAs(UnmanagedType.LPWStr)]string title);
        void SetOkButtonLabel();void SetFileNameLabel();void GetResult(out IShellItem item);
    }
    [DllImport("shell32.dll",CharSet=CharSet.Unicode,PreserveSig=false)]
    static extern void SHCreateItemFromParsingName(string path,IntPtr ctx,ref Guid iid,out IShellItem item);
    public static string Choose(IntPtr hwnd,string current) {
        var dlg=(IFileDialog)new FileOpenDialog();
        IShellItem start=null,result=null;
        try {
            uint flags;dlg.GetOptions(out flags);dlg.SetOptions(flags|0x20|0x40|0x800);
            dlg.SetTitle("Куда сохранить файлы?");
            if (Directory.Exists(current)) {
                Guid iid=typeof(IShellItem).GUID;
                SHCreateItemFromParsingName(current,IntPtr.Zero,ref iid,out start);
                dlg.SetFolder(start);
            }
            if (dlg.Show(hwnd)!=0) return null;
            dlg.GetResult(out result);
            string path; result.GetDisplayName(0x80058000,out path);return path;
        } finally {
            if(start!=null) Marshal.ReleaseComObject(start);
            if(result!=null) Marshal.ReleaseComObject(result);
            Marshal.ReleaseComObject(dlg);
        }
    }
}
}
