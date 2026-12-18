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
[assembly:AssemblyVersion("1.3.2.0")]
[assembly:AssemblyFileVersion("1.3.2.0")]
#endif
namespace Potok {
internal sealed class UpdateState {
    public const string Current="1.3.2";
    public const string Official="JioSun/Potok";
    public bool Auto {get;set;}
    public bool AutoInstall {get;set;}
    public bool Motion {get;set;}
    public string Repo {get;set;}
    public string AppNotes {get;set;}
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
        public string body {get;set;}
        public string tag_name {get;set;}
        public bool draft {get;set;}
        public bool prerelease {get;set;}
    }
    internal static string Notes(string body) {
        if(String.IsNullOrWhiteSpace(body))return "";
        var text=new System.Text.StringBuilder();
        foreach(string raw in body.Split('\n')) {
            string line=raw.Trim();
            if(line.StartsWith("#") && line.Contains("Как обновиться"))break;
            if(line.Length==0 || line.StartsWith("#") || line.StartsWith("Windows 10/11 x64."))continue;
            if(line.StartsWith("- ") || line.StartsWith("* "))line="• "+line.Substring(2);
            if(text.Length+line.Length>1400)break;
            text.AppendLine(line);
        }
        return text.ToString().Trim();
    }
    internal static async Task<string> Latest(HttpClient http,string repo,Action<string> notes=null) {
        if(!Valid(repo) || repo=="") throw new ArgumentException();
        using(var response=await http.GetAsync("https://api.github.com/repos/"+repo+"/releases/latest").ConfigureAwait(false)) {
            response.EnsureSuccessStatusCode();
            string json=await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            var release=new JavaScriptSerializer().Deserialize<Release>(json);
            if(release==null || release.draft || release.prerelease || Number(release.tag_name)==null) throw new InvalidDataException();
            if(notes!=null)notes(Notes(release.body));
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
            try {AppTag=Repo==""?LocalLatest(LocalFolder()):await Latest(client,Repo,n=>AppNotes=n).ConfigureAwait(false);AppChecked=true;}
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
    string applied,upgradeNote,verifiedDigest;
    bool offerSave;
    int appPercent=-1;
    bool AppAvailable {get{return UpdateState.Newer(updates.AppTag,UpdateState.Current);}}
    bool UpdateBusy {get{return checking || upgrading || installing!=null;}}
    bool QueueBusy {get{return running || importing!=null || inserting || closing || items.Exists(i=>!i.Done);}}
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
            upgradeNote=null;updates.AppNotes=null;offerSave=false;updates.Repo=repo.Text=value;updates.AppTag=null;updates.Checked=0;updates.Save();CheckUpdates(true);
        };
        Btn("NewVersion").Click+=(s,e)=>{
            Modal(true);Get<Grid>("UpdatePanel").Visibility=Visibility.Visible;
            RenderQuickUpdate();Btn("CloseUpdate").Focus();
            if(applied==null && !AppAvailable && !UpdateBusy)CheckUpdates(true);
        };
        Btn("CloseUpdate").Click+=(s,e)=>CloseQuickUpdate();
        Btn("UpdateAction").Click+=(s,e)=>HandleUpdate();
        Btn("DownloadApp").Click+=(s,e)=>HandleUpdate();
        Btn("SaveUpdate").Click+=(s,e)=>DownloadApp();
        window.PreviewKeyDown+=(s,e)=>{
            if(e.Key==Key.Escape && Get<Grid>("UpdatePanel").IsVisible){e.Handled=true;CloseQuickUpdate();}
        };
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
    void CloseQuickUpdate() {
        if(installing!=null){installing.Cancel();return;}
        Get<Grid>("UpdatePanel").Visibility=Visibility.Collapsed;
        Modal(false);url.Focus();
    }
    void RenderQuickUpdate() {
        bool ready=applied!=null;
        bool available=AppAvailable && updates.OfficialSource;
        bool blocked=ready && QueueBusy;
        bool checkingApp=checking && !upgrading;
        var chip=Btn("NewVersion");
        string icon=ready?"\uE73E":upgrading || checkingApp?"\uE895":available?"\uE896":"\uE72C";
        Label("VersionIcon").Text=Label("UpdateIcon").Text=icon;
        Label("VersionLabel").Text=ready?"Перезапуск":upgrading?(appPercent<0?"Установка…":appPercent+"%"):
            checkingApp?"Проверяем…":available?"Обновить":"Проверить · "+UpdateState.Current;
        chip.Background=ready?Art.Ink("087957"):available?Art.Ink("0967DD"):Art.Ink("A6FFFFFF");
        chip.Foreground=ready || available?System.Windows.Media.Brushes.White:Art.Ink("154487");
        chip.ToolTip="Поток "+UpdateState.Current+" · "+(ready?"Перезапустить для обновления":available?"Доступна версия "+updates.AppTag:"Проверить обновления");
        Label("CurrentBuild").Text="Поток  "+UpdateState.Current;
        bool failed=!updates.AppChecked && !String.IsNullOrEmpty(updates.Error);
        Label("UpdateTitle").Text=ready?"Установлена версия "+applied:upgrading?"Устанавливаем "+updates.AppTag:
            checkingApp?"Проверяем обновления…":AppAvailable?"Доступна версия "+updates.AppTag:
            failed?"Не удалось проверить версию":updates.AppTag==null?"Проверка обновлений":"У вас последняя версия";
        Label("UpdateDetail").Text=blocked?"Перезапуск станет доступен после завершения загрузок.":
            ready?"Перезапустите «Поток», чтобы применить обновление. Настройки сохранятся.":
            upgrading?upgradeNote:checkingApp?"Можно закрыть это окно. Проверка продолжится.":
            !updates.OfficialSource?"Для установки в приложении выберите источник JioSun/Potok в настройках.":
            upgradeNote??(available?"Установка в текущую папку. Файлы и настройки сохранятся.":
            failed?"Проверьте соединение и повторите попытку.":Label("LastCheck").Text);
        var bar=Get<ProgressBar>("UpdateProgress");
        bar.Visibility=upgrading || checkingApp?Visibility.Visible:Visibility.Collapsed;
        bar.IsIndeterminate=checkingApp || (upgrading && appPercent<0);
        bar.Value=Math.Max(0,appPercent);
        Label("UpdateNotes").Text=updates.AppNotes??"";
        Get<ScrollViewer>("NotesBox").Visibility=!checkingApp && updates.OfficialSource &&
            !String.IsNullOrWhiteSpace(updates.AppNotes)?Visibility.Visible:Visibility.Collapsed;
        Label("UpdateComponent").Text=Label("YtUpdates").Text;
        var action=Btn("UpdateAction");
        action.Content=ready?"Перезапустить «Поток»":upgrading?"Устанавливаем…":checkingApp?"Проверяем…":
            available?"Обновить до "+updates.AppTag:"Проверить ещё раз";
        action.IsEnabled=!UpdateBusy && !blocked;
        Btn("SaveUpdate").Visibility=offerSave && available && !ready && !UpdateBusy?Visibility.Visible:Visibility.Collapsed;
    }
    async void HandleUpdate() {
        if(UpdateBusy)return;
        if(applied!=null) {RestartUpdated();return;}
        if(updates.OfficialSource && AppAvailable)await ApplyVersion(updates.AppTag);
        else CheckUpdates(true);
    }
    internal static bool VerifiedFile(Stream file,string digest) {
        using(var sha=System.Security.Cryptography.SHA256.Create())
            return String.Equals("sha256:"+BitConverter.ToString(sha.ComputeHash(file)).Replace("-",""),digest,StringComparison.OrdinalIgnoreCase);
    }
    void RestartUpdated() {
        if(applied==null || UpdateBusy || QueueBusy || !updates.OfficialSource)return;
        string path=Assembly.GetExecutingAssembly().Location;
        try {
            Save();
            using(var file=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read)) {
                if(!VerifiedFile(file,verifiedDigest))throw new InvalidDataException("Файл изменился после установки. Перезапуск отменён.");
                using(var child=Process.Start(new ProcessStartInfo(path){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(path)})) {
                    if(child==null)throw new IOException("Не удалось запустить новую версию.");
                }
            }
        } catch(Exception ex) {
            Log(Level.Error,"Не удалось перезапустить приложение","RESTART");Info(ex.Message);return;
        }
        window.Close();
    }
    void RenderUpdates() {
        var u=updates;
        bool appUpdate=AppAvailable;
        bool ytUpdate=UpdateState.Newer(u.YtTag,u.Installed);
        bool busy=UpdateBusy;
        Get<CheckBox>("AutoInstall").IsEnabled=!busy && u.Auto && u.OfficialSource;
        Get<CheckBox>("Automatic").IsEnabled=!busy;
        Label("UpgradeNote").Text=upgradeNote??"";
        Label("UpgradeNote").Visibility=upgradeNote==null?Visibility.Collapsed:Visibility.Visible;
        Label("AppVersion").Text="Поток  "+UpdateState.Current;
        Label("AppUpdates").Text=applied!=null?"Установлена версия "+applied:appUpdate?"Доступна версия "+u.AppTag:
            "Поток · GitHub / "+u.Repo+(u.AppTag==null?"":" · "+u.AppTag);
        Label("YtUpdates").Text=tools.Yt==null?"yt-dlp не найден":u.Installed==null?"yt-dlp · версия ещё не определена":
            "yt-dlp  "+u.Installed+(ytUpdate?"   →   "+u.YtTag+"  ·  есть обновление":"");
        Label("LastCheck").Text=checking?"Проверяем версии…":(u.Checked==0?"Проверка ещё не выполнялась":
            "Последняя проверка  "+new DateTime(u.Checked,DateTimeKind.Utc).ToLocalTime().ToString("dd.MM.yyyy  HH:mm"))+
            (String.IsNullOrEmpty(u.Error)?"":"\n"+u.Error);
        Get<FrameworkElement>("Badge").Visibility=appUpdate || ytUpdate?Visibility.Visible:Visibility.Collapsed;
        Btn("Tools").ToolTip=appUpdate || ytUpdate?"Доступны обновления":"Настройки и обновления";
        RenderQuickUpdate();
        Btn("DownloadApp").Visibility=(applied!=null || appUpdate && u.OfficialSource)?Visibility.Visible:Visibility.Collapsed;
        Btn("DownloadApp").IsEnabled=!busy && (applied==null || !QueueBusy);
        Btn("DownloadApp").Content=applied!=null?"Перезапустить «Поток»":upgrading?"Устанавливаем…":"Обновить до "+u.AppTag;
        Btn("OpenRelease").Visibility=appUpdate && !u.OfficialSource?Visibility.Visible:Visibility.Collapsed;
        Btn("ApplyRepo").IsEnabled=!busy && applied==null;
        Btn("CheckNow").IsEnabled=!busy;
        Btn("Install").IsEnabled=installing!=null || !busy;
        Btn("Install").Content=installing!=null?"Отменить установку":updateRetry!=null?"Обновить yt-dlp и повторить":tools.Ready?"Обновить yt-dlp":"Установить недостающие компоненты";
        foreach(var i in items) i.UpdateAction();
        Label("Installed").Text="yt-dlp   "+(tools.Yt??"—")+"\nFFmpeg   "+(tools.Ffmpeg??"—")+"\nJavaScript   "+(tools.Js??"—");
    }
    async void CheckUpdates(bool force) {
        if(UpdateBusy || (!force && !updates.Due(DateTime.UtcNow))) return;
        checking=true;RenderUpdates();Log(Level.Info,"Проверка обновлений");
        try {
            string exe=tools.Yt;
            var result=new UpdateState{Repo=updates.Repo,AppTag=updates.AppTag,AppNotes=updates.AppNotes,YtTag=updates.YtTag};
            await Task.Run(()=>result.Check(exe));
            if(result.AppTag!=updates.AppTag && applied==null){upgradeNote=null;offerSave=false;}
            updates.AppNotes=result.AppNotes;updates.AppChecked=result.AppChecked;
            updates.AppTag=result.AppTag;updates.YtTag=result.YtTag;updates.Installed=result.Installed;
            updates.Checked=result.Checked;updates.Error=result.Error;updates.Save();
            if(!String.IsNullOrEmpty(result.Error))Log(Level.Error,result.Error,"CHECK_UPDATES");
            else Log(Level.Success,"Проверка обновлений завершена");
            if(updates.CanInstall && result.AppChecked && !lifetime.IsCancellationRequested && applied==null)
                await ApplyVersion(updates.AppTag);
        } catch {updates.Error="Не удалось выполнить проверку.";}
        finally {checking=false;RenderUpdates();}
    }
    async Task ApplyVersion(string tag) {
        if(upgrading || applied!=null || !updates.OfficialSource || !UpdateState.Newer(tag,UpdateState.Current))return;
        upgrading=true;offerSave=false;appPercent=-1;
        ServicePointManager.SecurityProtocol|=SecurityProtocolType.Tls12;
        upgradeNote="Получаем «Поток» "+tag+"…";RenderUpdates();
        Log(Level.Info,upgradeNote);
        try {
            string target=Assembly.GetExecutingAssembly().Location;
            if(UpdateState.Number(FileVersionInfo.GetVersionInfo(target).FileVersion)!=UpdateState.Number(UpdateState.Current))
                throw new IOException();
            using(var client=new HttpClient {Timeout=TimeSpan.FromMinutes(2)}) {
                client.DefaultRequestHeaders.UserAgent.ParseAdd("Potok-Windows/"+UpdateState.Current);
                verifiedDigest=await Components.Fetch(client,UpdateState.Official,"Potok.exe",new[]{Path.GetFileName(target)},
                    new Progress<string>(t=>{if(upgrading){upgradeNote=Label("UpgradeNote").Text=t;RenderQuickUpdate();}}),lifetime.Token,
                    Path.GetDirectoryName(target),tag,true,new Progress<int>(p=>{if(upgrading){appPercent=p;RenderQuickUpdate();}}));
            }
            applied=tag;
            upgradeNote="Файл проверен. Новая версия также запустится при следующем открытии «Потока».";
            Log(Level.Success,"Установлена версия "+tag);
        } catch(OperationCanceledException) {
            upgradeNote="Обновление прервано. Проверьте обновления ещё раз.";
            Log(Level.Warning,upgradeNote);
        } catch(Exception ex) {
            offerSave=ex is UnauthorizedAccessException || ex is IOException && !(ex is InvalidDataException);
            upgradeNote=ex is InvalidDataException?"Проверка обновления не пройдена. Текущая версия сохранена.":
                offerSave?"Не удалось заменить файл. Закройте другие копии «Потока» или сохраните обновление в другую папку.":
                "Не удалось получить обновление. Проверьте соединение и повторите попытку.";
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
        if(UpdateBusy || applied!=null || !updates.OfficialSource || !UpdateState.Newer(tag,UpdateState.Current)) return;
        var dialog=new Microsoft.Win32.SaveFileDialog {
            Title="Сохранить новую версию «Потока»",FileName="Potok-"+tag+".exe",
            Filter="Приложение Windows (*.exe)|*.exe",DefaultExt=".exe",OverwritePrompt=true
        };
        if(dialog.ShowDialog(window)!=true || UpdateBusy || applied!=null || tag!=updates.AppTag) return;
        string target=dialog.FileName;
        if(!target.EndsWith(".exe",StringComparison.OrdinalIgnoreCase) ||
           String.Equals(target,Assembly.GetExecutingAssembly().Location,StringComparison.OrdinalIgnoreCase)) {
            Info("Выберите отдельный EXE-файл для новой версии.");return;
        }
        var cts=installing=new CancellationTokenSource();
        RenderUpdates();
        var note=Label("UpdateDetail");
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
        } finally {upgradeNote=note.Text;installing=null;cts.Dispose();RenderUpdates();}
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
