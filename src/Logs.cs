using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

namespace Potok {
internal enum Level { Info, Success, Warning, Error }

internal sealed class LogEntry {
    public string Time {get;set;}
    public string Title {get;set;}
    public string Ink {get;set;}
    public string Text {get;set;}
    internal string Code;
    internal Level Kind;
    internal LogEntry(Level level,string message,string code) {
        Time=DateTime.Now.ToString("HH:mm:ss");Kind=level;Code=code;
        Title=new[]{"Событие","Готово","Внимание","Ошибка"}[(int)level];
        Ink=new[]{"#155ABD","#007052","#945200","#BD2539"}[(int)level];
        Text=message+(code==null?"":" · "+code);
    }
    // Never use arbitrary extractor stderr or exception text in an issue.
    internal static string Reason(string message,bool login) {
        foreach(string code in new[]{"PROFILE_BUSY","SESSION_EXPIRED","PROFILE_READ","NO_SESSION","AGE",
            "PLAYER_JS","NO_FORMATS","RATE_LIMIT","CONTENT_WARNING","EXTRACTOR","UNKNOWN"})
            if(message.Contains("["+code+"]"))return code;
        var http=Regex.Match(message,@"\[HTTP Error ([45][0-9]{2})\]");
        if(http.Success)return "HTTP_"+http.Groups[1].Value;
        if(login)return "LOGIN";
        if(message.Contains("Нет связи"))return "NETWORK";
        if(message.Contains("формата"))return "FORMAT";
        if(message.Contains("FFmpeg"))return "FFMPEG";
        if(message.Contains("диске") || message.Contains("папке"))return "STORAGE";
        if(message.Contains("недоступно"))return "UNAVAILABLE";
        return "DOWNLOAD";
    }
}
internal sealed partial class App {
    readonly ObservableCollection<LogEntry> journal=new ObservableCollection<LogEntry>();
    int sequence;
    void Log(Level level,string message,string code=null) {
        if(journal.Count>=500)journal.RemoveAt(0);
        journal.Add(new LogEntry(level,message,code));
        if(Get<Grid>("LogPanel").IsVisible) RefreshLog();
    }
    void RefreshLog() {
        var list=Get<ListBox>("LogList");
        int count=journal.Count(x=>x.Kind==Level.Error);
        Label("LogCount").Text="За сеанс   ·   "+journal.Count+"     Ошибок   ·   "+count;
        Btn("Report").IsEnabled=count>0;
        Btn("ClearLog").IsEnabled=journal.Count>0;
        Label("LogEmpty").Visibility=list.Items.Count==0?Visibility.Visible:Visibility.Collapsed;
        if(list.Items.Count>0)list.ScrollIntoView(list.Items[list.Items.Count-1]);
    }
    internal string ReportText() {
        string version=UpdateState.Number(updates.Installed)==null?"unknown":updates.Installed;
        string codes=String.Join("\n",journal.Where(x=>x.Kind==Level.Error && x.Code!=null).Reverse().Take(12)
            .GroupBy(x=>x.Code).Select(g=>g.Key+" x"+g.Count()));
        return "Поток "+UpdateState.Current+" · Windows x64\nyt-dlp "+version+
            "\nFFmpeg "+(tools.Ffmpeg==null?"missing":"OK")+" · JS "+(tools.Js==null?"missing":tools.Js.StartsWith("node:")?"Node":"Deno")+
            "\n\nПоследние ошибки\n"+codes+"\n\nКак повторить ошибку\n";
    }
    internal static string IssueLink(string body) {
        return "https://github.com/"+UpdateState.Official+"/issues/new?title="+
            Uri.EscapeDataString("Ошибка в Потоке "+UpdateState.Current)+"&body="+Uri.EscapeDataString(body);
    }
    void SetupLogs() {
        var list=Get<ListBox>("LogList");
        var filter=Get<CheckBox>("OnlyErrors");
        var view=CollectionViewSource.GetDefaultView(journal);
        view.Filter=o=>filter.IsChecked!=true || ((LogEntry)o).Kind==Level.Error;
        list.ItemsSource=view;
        filter.Click+=(s,e)=>{view.Refresh();RefreshLog();};
        Btn("Logs").Click+=(s,e)=>{
            Modal(true);Get<Grid>("LogPanel").Visibility=Visibility.Visible;RefreshLog();Btn("CloseLog").Focus();
        };
        Action hide=()=>{Get<Grid>("LogPanel").Visibility=Visibility.Collapsed;Modal(false);url.Focus();};
        Btn("CloseLog").Click+=(s,e)=>hide();
        window.PreviewKeyDown+=(s,e)=>{
            if(e.Key==Key.Escape && Get<Grid>("LogPanel").IsVisible){e.Handled=true;hide();}
        };
        Btn("ClearLog").Click+=(s,e)=>{journal.Clear();RefreshLog();};
        Btn("Report").Click+=(s,e)=>{
            string report=ReportText();
            if(MessageBox.Show(window,report+"\nОткрыть черновик на GitHub? После публикации обращение будет видно всем. Не добавляйте личные данные.",
                "Предпросмотр отчёта",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            try {Process.Start(new ProcessStartInfo(IssueLink(report)){UseShellExecute=true});}
            catch {Info("Не удалось открыть GitHub в браузере.");}
        };
        Log(Level.Info,"Запущен «Поток» "+UpdateState.Current);
        if(!tools.Ready)Log(Level.Warning,"Не хватает компонентов · "+tools.Missing);
        if(activeSession!=null)Log(Level.Info,"Выбран профиль · "+activeSession.Name);
    }
}
}
