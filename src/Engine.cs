using System;
using System.IO;
using System.Net;
using System.Text;
using System.Linq;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using System.Runtime.InteropServices;

namespace Potok {
internal class Request {
    public string Id, Directory, Quality, Title, Prefix="";
    public bool Audio;
    public BrowserSession Session;
    public string Label { get { return Audio ? "MP3 · " + Quality + " кбит/с" : "MP4 · " + (Quality=="0" ? "максимум" : "до "+Quality+"p"); } }

    public static string Parse(string input) {
        string s = (input??"").Trim();
        if (s.Length > 4096 || s.Contains("\\") || s.Any(Char.IsWhiteSpace)) return null;
        Uri u;
        if (!s.Contains("://")) s="https://"+s;
        if (!Uri.TryCreate(s,UriKind.Absolute,out u) || (u.Scheme!="https" && u.Scheme!="http") || u.UserInfo!="" || !u.IsDefaultPort) return null;
        string host=u.Host.ToLowerInvariant(), path=u.AbsolutePath.Trim('/');
        string id=null;
        if (host=="youtu.be" || host=="www.youtu.be") id=path;
        else if (new[]{"youtube.com","www.youtube.com","m.youtube.com","music.youtube.com","www.youtube-nocookie.com","youtube-nocookie.com"}.Contains(host)) {
            if (path=="watch") id=System.Web.HttpUtility.ParseQueryString(u.Query)["v"];
            else if (Regex.IsMatch(path,@"^(shorts|embed|live|v)/")) id=path.Substring(path.IndexOf('/')+1);
        }
        return id!=null && Regex.IsMatch(id,@"\A[A-Za-z0-9_-]{11}\z") ? id : null;
    }
}

internal sealed class Update {
    public string Title, Text;
    public double Percent=-1;
    public static Update Read(string line) {
        if (line.StartsWith("T|")) return new Update{Title=new JavaScriptSerializer().Deserialize<string>(line.Substring(2)).Replace('\n',' ').Replace('\r',' ')};
        if (line.StartsWith("M|")) return new Update{Text="Обработка файла…"};
        if (!line.StartsWith("P|")) return null;
        string[] p=line.Split('|');
        if (p.Length!=6) return null;
        double percent, speed, eta;
        var ci=CultureInfo.InvariantCulture;
        string text=p[1]=="none" ? "Аудио" : "Видео";
        if (!Double.TryParse(p[2].Trim().TrimEnd('%'),NumberStyles.Float,ci,out percent)) percent=-1;
        if (percent>=0) text+="   "+Math.Min(percent,100).ToString("0.#")+"%";
        if (Double.TryParse(p[3],NumberStyles.Float,ci,out speed) && speed>0)
            text+="    ·    "+(speed<1048576 ? (speed/1024).ToString("0")+" КБ/с" : (speed/1048576).ToString("0.0")+" МБ/с");
        if (Double.TryParse(p[4],NumberStyles.Float,ci,out eta) && eta>=1 && eta<86400)
            text+="    ·    осталось "+TimeSpan.FromSeconds(eta).ToString(eta>=3600 ? @"h\:mm\:ss" : @"m\:ss");
        if (p[5]=="finished") text+="    ·    готово";
        return new Update{Text=text,Percent=percent};
    }
}

// Keep only known signals. Never put verbose logs, profile paths or signed URLs in dialogs.
internal sealed class YtReport {
    bool expired,account,empty,locked,js,formats,decryption;
    internal void Observe(string value) {
        string line=value.ToLowerInvariant();
        if(line.Contains("account cookies are no longer valid") || line.Contains("cookies have expired")) expired=true;
        if(line.Contains("found youtube account cookies")) account=true;
        if(line.Contains("extracted 0 cookies")) empty=true;
        if(line.Contains("database is locked") || line.Contains("could not copy") && line.Contains("cookie")) locked=true;
        if(line.Contains("failed to decrypt") || line.Contains("dpapi") || line.Contains("app-bound")) decryption=true;
        if(line.Contains("challenge solving failed") || line.Contains("signature extraction failed") ||
           line.Contains("signature solving failed") || line.Contains("no supported javascript runtime")) js=true;
        if(line.Contains("only images are available") || line.Contains("no video formats")) formats=true;
    }
    internal Exception Failure(string detail,BrowserSession session) {
        var problem=Engine.Failure(detail,session!=null);
        if(session!=null) {
            if(locked) return new LoginRequired("Профиль занят. Закройте окно браузера для «Потока».\n[PROFILE_BUSY]");
            if(expired) return new LoginRequired("Сеанс YouTube истёк. Войдите заново в профиле «Потока».\n[SESSION_EXPIRED]");
            if(decryption && !account) return new LoginRequired("Браузер ограничил доступ к сессии. Попробуйте Firefox.\n[PROFILE_READ]");
            if(empty && !account) return new LoginRequired("Профиль пуст. Войдите на сайте YouTube через «Поток».\n[NO_SESSION]");
        }
        if(problem is LoginRequired) return problem;
        if(js) return new InvalidOperationException("Не удалось обработать плеер YouTube. Обновите yt-dlp.\n[PLAYER_JS] Проверьте Node.js или Deno в настройках.");
        if(formats) return new InvalidOperationException("YouTube не вернул видеоформаты. Обновите yt-dlp.\n[NO_FORMATS]");
        return problem;
    }
}

internal static class Engine {
    public static Exception Failure(string detail,bool withProfile) {
        string s=detail.ToLowerInvariant();
        if (withProfile && (s.Contains("dpapi") || s.Contains("decrypt") || s.Contains("app-bound")))
            return new LoginRequired("Браузер ограничил доступ к сессии. Попробуйте Firefox.");
        if (s.Contains("account cookies are no longer valid") || s.Contains("cookies have expired"))
            return new LoginRequired("Сеанс YouTube истёк. Войдите заново в профиле «Потока».\n[SESSION_EXPIRED]");
        if (s.Contains("confirm your age") || s.Contains("age-restricted") || s.Contains("verify your age") || s.Contains("age verification"))
            return new LoginRequired((withProfile?"YouTube не подтвердил возраст для этого профиля.":"Видео 18+. YouTube требует подтверждения возраста.")+
                "\n[AGE] Проверьте воспроизведение в окне, которое открывает «Поток». Если видео там доступно, проверьте обновления yt-dlp.");
        if (s.Contains("private video") || s.Contains("members-only") || s.Contains("join this channel"))
            return new LoginRequired("Нужен аккаунт с доступом к этому видео.");
        if (s.Contains("not a bot") || s.Contains("not a robot"))
            return new LoginRequired(withProfile?"YouTube снова запрашивает проверку. Откройте ролик в выбранном браузере.":"YouTube просит подтвердить, что вы не робот.");
        if (s.Contains("sign in") || s.Contains("login") || s.Contains("log in"))
            return new LoginRequired(withProfile?"YouTube не подтвердил доступ. Проверьте вход в выбранном браузере.":"YouTube требует входа в аккаунт.");
        if (withProfile && (s.Contains("cookie") || s.Contains("firefox") || s.Contains("database is locked")))
            return new LoginRequired("Не удалось использовать профиль. Проверьте вход в выбранном браузере.");
        string summary=Message(detail);
        string code=Regex.Match(detail,@"(?i)\b(?:HTTP Error [45][0-9]{2}|WinError [0-9]{1,6}|Errno [0-9]{1,6}|[A-Za-z]{2,24}(?:Error|Exception))\b").Value;
        return new InvalidOperationException(summary+(code==""?"":"\n["+code+"]"));
    }
    public static string Message(string error) {
        string s=error.ToLowerInvariant();
        if(s.Contains("permission denied") || s.Contains("access is denied") || s.Contains("winerror 5]"))
            return "Нет доступа к папке. Выберите другую папку для загрузки.";
        if(s.Contains("not a valid url") || s.Contains("unsupported url")) return "yt-dlp не распознал ссылку. Проверьте обновление.";
        if(s.Contains("this content isn") || s.Contains("rate limit") || s.Contains("429"))
            return "YouTube временно ограничил запросы. Повторите позже.\n[RATE_LIMIT]";
        if(s.Contains("confirm") && s.Contains("inappropriate") || s.Contains("viewer discretion"))
            return "YouTube показал предупреждение. Проверьте воспроизведение в браузере.\n[CONTENT_WARNING]";
        if(s.Contains("failed to extract") || s.Contains("unable to extract") || s.Contains("player response"))
            return "Не удалось извлечь данные видео. Обновите yt-dlp.\n[EXTRACTOR]";
        if (s.Contains("no space") || s.Contains("errno 28")) return "Освободите место на диске и повторите загрузку.";
        if (s.Contains("getaddrinfo") || s.Contains("timed out") || s.Contains("network") || s.Contains("resolve") || s.Contains("connection"))
            return "Нет связи с YouTube. Проверьте подключение и повторите.";
        if (s.Contains("403") || s.Contains("429")) return "YouTube отклонил запрос. Обновите yt-dlp или попробуйте позже.";
        if (s.Contains("requested format")) return "Нет подходящего формата. Выберите максимальное качество или обновите yt-dlp.";
        if (s.Contains("unavailable") || s.Contains("not available")) return "Видео недоступно. Проверьте ссылку и доступ к ролику.";
        if (s.Contains("ffmpeg") || s.Contains("postprocessing")) return "Ошибка обработки файла. Проверьте FFmpeg в настройках.";
        if (s.Contains("match filter") || s.Contains("is_live")) return "Дождитесь окончания трансляции.";
        return "Неизвестная ошибка yt-dlp. Нажмите для подробностей.\n[UNKNOWN] Проверьте версию загрузчика и повторите после обновления.";
    }

    internal static string Quote(string s) {
        // All switches are constructed here. Only paths and a validated YouTube ID can vary.
        if (s.IndexOf('"')>=0) throw new ArgumentException("Недопустимый символ в пути.");
        return "\""+s+new string('\\',s.Length-s.TrimEnd('\\').Length)+"\"";
    }
    static string Format(string q) {
        if (q=="0") return "bv[ext=mp4]+ba[ext=m4a]/b[ext=mp4]/bv+ba/b";
        // A portrait Short is limited by its width. Group alternatives before adding audio.
        Func<string,string> cap=f=>"("+f+"[aspect_ratio<1][width<="+q+"]/"+f+"[height<="+q+"]/"+f+"[width<="+q+"])";
        return cap("bv[ext=mp4]")+"+ba[ext=m4a]/"+cap("b[ext=mp4]")+"/"+cap("bv")+"+ba/"+cap("b");
    }
    public static string Run(Request r, Components c, Action<Update> report, CancellationToken token
#if TEST
        ,string fixture=null
#endif
    ) {
        token.ThrowIfCancellationRequested();
        if (!c.Ready) throw new InvalidOperationException("Не хватает компонентов. Нажмите на шестерёнку вверху.");
        string dest=Path.GetFullPath(r.Directory);
        Directory.CreateDirectory(dest);
        string temp=Path.Combine(dest,".potok-"+Guid.NewGuid().ToString("N").Substring(0,12));
        Directory.CreateDirectory(temp);
        try {
            var a=new List<string>{"--ignore-config","--no-plugin-dirs","--no-playlist","--no-simulate","--windows-filenames",
                "--no-overwrites","--no-cache-dir","--no-update","--encoding","utf-8","--color","never","--newline","--progress",
                "--progress-delta","0.25","--socket-timeout","15","--retries","3","--fragment-retries","3","--abort-on-unavailable-fragments",
                "--match-filter","!is_live","--no-js-runtimes","--js-runtimes",c.Js,"--ffmpeg-location",Path.GetDirectoryName(c.Ffmpeg),
                "--print","before_dl:T|%(title)j","--progress-template","download:P|%(info.vcodec)s|%(progress._percent_str)s|%(progress.speed)s|%(progress.eta)s|%(progress.status)s",
                "--print","post_process:M|start","--print","after_move:F|%(filepath)j",
                "-o","media.%(ext)s"};
            BrowserSession.Configure(a,r.Session);
            if (r.Audio) a.AddRange(new[]{"-f","ba/b","-x","--audio-format","mp3","--audio-quality",r.Quality+"K"});
            else a.AddRange(new[]{"-f",Format(r.Quality),"-S","res,vcodec:h264,acodec:aac","--merge-output-format","mp4","--remux-video","mp4"});
#if TEST
            if (fixture!=null) a.AddRange(new[]{"--enable-file-urls","--load-info-json",fixture});
            else
#endif
            a.AddRange(new[]{"--","https://www.youtube.com/watch?v="+r.Id});
            var diagnostics=new YtReport();
            if(r.Session!=null) a.Insert(0,"--verbose");
            string output=null, error="", last="", title="YouTube";
            using (var proc=new Process())
            using (var job=new ChildJob()) {
                proc.StartInfo = new ProcessStartInfo(c.Yt,String.Join(" ",a.Select(Quote))){
                    UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=temp,
                    RedirectStandardError=true,RedirectStandardOutput=true,
                    StandardErrorEncoding=Encoding.UTF8,StandardOutputEncoding=Encoding.UTF8};
                proc.StartInfo.EnvironmentVariables["PYTHONIOENCODING"]="utf-8";
                proc.StartInfo.EnvironmentVariables["PYTHONUTF8"]="1";
                proc.ErrorDataReceived+=(s,e)=>{ if (!String.IsNullOrEmpty(e.Data)) {
                    last=e.Data;
                    diagnostics.Observe(last);
                    if (last.Contains("ERROR:") || last.Contains("match filter")) error=last;
                }};
                proc.Start();
                job.Attach(proc);
                using (token.Register(()=>job.Kill(proc))) {
                    proc.BeginErrorReadLine();
                    string line;
                    while ((line=proc.StandardOutput.ReadLine())!=null) {
                        if (line.StartsWith("F|")) output=new JavaScriptSerializer().Deserialize<string>(line.Substring(2));
                        else if(line.Contains("match filter")) error=line;
                        else {
                            var update=Update.Read(line);
                            if (update!=null) {
                                if (update.Title!=null) title=update.Title;
                                report(update);
                            }
                        }
                    }
                    proc.WaitForExit();
                    token.ThrowIfCancellationRequested();
                    if (proc.ExitCode!=0 || String.IsNullOrEmpty(output)) {
                        string detail=String.IsNullOrEmpty(error)?last:error;
                        throw diagnostics.Failure(detail,r.Session);
                    }
                }
            }
            string file=Path.Combine(temp,Path.GetFileName(output));
            string ext=r.Audio?".mp3":".mp4";
            if (!File.Exists(file) || new FileInfo(file).Length==0 || !file.EndsWith(ext,StringComparison.OrdinalIgnoreCase))
                throw new IOException("Итоговый файл не найден или имеет неверный формат.");
            token.ThrowIfCancellationRequested();
            // Some Windows builds of FFmpeg do not accept Cyrillic argv. Rename only after merging.
            foreach (char ch in Path.GetInvalidFileNameChars()) title=title.Replace(ch,'_');
            title=Regex.Replace(title,@"[\u202A-\u202E\u2066-\u2069]","").Trim();
            int limit=Math.Min(125,224-dest.Length-r.Prefix.Length);
            if (limit<1) throw new PathTooLongException("Выберите папку с более коротким путём.");
            if (title.Length>limit) title=title.Substring(0,Char.IsHighSurrogate(title[limit-1])?limit-1:limit);
            if (Regex.IsMatch(title,@"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])\.",RegexOptions.IgnoreCase)) title="_"+title;
            string stem=r.Prefix+title.TrimEnd(' ','.')+" ["+r.Id+"]";
            for (int i=0;;i++) {
                string target=Path.Combine(dest,stem+(i==0?"":" ("+i+")")+ext);
                try { File.Move(file,target); return target; }
                catch(IOException) { if (!File.Exists(target) || i>9999) throw; }
            }
        } finally {
            for(int i=0;i<6;i++) {
                try { Directory.Delete(temp,true); break; }
                catch (IOException) { Thread.Sleep(100); }
                catch (UnauthorizedAccessException) { break; }
            }
        }
    }
}

// One Windows job includes yt-dlp and its child processes (FFmpeg and the JS runtime).
internal sealed class ChildJob : IDisposable {
    [DllImport("kernel32.dll")] static extern IntPtr CreateJobObject(IntPtr attr,string name);
    [DllImport("kernel32.dll")] static extern bool AssignProcessToJobObject(IntPtr job,IntPtr process);
    [DllImport("kernel32.dll")] static extern bool TerminateJobObject(IntPtr job,uint code);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
    IntPtr handle=CreateJobObject(IntPtr.Zero,null);
    bool joined;
    public void Attach(Process p) { joined=handle!=IntPtr.Zero && AssignProcessToJobObject(handle,p.Handle); }
    public void Kill(Process p) {
        try {
            if (joined && TerminateJobObject(handle,1)) return;
            if (p.HasExited) return;
            using (var t=Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"taskkill.exe"),"/PID "+p.Id+" /T /F"){UseShellExecute=false,CreateNoWindow=true})) t.WaitForExit(3000);
        } catch { }
        try { if(!p.HasExited) p.Kill(); } catch { }
    }
    public void Dispose() {
        if (joined) TerminateJobObject(handle,1);
        if (handle!=IntPtr.Zero) CloseHandle(handle);
    }
}
}
