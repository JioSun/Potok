using System;
using System.IO;
using System.Windows.Threading;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Web.Script.Serialization;
using System.Threading;
using System.Diagnostics;
using System.Text;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Net.Http;
using System.Threading.Tasks;
using System.IO.Compression;

namespace Potok {
internal sealed partial class App {
    internal void LogSamples() {
        Log(Level.Warning,"Загрузка №3 · отменена");
        Log(Level.Success,"Загрузка №4 · MP4 · сохранено");
    }
    internal void TestVersion(string tag,bool pending=false,bool active=false,int percent=-1) {
        updates.AppTag=tag;updates.AppChecked=true;updates.AutoInstall=false;
        updates.AppNotes=UpdateState.Notes("### Что изменилось\n\n- Проверяйте версию прямо в главном окне.\n- Устанавливайте обновления без перехода в браузер.\n\n### Как обновиться\nИнструкция");
        applied=pending?tag:null;running=active;upgrading=percent>=0;appPercent=percent;
        upgradeNote=upgrading?"Загрузка Potok.exe   "+percent+"%":null;
        RenderUpdates();
    }
    internal void TestUpdate(string tag) {
        updates.Installed="2026.07.04";updates.YtTag=tag;RenderUpdates();
    }
}

internal static class Check {
    sealed class FakeRelease : HttpMessageHandler {
        public bool corrupt=false,appRelease=false;
        public string releaseTag="v1.10.0";
        public bool preview;
        readonly byte[] content;
        public FakeRelease() {
            using (var buffer=new MemoryStream()) {
                using(var zip=new ZipArchive(buffer,ZipArchiveMode.Create,true))
                using(var w=new StreamWriter(zip.CreateEntry("dir/test.txt").Open())) w.Write("OK");
                content=buffer.ToArray();
            }
        }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken token) {
            var response=new HttpResponseMessage();
            byte[] data=appRelease?File.ReadAllBytes(typeof(Check).Assembly.Location):content;
            if(req.RequestUri.Host=="api.github.com") {
                using(var sha=SHA256.Create()) {
                    string hash=BitConverter.ToString(sha.ComputeHash(data)).Replace("-","");
                    var asset=new {name=appRelease?"Potok.exe":"tool-essentials_build.zip",size=data.Length,digest="sha256:"+(corrupt?"0":hash),browser_download_url=appRelease?"https://github.com/JioSun/Potok/releases/download/"+releaseTag+"/Potok.exe":"https://github.com/test/repo/releases/download/1/tool.zip"};
                    response.Content=new StringContent(new JavaScriptSerializer().Serialize(new{assets=new[]{asset},tag_name=releaseTag,prerelease=preview,body="- Поток"}));
                }
            } else response.Content=new ByteArrayContent(data);
            return Task.FromResult(response);
        }
    }
    static void CheckInstall(string temp) {
        var fake=new FakeRelease();
        using(var client=new HttpClient(fake)) {
            Action fetch=()=>Components.Fetch(client,"test/repo","-essentials_build.zip",new[]{"test.txt"},new Progress<string>(),CancellationToken.None,temp).GetAwaiter().GetResult();
            Assert(UpdateState.Latest(client,"test/repo").GetAwaiter().GetResult()=="v1.10.0","GitHub version response");
            Assert(UpdateState.Newer("v1.10.0","1.9.9") && !UpdateState.Newer("v1.2.0","1.2.0.0") && UpdateState.Newer("2026.08.01","2026.07.04"),"numeric release comparison");
            Assert(!UpdateState.Valid("user/repo?token=bad") && UpdateState.Valid("yt-dlp/yt-dlp"),"update source validation");
            var state=new UpdateState{Checked=DateTime.UtcNow.Ticks};
            Assert(state.Repo=="JioSun/Potok","official source for new users");
            var old=new UpdateState{Repo="",Auto=false,Motion=false,Checked=10,AppTag="v5.0"};
            old.Migrate();
            Assert(old.OfficialSource && !old.Auto && !old.Motion && old.Checked==0 && old.AppTag==null,"migrate local update settings");
            old.Repo="custom/fork";old.Migrate();
            Assert(!old.OfficialSource && old.Repo=="custom/fork","keep explicit fork");
            state.Error="offline";
            Assert(!state.Due(DateTime.UtcNow.AddMinutes(30)) && state.Due(DateTime.UtcNow.AddHours(1)),"retry failed check in an hour");
            state.Error=null;
            Assert(!state.Due(DateTime.UtcNow) && state.Due(DateTime.UtcNow.AddDays(1)),"daily update interval");
            state.Auto=false;
            Assert(!state.Due(DateTime.UtcNow.AddDays(2)),"automatic check disabled");
            var dir=Directory.CreateDirectory(Path.Combine(temp,"v1.9.0")).FullName;
            File.WriteAllText(Path.Combine(dir,"Potok.exe"),"local test");
            Assert(UpdateState.LocalLatest(temp)=="v1.9.0","local release discovery");
            fetch();
            string path=Path.Combine(temp,"test.txt");
            Assert(File.ReadAllText(path)=="OK","component extraction");
            File.WriteAllText(path,"original");
            fake.corrupt=true;
            bool rejected=false;
            try {fetch();} catch (InvalidDataException) {rejected=true;}
            Assert(rejected && File.ReadAllText(path)=="original","reject invalid digest");
            fake.appRelease=true;
            var testPath=Path.Combine(temp,"PotokTest.exe");
            Action install=()=>Components.Fetch(client,UpdateState.Official,"Potok.exe",new[]{"PotokTest.exe"},
                new Progress<string>(),CancellationToken.None,temp,fake.releaseTag,true).GetAwaiter().GetResult();
            File.Copy("Potok.exe",testPath);
            bool bad=false;
            try{install();}catch(InvalidDataException){bad=true;}
            Assert(bad && File.ReadAllBytes(testPath).SequenceEqual(File.ReadAllBytes("Potok.exe")),"invalid application digest preserves original");
            fake.corrupt=false;fake.releaseTag="v1.11.0";bad=false;
            try{install();}catch(InvalidDataException){bad=true;}
            Assert(bad && File.ReadAllBytes(testPath).SequenceEqual(File.ReadAllBytes("Potok.exe")),"reject wrong executable version");
            fake.releaseTag="v1.10.0";fake.preview=true;bad=false;
            try{install();}catch(InvalidDataException){bad=true;}
            Assert(bad && File.ReadAllBytes(testPath).SequenceEqual(File.ReadAllBytes("Potok.exe")),"reject prerelease in manual update");
            fake.preview=false;
            string digest=Components.Fetch(client,UpdateState.Official,"Potok.exe",new[]{"PotokTest.exe"},
                new Progress<string>(),CancellationToken.None,temp,fake.releaseTag,true).GetAwaiter().GetResult();
            using(var file=File.OpenRead(testPath))Assert(App.VerifiedFile(file,digest),"restart verifies installed binary");
            using(var file=new MemoryStream(new byte[]{1,2}))Assert(!App.VerifiedFile(file,digest),"refuse restart after binary changes");
            Assert(File.ReadAllBytes(testPath).SequenceEqual(File.ReadAllBytes(typeof(Check).Assembly.Location)),"replace with verified newer build");
            state.Auto=true;state.AppTag="v1.10.0";
            Assert(state.CanInstall,"official update eligible");
            state.AutoInstall=false;Assert(!state.CanInstall,"auto install opt out");
            state.AutoInstall=true;state.Repo="fork/project";Assert(!state.CanInstall,"no install from fork");
        }
    }
    static void Assert(bool ok,string detail) { if (!ok) throw new Exception(detail); Console.WriteLine("OK "+detail); }
    static void Render(App app,string file,int w,int h) {
        var root=(Grid)app.window.Content;
        root.Width=w;root.Height=h;root.Background=app.window.Background;
        root.Measure(new Size(w,h));root.Arrange(new Rect(0,0,w,h));root.UpdateLayout();
        var bitmap=new RenderTargetBitmap(w,h,96,96,PixelFormats.Pbgra32);
        bitmap.Render(root);
        var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using(var stream=File.Create(file)) encoder.Save(stream);
    }
    static string Execute(string exe,string args) {
        using (var p=Process.Start(new ProcessStartInfo(exe,args){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true})) {
            string s=p.StandardOutput.ReadToEnd(); p.WaitForExit();
            if(p.ExitCode!=0) throw new Exception("Process failed: "+exe);
            return s;
        }
    }
    static void CheckBatch(App app,string temp,Components c,string fixture) {
        string csv=Path.Combine(temp,"input.csv");
        File.WriteAllText(csv,"номер;ссылка;заметка\r\n1;\"https://youtu.be/BaW_jenozKc?t=4\";\"a,b\"\r\n2,https://www.youtube.com/shorts/abcdefghijk,ignored\n"+
            "https://youtube.com/watch?v=BaW_jenozKc&list=PLabc;https://youtube.com.fake.com/watch?v=ABCDEFGHIJK\nhttps://youtube.com/watch?v=Z1234567890",Encoding.UTF8);
        var data=new Batch();
        data.Expand(SourceLink.FileLinks(csv,CancellationToken.None),c,null,CancellationToken.None,new Progress<string>());
        Assert(data.Duplicates==1 && String.Join(",",data.Videos.Select(v=>v.Id))=="BaW_jenozKc,abcdefghijk,Z1234567890","ordered CSV, duplicates and invalid hosts");
        string txt=Path.Combine(temp,"links.txt");
        File.WriteAllText(txt,"https://youtu.be/BaW_jenozKc\nhttps://youtube.com/playlist?list=PLab_cd-123&si=1\ninvalid",Encoding.Unicode);
        var links=SourceLink.FileLinks(txt,CancellationToken.None).ToArray();
        Assert(links.Length==2 && links[1].Playlist=="PLab_cd-123" && links[1].Id==null,"UTF-16 TXT and playlist link");
        Assert(SourceLink.Read("https://youtube.com/playlist?list=abc%20--exec")==null,"reject invalid list IDs");
        Assert(SourceLink.Video("{\"id\":\"BaW_jenozKc\",\"title\":\"Пример\"}").Title=="Пример","flat playlist JSON");
        Assert(SourceLink.Video("{\"id\":\"bad\"}")==null,"invalid playlist item");
        ((Button)app.window.FindName("Clear")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var queue=Path.Combine(temp,"Список");
        app.TestBatch(csv,fixture,queue);
        var frame=new DispatcherFrame();
        int max=0;
        bool started=false;
        var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(50)};
        var watch=Stopwatch.StartNew();
        timer.Tick+=(s,e)=>{
            var button=(Button)app.window.FindName("StartBatch");
            if(button.IsEnabled && !started) {
                Render(app,"batch.png",816,754);
                started=true;
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            max=Math.Max(max,app.TestWorkers);
            if((started && app.TestFinished) || watch.Elapsed.TotalSeconds>55)frame.Continue=false;
        };
        timer.Start();Dispatcher.PushFrame(frame);timer.Stop();
        Assert(started && app.TestFinished && max==2,"two parallel jobs then the next item");
        var names=Directory.GetFiles(queue,"*.mp4").Select(Path.GetFileName).OrderBy(n=>n).ToList();
        Assert(names.Count==3 && names[0].StartsWith("001 - ") && names[2].StartsWith("003 - ") && names[2].EndsWith("[Z1234567890].mp4"),"ordered batch output from real yt-dlp and FFmpeg");
    }
    [STAThread] static int Main() {
        Console.OutputEncoding=Encoding.UTF8;
        try {
            var a=new Application();
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            var app=new App();
            Render(app,"main.png",816,754);
            app.PaintGlass(new Point(690,545));
            Render(app,"pointer.png",816,754);
            Assert(!File.ReadAllBytes("pointer.png").SequenceEqual(File.ReadAllBytes("main.png")),"glass follows pointer");
            app.TestVersion("v1.10.0");
            var news=(Button)app.window.FindName("NewVersion");
            Assert(news.Visibility==Visibility.Visible && ((Button)app.window.FindName("DownloadApp")).Visibility==Visibility.Visible,"show newer Potok download");
            var accountTitle=(TextBlock)app.window.FindName("AccountTitle");
            var accountText=accountTitle.Text;
            accountTitle.Text="Chromium";
            Render(app,"newversion.png",610,610);
            Assert(((FrameworkElement)app.window.FindName("LogGlyph")).Visibility==Visibility.Collapsed,"compact toolbar on narrow screens");
            accountTitle.Text=accountText;
            news.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var popup=(Grid)app.window.FindName("UpdatePanel");
            var updateAction=(Button)app.window.FindName("UpdateAction");
            Assert(popup.Visibility==Visibility.Visible && ((Grid)app.window.FindName("Preferences")).Visibility==Visibility.Collapsed,"direct toolbar update without settings");
            Assert(updateAction.Content.ToString().Contains("Обновить") && ((Button)app.window.FindName("OpenRelease")).Visibility==Visibility.Collapsed,"in-app update when automatic install disabled");
            Assert(((TextBlock)app.window.FindName("UpdateNotes")).Text.Contains("•") && !((TextBlock)app.window.FindName("UpdateNotes")).Text.Contains("Инструкция"),"plain text release highlights");
            Render(app,"update.png",700,625);
            app.TestVersion("v1.10.0",false,false,62);
            Assert(!updateAction.IsEnabled && ((ProgressBar)app.window.FindName("UpdateProgress")).Value==62,"show progress and guard duplicate installs");
            Render(app,"progress.png",610,554);
            app.TestVersion("v1.10.0",true,true);
            Assert(!updateAction.IsEnabled && ((TextBlock)app.window.FindName("UpdateDetail")).Text.Contains("загрузок"),"prevent restart while queue is busy");
            ((Button)app.window.FindName("CloseUpdate")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(news.IsEnabled,"can reopen update panel while downloading");
            news.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            app.TestVersion("v1.10.0",true);
            Assert(updateAction.IsEnabled && updateAction.Content.ToString().Contains("Перезапустить"),"offer restart only after install");
            Render(app,"restart.png",610,554);
            ((Button)app.window.FindName("CloseUpdate")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(popup.Visibility==Visibility.Collapsed && ((Grid)app.window.FindName("Root")).IsEnabled,"defer restart and return to app");
            app.TestVersion("v1.10.0");
            ((Button)app.window.FindName("Tools")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Render(app,"settings.png",816,754);
            ((Button)app.window.FindName("DoneSettings")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            app.TestVersion(UpdateState.Current);
            Assert(news.Visibility==Visibility.Visible && ((TextBlock)app.window.FindName("VersionLabel")).Text.Contains(UpdateState.Current),"version check always available on main window");
            var box=(TextBox)app.window.FindName("Url");
            var glyph=(TextBlock)app.window.FindName("LinkIcon");
            box.Text="https://youtube.com.fake.com/watch?v=BaW_jenozKc";
            Assert(glyph.Text=="\uE71B","no valid link indicator on invalid host");
            box.Text="https://youtube.com/playlist?list=PLabc";
            Assert(glyph.Text=="\uE73E" && glyph.ToolTip.ToString().Contains("плейлист"),"playlist link indicator");
            box.Text="https://youtu.be/BaW_jenozKc";
            Assert(glyph.Text=="\uE73E" && glyph.ToolTip.ToString().Contains("видео"),"video link indicator");
            ((RadioButton)app.window.FindName("Audio")).IsChecked=true;
            var quality=(ComboBox)app.window.FindName("Quality");
            Assert(quality.SelectedItem.ToString().Contains("192"),"audio selection");
            ((RadioButton)app.window.FindName("Video")).IsChecked=true;
            Assert(quality.SelectedItem.ToString().Contains("1080"),"video selection");
            var req=new Request{Id="BaW_jenozKc",Quality="1080"};
            var row=app.Register(req);
            row.Show(new Update{Title="Тестовое видео",Text="Видео   63%    ·    3,2 МБ/с    ·    осталось 0:08",Percent=63});
            Render(app,"queue.png",635,575);
            Render(app,"narrow.png",610,710);
            var center=(StackPanel)((DockPanel)row.Card.Child).Children[2];
            var progressText=(TextBlock)center.Children[1];
            Assert(progressText.Text.EndsWith("0:08") && progressText.ToolTip.ToString().Contains("1080"),"time remaining and quality tooltip");
            Assert(((Button)app.window.FindName("OpenFolder")).ToolTip.ToString().Contains(((TextBlock)app.window.FindName("Folder")).Text),"destination tooltip");
            Assert(Engine.Failure("ERROR: Sign in to confirm your age",false) is LoginRequired,"age prompt");
            Assert(Engine.Failure("ERROR: Sign in to confirm you're not a bot",false) is LoginRequired,"account challenge");
            Assert(Engine.Failure("ERROR: Private video",true) is LoginRequired,"access denied");
            Assert(!(Engine.Failure("Failed to resolve",true) is LoginRequired),"network error distinct from sign-in");
            Assert(!Engine.Failure("cookie: example-private-data",true).Message.Contains("example-private-data"),"no private data in error");
            Assert(Engine.Failure("Sign in to confirm your age",true).Message.Contains("[AGE]"),"specific age diagnosis");
            Assert(!Engine.Failure("ERROR: https://example.com?token=private123",false).Message.Contains("private123"),"no private URL or token in dialog");
            var authWarnings=new YtReport();
            authWarnings.Observe("WARNING: The provided YouTube account cookies are no longer valid.");
            Assert(authWarnings.Failure("Sign in",BrowserSession.Find("firefox")).Message.Contains("[SESSION_EXPIRED]"),"expired session warning beats generic error");
            var js=new YtReport();
            js.Observe("WARNING: n challenge solving failed");
            Assert(js.Failure("no video formats",null).Message.Contains("[PLAYER_JS]"),"player warning retained");
            var guestArgs=new List<string>();
            BrowserSession.Configure(guestArgs,null);
            Assert(guestArgs.SequenceEqual(new[]{"--no-cookies-from-browser"}),"guest is the default");
            var firefox=BrowserSession.Find("firefox");
            bool missing=false;
            try {BrowserSession.Configure(new List<string>(),firefox);} catch(LoginRequired) {missing=true;}
            Assert(missing,"missing profile cannot fall back to default browser");
            var command=firefox.Command("firefox.exe",req.Id);
            Assert(!command.UseShellExecute && command.Arguments.Contains("-profile \""+firefox.Profile+"\"") && command.Arguments.EndsWith("watch?v="+req.Id),"isolated Firefox launch");
            Assert(!firefox.Command("firefox.exe","--unexpected").Arguments.Contains("unexpected"),"only video IDs");
            row.Finish(null,Engine.Failure("Sign in",false).Message,true);
            var retry=(Button)((DockPanel)row.Card.Child).Children[1];
            Assert(retry.Content.ToString()=="Войти и повторить","retry button");
            Render(app,"prompt.png",758,707);
            retry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(((Button)app.window.FindName("UseLogin")).Content.ToString().Contains("Начать вход") ||
                !((Button)app.window.FindName("UseLogin")).IsEnabled,"new profile offers login");
            Render(app,"login.png",635,530);
            app.HideLogin();
            var fallback=app.Register(new Request{Id="A1234567890",Quality="720",Session=firefox});
            fallback.Finish(null,Engine.Failure("ERROR: Unexpected message",true).Message);
            var updateButton=(Button)((DockPanel)fallback.Card.Child).Children[1];
            app.TestUpdate("2026.12.12");
            Assert(updateButton.Content.ToString()=="Обновить и повторить","offer update for unrecognized failure");
            updateButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(((Button)app.window.FindName("Install")).Content.ToString()=="Обновить yt-dlp и повторить","confirm update before retry");
            ((Button)app.window.FindName("DoneSettings")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            app.TestUpdate(null);
            app.LogSamples();
            ((Button)app.window.FindName("Logs")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Render(app,"logs.png",635,610);
            var logEvents=(ListBox)app.window.FindName("LogList");
            Assert(logEvents.Items.Cast<LogEntry>().Select(x=>x.Ink).Distinct().Count()==4,"four log colors");
            var filter=(CheckBox)app.window.FindName("OnlyErrors");
            filter.IsChecked=true;filter.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(logEvents.Items.Count==2 && logEvents.Items.Cast<LogEntry>().All(x=>x.Kind==Level.Error),"only errors filter");
            string body=app.ReportText();
            Assert(body.Contains("UNKNOWN") && body.Contains("LOGIN") && !body.Contains(fallback.Req.Id) && !body.Contains("Firefox")
                && !body.Contains("MP4") && App.IssueLink(body).StartsWith("https://github.com/JioSun/Potok/issues/new?"),"safe issue draft");
            ((Button)app.window.FindName("ClearLog")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(logEvents.Items.Count==0 && !((Button)app.window.FindName("Report")).IsEnabled,"clear logs and disable empty report");
            ((Button)app.window.FindName("CloseLog")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(updateButton.Content.ToString()=="Повторить" && fallback.Req.Session==firefox && fallback.Req.Quality=="720","keep failed request when dismissing update");
            foreach(string url in new[]{"youtu.be/BaW_jenozKc?t=1","https://m.youtube.com/shorts/BaW_jenozKc","https://youtube.com/watch?x=y&v=BaW_jenozKc&list=PLabc","https://www.youtube.com/embed/BaW_jenozKc"})
                Assert(Request.Parse(url)==req.Id,url);
            foreach(string url in new[]{"youtube.com/playlist?list=PLxx","https://youtube.com.fake.com/watch?v=BaW_jenozKc","file:///c:/test","youtu.be/123","youtu.be/BaW_jenozKc&echo","https://x@youtu.be/BaW_jenozKc","--exec"})
                Assert(Request.Parse(url)==null,"reject "+url);
            var c=Components.Detect();
            Console.WriteLine(c.Yt+"\n"+c.Ffmpeg+"\n"+c.Js);
            Assert(c.Ready,"components "+c.Missing);
            string temp=Path.GetFullPath("check "+Guid.NewGuid().ToString("N").Substring(0,8));
            Directory.CreateDirectory(temp);
            try {
                CheckInstall(temp);
                BrowserSession.Home=Path.Combine(temp,"Test profiles");
                bool enabled;
                Assert(BrowserSession.Load(out enabled)==null && !enabled,"first use is guest");
                foreach(var b in BrowserSession.All) {
                    var launch=b.Command("browser.exe",req.Id);
                    Assert(launch.Arguments.Contains(b.Root) && launch.Arguments.EndsWith(req.Id),b.Id+" launch");
                    Directory.CreateDirectory(b.Profile);
                    if(b==firefox) {
                        File.WriteAllText(Path.Combine(b.Profile,"prefs.js"),"");
                        File.WriteAllText(Path.Combine(b.Profile,"cookies.sqlite"),"");
                        using(var fs=File.Open(Path.Combine(b.Profile,"parent.lock"),FileMode.Create,FileAccess.Write,FileShare.None))
                        {
                            Assert(b.Busy,"profile lock");
                            if(b.Exe()!=null) {
                                app.ShowLogin(null);
                                var use=(Button)app.window.FindName("UseLogin");
                                Assert(use.IsEnabled && use.Content.ToString().Contains("после закрытия"),"busy browser has a pending action");
                                use.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                                Assert(use.Content.ToString().Contains("ожидание"),"pending login can be cancelled");
                                Render(app,"waiting.png",730,680);
                            }
                        }
                        if(b.Exe()!=null) {
                            app.PollLogin();
                            Assert(((TextBlock)app.window.FindName("AccountTitle")).Text=="Firefox","deferred connection on browser close");
                            app.ShowLogin(null);
                            ((Button)app.window.FindName("Guest")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        }
                    } else {
                        Directory.CreateDirectory(Path.Combine(b.Profile,"Network"));
                        File.WriteAllText(Path.Combine(b.Root,"Local State"),"{}");
                        File.WriteAllText(Path.Combine(b.Profile,@"Network\Cookies"),"");
                    }
                    var args=new List<string>();
                    BrowserSession.Configure(args,b);
                    Assert(args.SequenceEqual(new[]{"--cookies-from-browser",b.Id+":"+b.Profile}),b.Id+" explicit profile");
                    b.Save(true);
                    Assert(BrowserSession.Load(out enabled)==b && enabled,b.Id+" remembered");
                    b.Save(false);
                    Assert(BrowserSession.Load(out enabled)==b && !enabled,b.Id+" guest mode");
                }
                File.WriteAllLines(Path.Combine(BrowserSession.Home,"browser.txt"),new[]{"chrome:other","enabled"});
                Assert(BrowserSession.Load(out enabled)==null && !enabled,"reject unknown browser and profile");
                if(BrowserSession.All.Any(b=>b.Exe()!=null)) {
                    app.ShowLogin(null);
                    ((Button)app.window.FindName("UseLogin")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert(((TextBlock)app.window.FindName("AccountTitle")).Text!="Войти","session enabled");
                    app.ShowLogin(null);
                    ((Button)app.window.FindName("Guest")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert(((TextBlock)app.window.FindName("AccountTitle")).Text=="Войти","return to guest");
                }
                string video=Path.Combine(temp,"video.mp4"),audio=Path.Combine(temp,"audio.m4a");
                string raw=Path.Combine(temp,"frames.raw"),pcm=Path.Combine(temp,"tone.raw");
                File.WriteAllBytes(raw,new byte[320*240*3/2*24]);
                using(var writer=new BinaryWriter(File.Create(pcm))) {
                    for(int i=0;i<88200;i++) writer.Write((short)(6500*Math.Sin(i*2*Math.PI*440/44100)));
                }
                Execute(c.Ffmpeg,"-loglevel error -f rawvideo -pix_fmt yuv420p -s 320x240 -r 12 -i \""+raw+"\" -c:v mpeg4 \""+video+"\"");
                Execute(c.Ffmpeg,"-loglevel error -f s16le -ar 44100 -ac 1 -i \""+pcm+"\" -c:a aac \""+audio+"\"");
                string fixture=Path.Combine(temp,"info.json");
                var json=new JavaScriptSerializer().Serialize(new {id=req.Id,title="Тестовый ролик & звук",extractor="generic",extractor_key="Generic",webpage_url="https://example.org/",duration=2,formats=new object[]{
                    new {format_id="a",url=new Uri(audio).AbsoluteUri,ext="m4a",vcodec="none",acodec="mp4a.40.2",abr=128},
                    new {format_id="v",url=new Uri(video).AbsoluteUri,ext="mp4",vcodec="mp4v",acodec="none",width=320,height=240}
                }});
                File.WriteAllText(fixture,json,new UTF8Encoding(false));
                req.Directory=Path.Combine(temp,"Готовые файлы");
                var events=new List<Update>();
                Action<Update> report=u=>{events.Add(u);Console.WriteLine(u.Title??u.Text);};
                string result=Engine.Run(req,c,report,CancellationToken.None,fixture);
                string probe=Path.Combine(Path.GetDirectoryName(c.Ffmpeg),"ffprobe.exe");
                File.Copy(result,Path.Combine(temp,"probe.mp4")); string streams=Execute(probe,"-v error -show_entries stream=codec_type -of csv=p=0 \""+Path.Combine(temp,"probe.mp4")+"\"");
                Assert(streams.Contains("video") && streams.Contains("audio") && result.EndsWith(".mp4"),"MP4 video and audio");
                Assert(events.Any(e=>e.Title=="Тестовый ролик & звук") && events.Any(e=>e.Percent>=0),"unicode and progress");
                req.Quality="0";
                string second=Engine.Run(req,c,report,CancellationToken.None,fixture);
                Assert(File.Exists(result) && second.EndsWith(" (1).mp4"),"duplicate name");
                req.Quality="192";req.Audio=true;
                string mp3=Engine.Run(req,c,report,CancellationToken.None,fixture);
                File.Copy(mp3,Path.Combine(temp,"probe.mp3")); Assert(mp3.EndsWith(".mp3") && Execute(probe,"-v error -show_entries stream=codec_name -of csv=p=0 \""+Path.Combine(temp,"probe.mp3")+"\"").Contains("mp3"),"MP3 audio");
                bool cancelled=false;
                using(var token=new CancellationTokenSource(150)) {
                    try {Engine.Run(req,c,report,token.Token,fixture);} catch(OperationCanceledException){cancelled=true;}
                }
                Assert(cancelled && Directory.GetDirectories(req.Directory).Length==0 && Directory.GetFiles(req.Directory).Length==3,"cancel and cleanup");
                CheckBatch(app,temp,c,fixture);
            } finally {Directory.Delete(temp,true);}
            return 0;
        } catch(Exception e) {Console.WriteLine(e);return 1;}
    }
}
}
