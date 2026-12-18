using System;
using System.IO;
using System.Diagnostics;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Potok {
internal sealed class LoginRequired : InvalidOperationException {
    internal LoginRequired(string message):base(message) {}
}

// Only a browser ID and an opt-in flag are saved. Paths are generated locally.
internal sealed class BrowserSession {
    public readonly string Id,Name;
    readonly string relative;
    public static readonly BrowserSession[] All={
        new BrowserSession("firefox","Mozilla Firefox",@"Mozilla Firefox\firefox.exe"),
        new BrowserSession("chrome","Google Chrome",@"Google\Chrome\Application\chrome.exe"),
        new BrowserSession("edge","Microsoft Edge",@"Microsoft\Edge\Application\msedge.exe"),
        new BrowserSession("brave","Brave",@"BraveSoftware\Brave-Browser\Application\brave.exe"),
        new BrowserSession("vivaldi","Vivaldi",@"Vivaldi\Application\vivaldi.exe"),
        new BrowserSession("chromium","Chromium",@"Chromium\Application\chrome.exe")
    };
    BrowserSession(string id,string name,string path) {Id=id;Name=name;relative=path;}
    internal static BrowserSession Find(string id) {return All.FirstOrDefault(b=>b.Id==id);}
#if TEST
    internal static string Home=Path.Combine(Path.GetTempPath(),"potok-test-"+Guid.NewGuid().ToString("N"));
#else
    internal static readonly string Home=Components.Home;
#endif
    internal string Root {get{return Path.Combine(Home,"YouTube-"+Id);}}
    internal string Profile {get{return Id=="firefox"?Root:Path.Combine(Root,"Default");}}
    string LockFile {get{return Path.Combine(Profile,Id=="firefox"?"parent.lock":@"Network\Cookies");}}
    bool Safe {
        get {
            foreach(var dir in new[]{Root,Profile,Path.Combine(Profile,"Network")})
                if(Directory.Exists(dir) && (File.GetAttributes(dir)&FileAttributes.ReparsePoint)!=0) return false;
            return true;
        }
    }
    internal bool Exists {
        get {
            try {
                if(!Safe) return false;
                if(Id=="firefox") return File.Exists(Path.Combine(Profile,"cookies.sqlite")) && File.Exists(Path.Combine(Profile,"prefs.js"));
                return File.Exists(Path.Combine(Root,"Local State")) &&
                    (File.Exists(Path.Combine(Profile,@"Network\Cookies")) || File.Exists(Path.Combine(Profile,"Cookies")));
            } catch {return false;}
        }
    }
    internal bool Busy {
        get {
            try {
                if (!Safe || !File.Exists(LockFile)) return false;
                var share=Id=="firefox"?FileShare.None:FileShare.ReadWrite|FileShare.Delete;
                using (File.Open(LockFile,FileMode.Open,FileAccess.Read,share)) return false;
            } catch (IOException) { return true; }
            catch (UnauthorizedAccessException) { return true; }
        }
    }
    internal string Exe() {
        foreach (var root in new[]{Environment.SpecialFolder.ProgramFiles,Environment.SpecialFolder.ProgramFilesX86,Environment.SpecialFolder.LocalApplicationData}) {
            string path=Path.Combine(Environment.GetFolderPath(root),relative);
            if(File.Exists(path)) return path;
        }
        if(Id=="chromium") return null;
        string exeName=Path.GetFileName(relative);
        foreach (string hive in new[]{"HKEY_LOCAL_MACHINE","HKEY_CURRENT_USER"}) {
            try {
                string exe=Registry.GetValue(hive+@"\SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\"+exeName,"",null) as string;
                if(exe==null) continue;
                exe=exe.Trim('"');
                if(Path.GetFileName(exe).Equals(exeName,StringComparison.OrdinalIgnoreCase) && File.Exists(exe)) return exe;
            } catch {}
        }
        return null;
    }
    internal ProcessStartInfo Command(string browser,string id) {
        string target="https://www.youtube.com/";
        if(id!=null && Request.Parse("https://youtu.be/"+id)==id) target+="watch?v="+id;
        string options=Id=="firefox" ? "-no-remote -profile \""+Root+"\" -new-window " :
            "--user-data-dir=\""+Root+"\" --profile-directory=Default --no-first-run --no-default-browser-check --new-window ";
        return new ProcessStartInfo(browser,options+target){UseShellExecute=false};
    }
    internal void Open(string id) {
        string browser=Exe();
        if (browser==null) throw new InvalidOperationException("Браузер не найден. Выберите установленный браузер.");
        if (!Safe) throw new IOException("Папка профиля не должна быть ссылкой.");
        if (Busy) throw new InvalidOperationException("Окно для «Потока» уже открыто.");
        Directory.CreateDirectory(Root);
        if (Id=="firefox" && !File.Exists(Path.Combine(Root,"prefs.js")) && !File.Exists(Path.Combine(Root,"user.js")))
            File.WriteAllText(Path.Combine(Root,"user.js"),"user_pref(\"browser.shell.checkDefaultBrowser\", false);\nuser_pref(\"browser.aboutwelcome.enabled\", false);\nuser_pref(\"signon.rememberSignons\", false);\n");
        using (var process=Process.Start(Command(browser,id))) {}
    }
    internal static void Configure(List<string> args,BrowserSession session) {
        if (session==null) { args.Add("--no-cookies-from-browser"); return; }
        if (!session.Exists) throw new LoginRequired("Профиль недоступен. Снова войдите в YouTube.");
        if (session.Busy) throw new LoginRequired("Закройте окно "+session.Name+" для «Потока» и повторите.");
        args.Add("--cookies-from-browser");
        args.Add(session.Id+":"+session.Profile);
    }
    static string Prefs {get{return Path.Combine(Home,"browser.txt");}}
    internal static BrowserSession Load(out bool enabled) {
        enabled=false;
        try {
            var lines=File.ReadAllLines(Prefs);
            if (lines.Length!=2) return null;
            var browser=Find(lines[0]);
            enabled=browser!=null && lines[1]=="enabled" && browser.Exists;
            return browser;
        } catch {return null;}
    }
    internal void Save(bool enabled) {
        Directory.CreateDirectory(Home);
        File.WriteAllLines(Prefs,new[]{Id,enabled?"enabled":"guest"});
    }
}

internal sealed partial class App {
    BrowserSession activeSession,preferred;
    BrowserSession waiting;
    BrowserSession[] browsers;
    Item retryItem;
    readonly DispatcherTimer loginTimer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(850)};
    ComboBox BrowserBox {get{return Get<ComboBox>("BrowserList");}}
    BrowserSession Chosen {get{return browsers[BrowserBox.SelectedIndex];}}
    void SetupLogin() {
        bool enabled;
        preferred=BrowserSession.Load(out enabled);
        if(enabled && preferred.Exe()!=null) activeSession=preferred;
        UpdateAccount();
        Btn("Account").Click+=(s,e)=>ShowLogin(null);
        Btn("CloseLogin").Click+=(s,e)=>HideLogin();
        Btn("Guest").Click+=(s,e)=>{
            if(activeSession!=null) {
                foreach(var item in items.Where(i=>!i.Started && !i.Done)) item.Req.Session=null;
                activeSession=null;
                Log(Level.Info,"Профиль отключён");
                SaveAccount();
            }
            HideLogin();
        };
        window.PreviewKeyDown+=(s,e)=>{
            if (e.Key==Key.Escape && Get<Grid>("LoginPanel").Visibility==Visibility.Visible) {HideLogin();e.Handled=true;}
        };
        BrowserBox.SelectionChanged+=(s,e)=>{waiting=null;if(BrowserBox.SelectedIndex>=0) LoginState();};
        Btn("LaunchLogin").Click+=(s,e)=>{
            try {
                Chosen.Open(retryItem==null ? Request.Parse(url.Text) : retryItem.Req.Id);
                LoginState();
            } catch (Exception ex) {Info("Не удалось открыть браузер.\n"+ex.Message);}
        };
        Btn("UseLogin").Click+=(s,e)=>{
            if(waiting!=null) {waiting=null;LoginState();return;}
            if(Chosen.Busy) {waiting=Chosen;LoginState();return;}
            if(!Chosen.Exists) {
                try {Chosen.Open(retryItem==null?Request.Parse(url.Text):retryItem.Req.Id);}
                catch(Exception ex) {Info(ex.Message);}
                LoginState();return;
            }
            Connect();
        };
        loginTimer.Tick+=(s,e)=>PollLogin();
        window.Closed+=(s,e)=>loginTimer.Stop();
    }
    internal void PollLogin() {
        if(waiting!=null && waiting==Chosen && !waiting.Busy && waiting.Exists && waiting.Exe()!=null) Connect();
        else LoginState();
    }
    void Connect() {
        var retry=retryItem;
        preferred=Chosen;
        Log(Level.Success,"Выбран профиль · "+preferred.Name);
        activeSession=retry==null || Get<CheckBox>("KeepLogin").IsChecked==true?preferred:null;
        SaveAccount();
        HideLogin();
        if (retry!=null) retry.Retry(preferred);
    }
    void SaveAccount() {
        try {preferred.Save(activeSession!=null);}
        catch(Exception ex) {Info("Настройка изменена только до перезапуска. Не удалось сохранить выбор браузера.\n"+ex.Message);}
    }
    internal void ShowLogin(Item retry) {
        retryItem=retry;
        Modal(true);
        Get<Grid>("LoginPanel").Visibility=Visibility.Visible;
        var keep=Get<CheckBox>("KeepLogin");
        keep.Visibility=retry!=null?Visibility.Visible:Visibility.Collapsed;
        keep.IsChecked=activeSession!=null;
        browsers=BrowserSession.All.OrderByDescending(b=>b.Exe()!=null).ToArray();
        BrowserBox.ItemsSource=browsers.Select(b=>b.Name+(b.Exe()==null?"  ·  не найден":"")).ToArray();
        BrowserBox.SelectedIndex=Math.Max(0,Array.IndexOf(browsers,preferred));
        Btn("Guest").Content=activeSession!=null?"Отключить для следующих загрузок":"Закрыть без изменений";
        LoginState();
        loginTimer.Start();
        Btn("CloseLogin").Focus();
    }
    void LoginState() {
        if(BrowserBox.SelectedIndex<0) return;
        var b=Chosen;
        bool installed=b.Exe()!=null, exists=b.Exists, busy=b.Busy;
        bool active=items.Any(i=>!i.Done && i.Req.Session==b);
        Btn("LaunchLogin").Content=exists?"Открыть YouTube для входа или выхода":"Открыть YouTube";
        Btn("LaunchLogin").IsEnabled=installed && !busy && !active;
        Btn("UseLogin").IsEnabled=installed;
        Btn("UseLogin").Content=waiting!=null?"Отменить ожидание":
            !installed?"Выберите установленный браузер":
            busy?(retryItem==null?"Подключить после закрытия окна":"Повторить после закрытия окна"):
            !exists?"Начать вход в "+b.Name:
            retryItem!=null?"Повторить с профилем":activeSession==b?"Готово":"Подключить и запомнить";
        Btn("LaunchLogin").Visibility=exists || busy?Visibility.Visible:Visibility.Collapsed;
        Label("LoginStatus").Text=!installed?"Браузер не найден. Выберите другой из списка.":
            active?"Этот профиль используется в очереди. Для смены аккаунта дождитесь завершения загрузок.":
            waiting!=null?"Ждём закрытия окна "+b.Name+" для «Потока». Когда профиль освободится, подключим его автоматически.":
            busy?"Профиль занят. Завершите вход и закройте окно браузера для «Потока». Можно заранее нажать кнопку ниже.":
            exists && activeSession==b?"Профиль уже подключён. Вход в YouTube и доступ к ролику проверяются при загрузке.":
            exists?"Профиль найден. Если вы уже вошли, можно продолжить. Доступ к видео проверится при загрузке.":
            "Нажмите «Начать вход», войдите на сайте YouTube и закройте окно браузера для «Потока».";
    }
    void UpdateAccount() {
        Label("AccountTitle").Text=activeSession==null?"Войти":activeSession.Name.Replace("Mozilla ","").Replace("Microsoft ","").Replace("Google ","");
        Btn("Account").Background=Art.Ink(activeSession==null?"99FFFFFF":"C0ECF6FF");
        Btn("Account").ToolTip=activeSession==null?"Вход в YouTube":"Для новых загрузок включён профиль "+activeSession.Name+". Нажмите, чтобы изменить или отключить.";
    }
    internal void HideLogin() {
        loginTimer.Stop();retryItem=null;waiting=null;
        Get<Grid>("LoginPanel").Visibility=Visibility.Collapsed;
        Modal(false);
        UpdateAccount();
        url.Focus();
    }
}
}
