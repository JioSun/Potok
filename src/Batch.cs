using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Input;
using Microsoft.Win32;

namespace Potok {
internal sealed class SourceLink {
    internal string Id, Playlist, Title;
    internal static SourceLink Read(string input) {
        string s=(input??"").Trim();
        if(s.Length==0 || s.Length>4096 || s.Any(Char.IsWhiteSpace) || s.Contains("\\")) return null;
        Uri uri;
        if(!s.Contains("://")) s="https://"+s;
        if(!Uri.TryCreate(s,UriKind.Absolute,out uri) || !uri.IsDefaultPort || uri.UserInfo!="" ||
           (uri.Scheme!="http" && uri.Scheme!="https")) return null;
        string id=Request.Parse(s),list=null;
        if(new[]{"youtube.com","www.youtube.com","m.youtube.com","music.youtube.com","youtu.be","www.youtu.be"}.Contains(uri.Host)
            && (uri.AbsolutePath.Trim('/')=="playlist" || id!=null)) {
            list=System.Web.HttpUtility.ParseQueryString(uri.Query)["list"];
            if(list!=null && !Regex.IsMatch(list,@"\A[a-zA-Z0-9_-]{2,160}\z")) list=null;
        }
        return id==null && list==null ? null : new SourceLink{Id=id,Playlist=list};
    }
    internal static IEnumerable<SourceLink> FileLinks(string path,CancellationToken cancel) {
        // Scan fields in their original order, including quoted CSV and semicolon-delimited exports.
        using(var reader=new StreamReader(path,Encoding.UTF8,true)) {
            string row;
            while((row=reader.ReadLine())!=null) {
                cancel.ThrowIfCancellationRequested();
                foreach(Match token in Regex.Matches(row,@"[^\s,;""'<>]+")) {
                    string value=token.Value.Trim('(',')','[',']');
                    if(value.IndexOf("youtu",StringComparison.OrdinalIgnoreCase)<0) continue;
                    SourceLink link=Read(value);
                    if(link!=null) yield return link;
                }
            }
        }
    }
    internal static SourceLink Video(string json) {
        var entry=new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(json);
        object id,title;
        if(entry==null || !entry.TryGetValue("id",out id) || !(id is string) || !Regex.IsMatch((string)id,@"\A[a-zA-Z0-9_-]{11}\z")) return null;
        entry.TryGetValue("title",out title);
        return new SourceLink{Id=(string)id,Title=(title as string??"").Replace('\r',' ').Replace('\n',' ')};
    }
}
internal sealed class Batch {
    internal readonly List<SourceLink> Videos=new List<SourceLink>();
    readonly HashSet<string> ids=new HashSet<string>(StringComparer.Ordinal);
    readonly HashSet<string> lists=new HashSet<string>(StringComparer.Ordinal);
    internal int Duplicates,Skipped;
    internal string Problem;
    internal void Add(SourceLink link) {
        if(link==null || link.Id==null){Skipped++;return;}
        if(ids.Add(link.Id)) Videos.Add(link);
        else Duplicates++;
    }
    internal void Expand(IEnumerable<SourceLink> input,Components c,BrowserSession session,CancellationToken token,IProgress<string> progress) {
        foreach(var link in input) {
            token.ThrowIfCancellationRequested();
            if(link.Id!=null) {Add(link);continue;}
            if(!lists.Add(link.Playlist)){Duplicates++;continue;}
            progress.Report("Читаем плейлист…  "+Videos.Count);
            try {ReadPlaylist(c,link.Playlist,session,token,progress);}
            catch(OperationCanceledException){throw;}
            catch(Exception e){token.ThrowIfCancellationRequested();Skipped++;Problem=e.Message.Split('\n')[0];}
        }
    }
    void ReadPlaylist(Components c,string list,BrowserSession session,CancellationToken cancel,IProgress<string> progress) {
        if(!Regex.IsMatch(list,@"\A[a-zA-Z0-9_-]{2,160}\z")) throw new InvalidDataException();
        var args=new List<string>{"--ignore-config","--no-plugin-dirs","--no-cache-dir","--no-update","--yes-playlist",
            "--flat-playlist","--lazy-playlist","--dump-json","--socket-timeout","15","--extractor-retries","2",
            "--encoding","utf-8","--color","never","--no-js-runtimes","--js-runtimes",c.Js};
        BrowserSession.Configure(args,session);
        args.Add("--");args.Add("https://www.youtube.com/playlist?list="+list);
        string error="";
        using(var p=new Process())
        using(var job=new ChildJob()) {
            p.StartInfo=new ProcessStartInfo(c.Yt,String.Join(" ",args.Select(Engine.Quote))) {
                CreateNoWindow=true,UseShellExecute=false,StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8,
                RedirectStandardError=true,RedirectStandardOutput=true,WorkingDirectory=Components.Home};
            Directory.CreateDirectory(Components.Home);
            p.StartInfo.EnvironmentVariables["PYTHONIOENCODING"]="utf-8";
            p.ErrorDataReceived+=(s,e)=>{if(e.Data!=null && (e.Data.Contains("ERROR:") || error=="")) error=e.Data;};
            p.Start();job.Attach(p);
            using(cancel.Register(()=>job.Kill(p))) {
                p.BeginErrorReadLine();
                string line;
                while((line=p.StandardOutput.ReadLine())!=null) {
                    cancel.ThrowIfCancellationRequested();
                    try {Add(SourceLink.Video(line));} catch(ArgumentException){Skipped++;}
                    if(Videos.Count%25==0) progress.Report("Читаем плейлист…  "+Videos.Count);
                }
                p.WaitForExit();cancel.ThrowIfCancellationRequested();
                if(p.ExitCode!=0) throw Engine.Failure(error,session!=null);
            }
        }
    }
}

internal sealed partial class App {
    CancellationTokenSource importing;
    Batch preview;
    bool inserting,cancelling;
    Request NewRequest(string id) {
        return new Request{Id=id,Audio=audio,Directory=folder,Quality=audio?rates[audioChoice]:heights[videoChoice],Session=activeSession};
    }
    bool AlreadyQueued(Request r) {
        return items.Any(i=>!i.Done && i.Req.Id==r.Id && i.Req.Label==r.Label && i.Req.Directory==r.Directory);
    }
    void SetupBatch() {
        Btn("ImportFile").Click+=(s,e)=>{
            if(!tools.Ready){Settings();return;}
            var pick=new OpenFileDialog{Title="Импорт ссылок",Filter="Списки ссылок|*.txt;*.csv|Текст|*.txt|CSV|*.csv",CheckFileExists=true};
            if(pick.ShowDialog(window)==true) Import(pick.FileName,null);
        };
        Btn("CancelBatch").Click+=(s,e)=>CancelBatch();
        Btn("StartBatch").Click+=(s,e)=>StartBatch();
        Btn("StopAll").Click+=(s,e)=>{
            if(MessageBox.Show(window,"Отменить все незавершённые загрузки? Готовые файлы останутся на диске.","Поток",MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes) return;
            cancelling=true;
            foreach(var item in items.Where(i=>!i.Done).ToList()) {
                item.Stop.Cancel();if(!item.Started) item.Finish(null,null);
            }
            cancelling=false;Refresh();
        };
        window.PreviewKeyDown+=(s,e)=>{if(e.Key==Key.Escape && Get<Grid>("BatchPanel").IsVisible){e.Handled=true;CancelBatch();}};
        url.TextChanged+=(s,e)=>UpdateAction();
    }
    void UpdateAction() {
        var link=SourceLink.Read(url.Text);
        var glyph=Label("LinkIcon");
        glyph.Text=link==null?"\uE71B":"\uE73E";
        glyph.Foreground=Art.Ink(link==null?"506794":"007354");
        glyph.ToolTip=link==null?null:link.Id==null?"Распознана ссылка на плейлист":"Распознана ссылка на видео";
        Label("Action").Text=link!=null && link.Id==null?"Загрузить плейлист":audio?"Скачать аудио":"Скачать видео";
    }
    void Add() {
        var link=SourceLink.Read(url.Text);
        if(link==null){Warn("Вставьте ссылку на видео, Shorts или плейлист YouTube.");url.Focus();return;}
        if(!tools.Ready){Settings();return;}
        if(link.Playlist!=null && link.Id!=null) {
            var answer=MessageBox.Show(window,"Загрузить весь плейлист?\n\n«Да» — весь список. «Нет» — только выбранный ролик.","Видео из плейлиста",MessageBoxButton.YesNoCancel,MessageBoxImage.Question,MessageBoxResult.No);
            if(answer==MessageBoxResult.Cancel)return;
            if(answer==MessageBoxResult.Yes)link.Id=null;
        }
        if(link.Id==null){Import(null,link);return;}
        var r=NewRequest(link.Id);
        if(AlreadyQueued(r)){Warn("Эта загрузка уже в очереди.");return;}
        Save();url.Clear();url.Focus();Enqueue(r);
    }
    bool fromLink;
    void CancelBatch() {
        if(inserting)return;
        if(importing!=null) {importing.Cancel();Label("BatchInfo").Text="Отменяем импорт…";return;}
        preview=null;Get<Grid>("BatchPanel").Visibility=Visibility.Collapsed;Modal(false);url.Focus();
    }
    async void Import(string path,SourceLink list) {
        fromLink=path==null;
        Log(Level.Info,fromLink?"Импорт плейлиста":"Импорт списка из файла");
        var cts=importing=new CancellationTokenSource();
        var data=new Batch();
        preview=null;
        Label("BatchTitle").Text=fromLink?"Плейлист YouTube":"Импорт из файла";
        Label("BatchInfo").Text=fromLink?"Читаем плейлист…":Path.GetFileName(path);
        Label("BatchNote").Text="Подготавливаем список ссылок…";
        Get<ListBox>("Titles").ItemsSource=null;
        Btn("StartBatch").IsEnabled=false;
        Modal(true);Get<Grid>("BatchPanel").Visibility=Visibility.Visible;Btn("CancelBatch").Focus();
        var progress=new Progress<string>(text=>{if(importing==cts) Label("BatchInfo").Text=text;});
        try {
            await Task.Run(()=>data.Expand(path==null?new[]{list}:SourceLink.FileLinks(path,cts.Token),tools,activeSession,cts.Token,progress));
            if(cts.IsCancellationRequested)return;
            var mode=NewRequest("").Label;
            var busy=new HashSet<string>(items.Where(i=>!i.Done && i.Req.Label==mode && i.Req.Directory==folder).Select(i=>i.Req.Id));
            data.Duplicates+=data.Videos.RemoveAll(v=>busy.Contains(v.Id));
            int n=data.Videos.Count;
            Label("BatchInfo").Text=n==0?"Нет новых видео":n+" видео   ·   "+NewRequest("").Label+"   ·   до двух загрузок одновременно";
            Label("BatchNote").Text=(n==0?"Проверьте ссылки и доступ к видео. ":"Порядок сохранится в номерах файлов. ")+
                (data.Duplicates>0?"Повторы: "+data.Duplicates+". ":"")+(data.Skipped>0?"Пропущено: "+data.Skipped+". ":"")+(data.Problem??"");
            Get<ListBox>("Titles").ItemsSource=data.Videos.Select((v,i)=>(i+1)+".   "+(String.IsNullOrWhiteSpace(v.Title)?"youtu.be/"+v.Id:v.Title)).ToList();
            if(data.Problem!=null)Log(Level.Error,"Не удалось получить часть списка","PLAYLIST");
            Log(n==0 || data.Skipped>0?Level.Warning:Level.Success,"Добавлено в список · "+n+"   Пропущено · "+data.Skipped);
            preview=data;
            Btn("StartBatch").IsEnabled=n>0;
        }catch(OperationCanceledException){}
        catch(Exception ex){Log(Level.Error,"Ошибка импорта","IMPORT");Label("BatchInfo").Text="Не удалось прочитать список.";Label("BatchNote").Text=ex.Message;}
        finally {
            importing=null;
            if(cts.IsCancellationRequested)CancelBatch();
            cts.Dispose();
        }
    }
    async void StartBatch() {
        if(preview==null || inserting)return;
        var list=preview.Videos;
        int n=list.Count;
        if(n==0)return;
        inserting=true;
        Btn("CancelBatch").IsEnabled=Btn("StartBatch").IsEnabled=false;
        Save();
        int digits=Math.Max(3,n.ToString().Length);
        for(int i=0;i<n;i++) {
            var r=NewRequest(list[i].Id);
            r.Prefix=(i+1).ToString("D"+digits)+" - ";
            r.Title=list[i].Title;
            Register(r,false);
            if(i%20==0) {
                Label("BatchInfo").Text="Добавляем в очередь…  "+(i+1)+" / "+n;
                await Dispatcher.Yield(DispatcherPriority.Background);
            }
        }
        if(fromLink)url.Clear();
        Btn("CancelBatch").IsEnabled=true;
        inserting=false;CancelBatch();Refresh();Pump();
    }
#if TEST
    string testFixture;
    internal int TestWorkers {get{return workers;}}
    internal bool TestFinished {get{return !inserting && workers==0 && items.Count==3 && items.All(i=>i.Done);}}
    internal void TestBatch(string file,string fixture,string output) {
        testFixture=fixture;folder=output;activeSession=null;
        Import(file,null);
    }
#endif
    int workers;
    void Pump() {
        while(!closing && workers<2) {
            var next=items.FirstOrDefault(i=>!i.Done && !i.Started);
            if(next==null)break;
            workers++;next.Started=true;running=true;
            DownloadOne(next);
        }
        running=workers>0;
        Refresh();
        if(closing && !running)window.Close();
    }
    async void DownloadOne(Item item) {
        Log(Level.Info,"Загрузка №"+item.Number+" · "+item.Req.Label+" · начало");
        item.Show(new Update{Text="Получаем сведения о видео…"});
        var progress=new Progress<Update>(u=>{if (!item.Done && !item.Stop.IsCancellationRequested) item.Show(u);});
        try {
            string path=await Task.Run(()=>Engine.Run(item.Req,tools,((IProgress<Update>)progress).Report,item.Stop.Token
#if TEST
                ,testFixture
#endif
            ));
            item.Finish(path,null);
        } catch(OperationCanceledException){item.Finish(null,null);}
        catch(LoginRequired e){item.Finish(null,item.Stop.IsCancellationRequested?null:e.Message,!item.Stop.IsCancellationRequested);}
        catch(Exception e){item.Finish(null,item.Stop.IsCancellationRequested?null:e.Message);}
        finally {workers--;Pump();}
    }
}
}
