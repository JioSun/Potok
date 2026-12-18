using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Linq;
using System.IO.Compression;
using System.Web.Script.Serialization;
using System.Security.Cryptography;
using System.Diagnostics;
using System.Collections.Generic;

namespace Potok {
internal sealed class Components {
    public static readonly string Home=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Potok");
    public static readonly string Bin=Path.Combine(Home,"bin");
    public string Yt, Ffmpeg, Js;
    public bool Ready { get { return Yt!=null && Ffmpeg!=null && Js!=null; } }
    public string Missing { get {
        return String.Join(", ",new[]{Yt==null?"yt-dlp":null, Ffmpeg==null?"FFmpeg":null, Js==null?"Deno":null}.Where(x=>x!=null));
    } }
    static string Locate(string name,params string[] extra) {
        var path=(Environment.GetEnvironmentVariable("PATH")??"").Split(';');
        foreach (var dir in new[]{Bin,Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"tools")}.Concat(path).Concat(extra)) {
            try {
                string d=dir.Trim().Trim('"');
                if (!Path.IsPathRooted(d)) continue;
                string file=Path.Combine(d,name+".exe");
                if (File.Exists(file) && (name!="ffmpeg" || File.Exists(Path.Combine(d,"ffprobe.exe")))) return file;
            } catch (ArgumentException) {}
        }
        return null;
    }
    public static Components Detect() {
        string pf=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string py=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs","Python");
        string deno=Locate("deno",Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".deno","bin"));
        string node=Locate("node",Path.Combine(pf,"nodejs"));
        var result=new Components {
            Yt=Locate("yt-dlp",new[]{"Python314","Python313","Python312","Python311","Python310"}.Select(p=>Path.Combine(py,p,"Scripts")).ToArray()),
            Ffmpeg=Locate("ffmpeg",Path.Combine(pf,"Krita (x64)","bin"),@"C:\ffmpeg\bin")
        };
        if (deno!=null) result.Js="deno:"+deno;
        else if (node!=null && FileVersionInfo.GetVersionInfo(node).FileMajorPart>=22) result.Js="node:"+node;
        return result;
    }

    sealed class Release {
        public Asset[] assets {get;set;}
        public string tag_name {get;set;}
        public bool prerelease {get;set;}
        public bool draft {get;set;}
    }
    sealed class Asset {
        public string name {get;set;}
        public string browser_download_url {get;set;}
        public string digest {get;set;}
        public long size {get;set;}
    }
    public async Task Install(IProgress<string> progress,CancellationToken token) {
        ServicePointManager.SecurityProtocol|=SecurityProtocolType.Tls12;
        Directory.CreateDirectory(Bin);
        using (var http=new HttpClient { Timeout=TimeSpan.FromMinutes(8) }) {
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Potok-Windows/1.2");
            if (Ready || Yt==null) await Fetch(http,"yt-dlp/yt-dlp","yt-dlp.exe",new[]{"yt-dlp.exe"},progress,token);
            if (Ffmpeg==null) await Fetch(http,"GyanD/codexffmpeg","-essentials_build.zip",new[]{"ffmpeg.exe","ffprobe.exe"},progress,token);
            if (Js==null) await Fetch(http,"denoland/deno","deno-x86_64-pc-windows-msvc.zip",new[]{"deno.exe"},progress,token);
        }
    }

    internal static async Task<string> Fetch(HttpClient http,string repo,string suffix,string[] files,IProgress<string> progress,CancellationToken token,string destination=null,string appTag=null,bool replaceApp=false,IProgress<int> percent=null) {
        destination=destination??Bin;
        progress.Report("Проверяем выпуск "+files[0]+"…");
        if(replaceApp && appTag==null)throw new InvalidDataException();
        if(appTag!=null && (repo!=UpdateState.Official || !UpdateState.Newer(appTag,UpdateState.Current) || suffix!="Potok.exe"))
            throw new InvalidDataException("Проверьте источник и версию обновления.");
        string endpoint=appTag==null?"latest":"tags/"+appTag;
        Asset asset;
        using (var res=await http.GetAsync("https://api.github.com/repos/"+repo+"/releases/"+endpoint,token).ConfigureAwait(false)) {
            res.EnsureSuccessStatusCode();
            var release=new JavaScriptSerializer().Deserialize<Release>(await res.Content.ReadAsStringAsync().ConfigureAwait(false));
            if(appTag!=null && (release==null || release.tag_name!=appTag || release.draft || release.prerelease))
                throw new InvalidDataException("Требуется стабильный выпуск выбранной версии.");
            asset=release.assets.FirstOrDefault(x=>suffix.StartsWith("-") ? x.name.EndsWith(suffix,StringComparison.Ordinal) : x.name==suffix);
        }
        if (asset==null || asset.size<=0 || asset.size>400000000 || String.IsNullOrEmpty(asset.digest) ||
            !asset.browser_download_url.StartsWith("https://github.com/"+repo+"/releases/download/",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Нет подходящего выпуска с контрольной суммой для "+files[0]+".");
        if(appTag!=null && (asset.browser_download_url!="https://github.com/"+repo+"/releases/download/"+appTag+"/Potok.exe" ||
            asset.size>32000000)) throw new InvalidDataException("Файл не соответствует выбранному выпуску.");
        string stage=Path.Combine(destination,Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        string archive=Path.Combine(stage,"package");
        try {
            using (var res=await http.GetAsync(asset.browser_download_url,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false)) {
                res.EnsureSuccessStatusCode();
                using (var src=await res.Content.ReadAsStreamAsync().ConfigureAwait(false))
                using (var dest=File.Create(archive))
                using (token.Register(()=>src.Dispose())) {
                    byte[] data=new byte[81920];
                    int n; long last=-1;
                    while ((n=await src.ReadAsync(data,0,data.Length,token).ConfigureAwait(false))>0) {
                        dest.Write(data,0,n);
                        if (dest.Length>asset.size) throw new InvalidDataException("Превышен размер файла.");
                        long pct=100L*dest.Length/asset.size;
                        if (last!=pct) { if(percent!=null)percent.Report((int)pct);progress.Report("Загрузка "+files[0]+"   "+pct+"%"); last=pct; }
                    }
                    if (dest.Length!=asset.size) throw new InvalidDataException("Файл загрузился не полностью.");
                }
            }
            progress.Report("Проверяем SHA-256 и сохраняем "+files[0]+"…");
            using (var sha=SHA256.Create())
            using (var stream=File.OpenRead(archive)) {
                string hash=BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","");
                if (!String.Equals(asset.digest,"sha256:"+hash,StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Ошибка проверки SHA-256.");
            }
            if(appTag!=null && (UpdateState.Number(FileVersionInfo.GetVersionInfo(archive).FileVersion)!=UpdateState.Number(appTag) ||
                UpdateState.Number(System.Reflection.AssemblyName.GetAssemblyName(archive).Version.ToString())!=UpdateState.Number(appTag)))
                throw new InvalidDataException("Версия файла отличается от версии выпуска.");
            if (suffix.EndsWith(".zip")) {
                using (var zip=ZipFile.OpenRead(archive)) {
                    foreach (string name in files) {
                        var entry=zip.Entries.Single(e=>e.Name==name);
                        if (entry.Length>500000000) throw new InvalidDataException();
                        entry.ExtractToFile(Path.Combine(stage,name));
                    }
                }
            } else File.Move(archive,Path.Combine(stage,files[0]));
            token.ThrowIfCancellationRequested();
            foreach (string name in files) {
                string from=Path.Combine(stage,name),to=Path.Combine(destination,name);
                if(replaceApp) {
                    if((File.GetAttributes(to)&FileAttributes.ReparsePoint)!=0 ||
                        UpdateState.Number(FileVersionInfo.GetVersionInfo(to).FileVersion)!=UpdateState.Number(UpdateState.Current))
                        throw new InvalidDataException("Установленная версия уже изменилась.");
                    File.Replace(from,to,null);
                } else if (File.Exists(to)) File.Replace(from,to,null);
                else File.Move(from,to);
            }
            return asset.digest;
        } finally {
            try {Directory.Delete(stage,true);} catch(IOException){} catch(UnauthorizedAccessException){}
        }
    }
}
}
