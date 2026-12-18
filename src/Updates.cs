using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Diagnostics;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Effects;
using System.Windows.Threading;
#if TEST
[assembly:AssemblyVersion("1.10.0.0")]
[assembly:AssemblyFileVersion("1.10.0.0")]
#else
[assembly:AssemblyVersion("1.3.0.0")]
[assembly:AssemblyFileVersion("1.3.0.0")]
#endif
namespace Potok {
internal sealed class UpdateState {
    public const string Current="1.3.0";
    public const string Official="JioSun/Potok";
    public bool Auto {get;set;}
    public bool AutoInstall {get;set;}
    public bool Motion {get;set;}
    public string Repo {get;set;}
    public string AppTag {get;set;}
    public string YtTag {get;set;}
    public string Installed {get;set;}
    public long Checked {get;set;}
    public string Error {get;set;}
    internal static readonly string FileName=Path.Combine(Components.Home,"updates.json");
    public UpdateState(){AutoInstall=Auto=Motion=true;Repo=Official;}
    internal static bool Valid(string s) {
        return s=="" || (s!=null && Regex.IsMatch(s,@"\A[a-zA-Z0-9][a-zA-Z0-9-]{0,38}/[a-zA-Z0-9_][a-zA-Z0-9_.-]{0,99}\z"));
    }
    internal static Version Number(string s) {
        Version v;
        if(s==null || !Regex.IsMatch(s,@"\Av?[0-9]{1,6}(\.[0-9]{1,6}){1,3}\z") || !Version.TryParse(s.TrimStart('v'),out v)) return null;
        return new Version(v.Major,v.Minor,Math.Max(0,v.Build),Math.Max(0,v.Revision));
    }
    internal static bool Newer(string latest,string current) {
        Version a=Number(latest),b=Number(current);
        return a!=null && b!=null && a>b;
    }
    internal bool Due(DateTime now) {
        long interval=String.IsNullOrEmpty(Error)?TimeSpan.TicksPerDay:TimeSpan.TicksPerHour;
        return Auto && (Checked<=0 || Checked>now.Ticks || now.Ticks-Checked>=interval);
    }
    internal void Migrate() {
        if (String.IsNullOrEmpty(Repo)) {
            Repo=Official;AppTag=null;Checked=0;Error=null;
        }
    }
    internal bool CanInstall {get{return Auto && AutoInstall && OfficialSource && Newer(AppTag,Current);}}
    internal bool OfficialSource {get{return String.Equals(Repo,Official,StringComparison.OrdinalIgnoreCase);}}
    internal static UpdateState Load() {
#if !TEST
        try {
            var st=new JavaScriptSerializer().Deserialize<UpdateState>(File.ReadAllText(FileName));
            st.Migrate();
            if(Valid(st.Repo) && st.Checked>=0 && st.Checked<=DateTime.MaxValue.Ticks) return st;
        } catch {}
#endif
        return new UpdateState();
    }
    internal void Save() {
#if !TEST
        try {
            Directory.CreateDirectory(Components.Home);
            File.WriteAllText(FileName,new JavaScriptSerializer().Serialize(this));
        } catch(IOException){} catch(UnauthorizedAccessException){}
#endif
    }
    sealed class Release {
        public string tag_name {get;set;}
        public bool draft {get;set;}
        public bool prerelease {get;set;}
    }
    internal static async Task<string> Latest(HttpClient http,string repo) {
        if(!Valid(repo) || repo=="") throw new ArgumentException();
        using(var response=await http.GetAsync("https://api.github.com/repos/"+repo+"/releases/latest").ConfigureAwait(false)) {
            response.EnsureSuccessStatusCode();
            string json=await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            var release=new JavaScriptSerializer().Deserialize<Release>(json);
            if(release==null || release.draft || release.prerelease || Number(release.tag_name)==null) throw new InvalidDataException();
            return release.tag_name;
        }
    }
    internal static string LocalFolder() {
        var here=new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        if(here.Parent!=null && here.Parent.Name=="release") return here.Parent.FullName;
        if(here.Name=="src" && here.Parent!=null && Directory.Exists(Path.Combine(here.Parent.FullName,".git")))
            return Path.Combine(here.Parent.FullName,"release");
        return Path.Combine(here.FullName,"release");
    }
    internal static string LocalLatest(string dir) {
        string final=Current;
        if(Directory.Exists(dir)) foreach(string path in Directory.GetDirectories(dir)) {
            string tag=Path.GetFileName(path);
            if(Newer(tag,final) && File.Exists(Path.Combine(path,"Potok.exe"))) final=tag;
        }
        return final;
    }
    internal static string InstalledVersion(string exe) {
        if(exe==null) return null;
        using (var proc=Process.Start(new ProcessStartInfo(exe,"--ignore-config --no-plugin-dirs --version"){
            CreateNoWindow=true,UseShellExecute=false,RedirectStandardOutput=true,WorkingDirectory=Path.GetDirectoryName(exe)})) {
            if(!proc.WaitForExit(12000)){proc.Kill();return null;}
            string version=proc.StandardOutput.ReadToEnd().Trim();
            return Number(version)!=null ? version : null;
        }
    }
    internal bool AppChecked;
    internal async Task Check(string exe) {
        Error="";
        try {Installed=InstalledVersion(exe);} catch {Installed=null;}
        ServicePointManager.SecurityProtocol|=SecurityProtocolType.Tls12;
        using(var client=new HttpClient {Timeout=TimeSpan.FromSeconds(10),MaxResponseContentBufferSize=2000000}) {
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Potok-Windows/"+Current);
            try {AppTag=Repo==""?LocalLatest(LocalFolder()):await Latest(client,Repo).ConfigureAwait(false);AppChecked=true;}
            catch {Error="Не удалось проверить выпуски «Потока». ";}
            try {YtTag=await Latest(client,"yt-dlp/yt-dlp").ConfigureAwait(false);}
            catch {Error+="Нет ответа от GitHub для yt-dlp.";}
        }
        Checked=DateTime.UtcNow.Ticks;
    }
}
internal sealed partial class App {
    readonly UpdateState updates=UpdateState.Load();
    bool checking,upgrading,motionEnabled=true;
    string applied,upgradeNote;
    readonly CancellationTokenSource lifetime=new CancellationTokenSource();
    CancellationTokenSource installing;
    Item updateRetry;
    bool HasYtUpdate {get{return tools.Ready && UpdateState.Newer(updates.YtTag,updates.Installed);}}
    readonly DispatcherTimer updateTimer=new DispatcherTimer{Interval=TimeSpan.FromMinutes(15)};
    void Modal(bool open) {
        var root=Get<Grid>("Root");
        if(open) StopLight();
        root.IsEnabled=!open;
        root.Effect=open?new BlurEffect{Radius=10}:null;
    }
    void SetupUpdates() {
        motionEnabled=updates.Motion;
        var motion=Get<CheckBox>("MotionEnabled");
        var auto=Get<CheckBox>("Automatic");
        var repo=Get<TextBox>("Repository");
        var install=Get<CheckBox>("AutoInstall");
        install.IsChecked=updates.AutoInstall;
        install.Click+=(s,e)=>{updates.AutoInstall=install.IsChecked==true;updates.Save();if(updates.AutoInstall)CheckUpdates(true);};
        motion.IsChecked=motionEnabled;
        auto.IsChecked=updates.Auto;
        repo.Text=updates.Repo;
        motion.Click+=(s,e)=>{
            updates.Motion=motionEnabled=motion.IsChecked==true;
            StopLight(); ResetLight();point=target;PaintGlass(point);Slide(false);updates.Save();
        };
        auto.Click+=(s,e)=>{updates.Auto=auto.IsChecked==true;updates.Save();RenderUpdates();if(updates.Auto)CheckUpdates(true);};
        Btn("CheckNow").Click+=(s,e)=>CheckUpdates(true);
        Btn("ApplyRepo").Click+=(s,e)=>{
            string value=repo.Text.Trim().TrimEnd('/');
            if(value.StartsWith("https://github.com/",StringComparison.OrdinalIgnoreCase)) value=value.Substring(19);
            if(value=="") value=UpdateState.Official;
            if(!UpdateState.Valid(value)) {Info("Введите имя в формате владелец/проект или оставьте поле пустым.");return;}
            upgradeNote=null;updates.Repo=repo.Text=value;updates.AppTag=null;updates.Checked=0;updates.Save();CheckUpdates(true);
        };
        Btn("NewVersion").Click+=(s,e)=>Settings();
        Btn("DownloadApp").Click+=(s,e)=>DownloadApp();
        Btn("OpenRelease").Click+=(s,e)=>{
            try {
                string link="https://github.com/"+updates.Repo+"/releases/tag/"+updates.AppTag;
                Process.Start(new ProcessStartInfo(link){UseShellExecute=true});
            }catch(Exception ex){Info(ex.Message);}
        };
        Btn("DoneSettings").Click+=(s,e)=>CloseSettings();
        window.PreviewKeyDown+=(s,e)=>{if(e.Key==Key.Escape && Get<Grid>("Preferences").IsVisible){e.Handled=true;CloseSettings();}};
        Btn("Install").Click+=(s,e)=>InstallComponents();
        window.Loaded+=(s,e)=>{updateTimer.Start();CheckUpdates(false);};
        updateTimer.Tick+=(s,e)=>CheckUpdates(false);
        window.Closed+=(s,e)=>{lifetime.Cancel();updateTimer.Stop();};
        RenderUpdates();
    }
    void RenderUpdates() {
        var u=updates;
        bool appUpdate=UpdateState.Newer(u.AppTag,UpdateState.Current);
        bool ytUpdate=UpdateState.Newer(u.YtTag,u.Installed);
        bool busy=checking || upgrading || installing!=null;
        Get<CheckBox>("AutoInstall").IsEnabled=!busy && u.Auto && u.OfficialSource;
        Get<CheckBox>("Automatic").IsEnabled=!busy;
        Label("UpgradeNote").Text=upgradeNote??"";
        Label("UpgradeNote").Visibility=upgradeNote==null?Visibility.Collapsed:Visibility.Visible;
        Label("AppVersion").Text="Поток  "+UpdateState.Current;
        Label("AppUpdates").Text=appUpdate?"Доступна версия "+u.AppTag:
            "Поток · GitHub / "+u.Repo+(u.AppTag==null?"":" · "+u.AppTag);
        Label("YtUpdates").Text=tools.Yt==null?"yt-dlp не найден":u.Installed==null?"yt-dlp · версия ещё не определена":
            "yt-dlp  "+u.Installed+(ytUpdate?"   →   "+u.YtTag+"  ·  есть обновление":"");
        Label("LastCheck").Text=checking?"Проверяем версии…":(u.Checked==0?"Проверка ещё не выполнялась":
            "Последняя проверка  "+new DateTime(u.Checked,DateTimeKind.Utc).ToLocalTime().ToString("dd.MM.yyyy  HH:mm"))+
            (String.IsNullOrEmpty(u.Error)?"":"\n"+u.Error);
        Get<FrameworkElement>("Badge").Visibility=appUpdate || ytUpdate?Visibility.Visible:Visibility.Collapsed;
        Btn("Tools").ToolTip=appUpdate || ytUpdate?"Доступны обновления":"Настройки и обновления";
        Btn("NewVersion").Visibility=appUpdate?Visibility.Visible:Visibility.Collapsed;
        Btn("NewVersion").Content=applied==u.AppTag && u.AppTag!=null?"Обновлено":"Версия "+u.AppTag;
        Btn("DownloadApp").Visibility=appUpdate && u.OfficialSource && u.AppTag!=applied?Visibility.Visible:Visibility.Collapsed;
        Btn("DownloadApp").IsEnabled=!busy;
        Btn("DownloadApp").Content="Скачать «Поток» "+u.AppTag;
        Btn("OpenRelease").Visibility=appUpdate?Visibility.Visible:Visibility.Collapsed;
        Btn("ApplyRepo").IsEnabled=Btn("CheckNow").IsEnabled=!busy;
        Btn("Install").IsEnabled=installing!=null || !busy;
        Btn("Install").Content=installing!=null?"Отменить установку":updateRetry!=null?"Обновить yt-dlp и повторить":tools.Ready?"Обновить yt-dlp":"Установить недостающие компоненты";
        foreach(var i in items) i.UpdateAction();
        Label("Installed").Text="yt-dlp   "+(tools.Yt??"—")+"\nFFmpeg   "+(tools.Ffmpeg??"—")+"\nJavaScript   "+(tools.Js??"—");
    }
    async void CheckUpdates(bool force) {
        if(checking || upgrading || installing!=null || (!force && !updates.Due(DateTime.UtcNow))) return;
        checking=true;RenderUpdates();Log(Level.Info,"Проверка обновлений");
        try {
            string exe=tools.Yt;
            var result=new UpdateState{Repo=updates.Repo,AppTag=updates.AppTag,YtTag=updates.YtTag};
            await Task.Run(()=>result.Check(exe));
            updates.AppTag=result.AppTag;updates.YtTag=result.YtTag;updates.Installed=result.Installed;
            updates.Checked=result.Checked;updates.Error=result.Error;updates.Save();
            if(!String.IsNullOrEmpty(result.Error))Log(Level.Error,result.Error,"CHECK_UPDATES");
            else Log(Level.Success,"Проверка обновлений завершена");
            if(updates.CanInstall && result.AppChecked && !lifetime.IsCancellationRequested && applied!=updates.AppTag)
                await ApplyVersion(updates.AppTag);
        } catch {updates.Error="Не удалось выполнить проверку.";}
        finally {checking=false;RenderUpdates();}
    }
    async Task ApplyVersion(string tag) {
        upgrading=true;
        upgradeNote="Получаем «Поток» "+tag+"…";RenderUpdates();
        Log(Level.Info,upgradeNote);
        try {
            string target=Assembly.GetExecutingAssembly().Location;
            if(UpdateState.Number(FileVersionInfo.GetVersionInfo(target).FileVersion)!=UpdateState.Number(UpdateState.Current))
                throw new IOException();
            using(var client=new HttpClient {Timeout=TimeSpan.FromMinutes(2)}) {
                client.DefaultRequestHeaders.UserAgent.ParseAdd("Potok-Windows/"+UpdateState.Current);
                await Components.Fetch(client,UpdateState.Official,"Potok.exe",new[]{Path.GetFileName(target)},
                    new Progress<string>(t=>{if(upgrading) Label("UpgradeNote").Text=t;}),lifetime.Token,
                    Path.GetDirectoryName(target),tag,true);
            }
            applied=tag;
            upgradeNote="Установлена версия "+tag+". Она запустится при следующем открытии «Потока».";
            Log(Level.Success,upgradeNote);
        } catch(OperationCanceledException) {
            upgradeNote="Обновление прервано. Проверьте обновления ещё раз.";
            Log(Level.Warning,upgradeNote);
        } catch(Exception ex) {
            upgradeNote="Автоустановка не удалась. Скачайте новую версию в отдельный файл.";
            Log(Level.Error,upgradeNote,ex is InvalidDataException?"UPDATE_VERIFY":ex is UnauthorizedAccessException?"UPDATE_ACCESS":"UPDATE_INSTALL");
        } finally {upgrading=false;RenderUpdates();}
    }
    void Settings(Item retry=null) {
        updateRetry=retry;
        tools=Components.Detect();
        Modal(true);Get<Grid>("Preferences").Visibility=Visibility.Visible;
        Get<TextBox>("Repository").Text=updates.Repo;
        Label("InstallNote").Text=(tools.Ready?"":"Не хватает компонентов: "+tools.Missing+". ")+
            "Установка с GitHub с проверкой SHA-256. Системные программы не изменятся.";
        RenderUpdates();Btn("DoneSettings").Focus();
    }
    void CloseSettings() {
        if(installing!=null){installing.Cancel();return;}
        updateRetry=null;
        Get<Grid>("Preferences").Visibility=Visibility.Collapsed;Modal(false);url.Focus();
    }
    async void DownloadApp() {
        string tag=updates.AppTag;
        if(checking || upgrading || installing!=null || running || !updates.OfficialSource || !UpdateState.Newer(tag,UpdateState.Current)) return;
        var dialog=new Microsoft.Win32.SaveFileDialog {
            Title="Сохранить новую версию «Потока»",FileName="Potok-"+tag+".exe",
            Filter="Приложение Windows (*.exe)|*.exe",DefaultExt=".exe",OverwritePrompt=true
        };
        if(dialog.ShowDialog(window)!=true) return;
        string target=dialog.FileName;
        if(!target.EndsWith(".exe",StringComparison.OrdinalIgnoreCase) ||
           String.Equals(target,Assembly.GetExecutingAssembly().Location,StringComparison.OrdinalIgnoreCase)) {
            Info("Выберите отдельный EXE-файл для новой версии.");return;
        }
        var cts=installing=new CancellationTokenSource();
        RenderUpdates();
        var note=Label("InstallNote");
        var progress=new Progress<string>(text=>{if(installing==cts)note.Text=text;});
        try {
            ServicePointManager.SecurityProtocol|=SecurityProtocolType.Tls12;
            using(var client=new HttpClient {Timeout=TimeSpan.FromMinutes(2)}) {
                client.DefaultRequestHeaders.UserAgent.ParseAdd("Potok-Windows/"+UpdateState.Current);
                await Components.Fetch(client,UpdateState.Official,"Potok.exe",new[]{Path.GetFileName(target)},progress,
                    cts.Token,Path.GetDirectoryName(target),tag);
            }
            Log(Level.Success,"Обновление «Потока» скачано");
            note.Text="SHA-256 проверена. Закройте текущую версию и запустите скачанный файл. Настройки сохранятся.\n"+target;
        } catch(Exception ex) {
            if(!cts.IsCancellationRequested) Log(Level.Error,"Не удалось скачать выпуск","UPDATE_DOWNLOAD");
            note.Text=cts.IsCancellationRequested?"Загрузка отменена.":"Не удалось получить обновление. "+ex.GetBaseException().Message;
        } finally {installing=null;cts.Dispose();RenderUpdates();}
    }
    async void InstallComponents() {
        if(installing!=null){installing.Cancel();return;}
        if(checking || upgrading || running) return;
        var cts=installing=new CancellationTokenSource();
        RenderUpdates();
        var note=Label("InstallNote");
        var progress=new Progress<string>(text=>{if(installing==cts)note.Text=text;});
        bool success=false;
        try {
            await Task.Run(()=>tools.Install(progress,cts.Token));
            tools=Components.Detect();
            note.Text="Установка завершена.";
            updates.Installed=await Task.Run(()=>UpdateState.InstalledVersion(tools.Yt));updates.Save();
            success=tools.Ready && updates.Installed!=null && !cts.IsCancellationRequested;
            if(!success) note.Text="Не удалось подтвердить версию yt-dlp после установки.";
        } catch(Exception ex){note.Text=cts.IsCancellationRequested?"Установка отменена.":"Не удалось установить компоненты. "+ex.GetBaseException().Message;}
        finally {installing=null;cts.Dispose();tools=Components.Detect();RenderUpdates();}
        if(success)Log(Level.Success,"Компоненты обновлены");
        else if(note.Text.Contains("отменена"))Log(Level.Warning,"Установка отменена");
        else Log(Level.Error,"Ошибка установки компонентов","COMPONENTS");
        if(success && updateRetry!=null) {
            var retry=updateRetry;
            CloseSettings();
            retry.Retry(retry.Req.Session);
        }
    }
}
}
