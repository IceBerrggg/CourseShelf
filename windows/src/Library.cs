using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Net.Http;
using System.Web;

namespace CourseShelf {
    class Folder {
        public string root, course, chapter, phase="", lesson="", media="";
        public string Dir { get { return Path.Combine(root,course,phase,chapter); } }
        public Folder(string r,string c,string phaseName,string chapterName,string title,string kind):this(r,c,chapterName) {
            phase=Clean(phaseName,"其他课程",36);
            lesson=Clean(title,"",90);
            media=kind??"";
            if(!Regex.IsMatch(lesson,@"^[0-9]{2,}\.\s+\S"))throw new IOException("课时编号格式不符。");
            if(Dir.Length>190)throw new IOException("课程路径过长，请选择更短的保存位置。");
        }
        public Folder(string r, string c, string h) {
            root=Path.GetFullPath(r);
            course=Clean(c,"未命名课程",48);
            chapter=Clean(h,"未分章节",45);
            if(Dir.Length>190) throw new IOException("路径过长，请缩短课程名或选择更短的保存位置。");
        }
        public static string Clean(string value,string fallback,int limit) {
            string x=Regex.Replace(value??"", @"[\p{Cc}\p{Cf}<>:""/\\|?*]+"," ");
            x=Regex.Replace(x,@"\s+"," ").Trim(' ','.');
            if(x.Length>limit) x=x.Substring(0,limit).TrimEnd(' ','.');
            if(x.Length>0 && char.IsHighSurrogate(x[x.Length-1])) x=x.Substring(0,x.Length-1);
            if(x=="") return fallback;
            if(Regex.IsMatch(x,@"^(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|COM[0-9¹²³]|LPT[0-9¹²³]) *(?:\.|$)",RegexOptions.IgnoreCase)) x="_"+x;
            return x;
        }
        public static string TypeOf(string file) {
            string ext=Path.GetExtension(file).ToLowerInvariant();
            if(Regex.IsMatch(ext,@"^\.(mp4|m4v|mov|avi|flv|webm|mkv|wmv|mpg|mpeg)$")) return "视频";
            if(Regex.IsMatch(ext,@"^\.(pdf|docx?|xlsx?|pptx?|txt|md|rtf|csv|epub|odt|ods|odp|wps|et|dps)$")) return "文档";
            if(Regex.IsMatch(ext,@"^\.(zip|rar|7z|png|jpe?g|webp|gif|mp3|wav|m4a|aac|flac|ogg)$")) return "附件";
            throw new IOException("不支持此文件类型，请选择视频、文档、图片、音频或压缩包。");
        }
        public static string NormalizeFile(string name,string mime) {
            name=Clean(name,"资料",220);
            try { TypeOf(name); } catch(IOException) {
                string ext;
                switch((mime??"").Split(';')[0].ToLowerInvariant()) {
                    case "application/pdf":ext=".pdf";break;
                    case "application/vnd.ms-powerpoint":ext=".ppt";break;
                    case "video/mp4":ext=".mp4";break;
                    case "video/webm":ext=".webm";break;
                    case "application/zip":ext=".zip";break;
                    case "application/vnd.openxmlformats-officedocument.wordprocessingml.document":ext=".docx";break;
                    case "application/vnd.openxmlformats-officedocument.presentationml.presentation":ext=".pptx";break;
                    case "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet":ext=".xlsx";break;
                    default:throw;
                }
                name+=ext;
            }
            return name;
        }
        public string Stage() {
            Directory.CreateDirectory(Dir);
            return Path.Combine(Dir,".part-"+Guid.NewGuid().ToString("N")+".tmp");
        }
        public static void Discard(string path) {
            if(path==null)return;
            try { File.Delete(path); } catch(IOException) {} catch(UnauthorizedAccessException) {}
        }
        internal static void Verify(string path,string name) {
            byte[] b=new byte[1024];
            int n;
            using(var s=File.OpenRead(path)) n=s.Read(b,0,b.Length);
            string head=Encoding.ASCII.GetString(b,0,n);
            string ext=Path.GetExtension(name).ToLowerInvariant();
            bool invalid=n==0 || head.StartsWith("MZ") || Regex.IsMatch(head,@"^(?:\?{3})?\s*(?:<!doctype\s+html|<html|<head|<body|<script|<\?xml|#EXTM3U)",RegexOptions.IgnoreCase);
            switch(ext) {
                case ".pdf":invalid|=!head.Contains("%PDF-");break;
                case ".ppt":invalid|=n<8||b[0]!=208||b[1]!=207||b[2]!=17||b[3]!=224;break;
                case ".mp4":case ".mov":case ".m4v":case ".m4a":
                    invalid|=n<12 || !Regex.IsMatch(head.Substring(4,Math.Min(4,n-4)),@"^(ftyp|moov|mdat|wide|free|skip)$");break;
                case ".zip":case ".epub":case ".pptx":case ".xlsx":case ".docx":case ".odt":case ".ods":case ".odp":
                    invalid|=!head.StartsWith("PK");break;
                case ".mkv":case ".webm":invalid|=n<4 || b[0]!=26 || b[1]!=69 || b[2]!=223 || b[3]!=163;break;
            }
            if(invalid)throw new IOException("文件为空或内容与格式不符。请检查登录状态，尝试网页原有下载按钮。");
        }
        public class Result { public string path; public bool duplicate; }
        public string LessonName(string ext) {
            return lesson.EndsWith(ext,StringComparison.OrdinalIgnoreCase)?lesson:lesson+ext;
        }
        public string VideoName(string title){
            return lesson!=""?LessonName(".mp4"):Clean(title,"课程视频",90)+".mp4";
        }
        public string Target(string name,bool bookmark=false) {
            string dir=Path.Combine(Dir,bookmark?"课程入口":TypeOf(name));
            string ext=bookmark?".url":Path.GetExtension(name).ToLowerInvariant();
            string stem=Clean(Path.GetFileNameWithoutExtension(name),"资料",Math.Min(96,235-dir.Length-ext.Length));
            return Path.Combine(dir,stem+ext);
        }
        public bool ExistingLesson(){
            if(lesson=="")return false;
            var ext=media=="视频"?".mp4":Path.GetExtension(lesson).ToLowerInvariant();
            return (media=="视频"||media=="文档"&&Regex.IsMatch(ext,@"^\.(pdf|pptx?)$")) &&
                File.Exists(Target(LessonName(ext)));
        }
        public Result Commit(string stage,string name,bool bookmark=false) {
            if(!bookmark)Verify(stage,name);
            string target=Target(name,bookmark);
            string dir=Path.GetDirectoryName(target);
            Directory.CreateDirectory(dir);
            try {
                File.Move(stage,target);
                return new Result {path=target};
            } catch(IOException) {
                if(!File.Exists(target))throw;
                Discard(stage);
                return new Result {path=target,duplicate=true};
            }
        }
        public static Uri WebUrl(string value) {
            Uri u;
            if(!Uri.TryCreate(value,UriKind.Absolute,out u) || (u.Scheme!="https" && u.Scheme!="http") || u.UserInfo.Length!=0 || u.Host=="")
                throw new IOException("请使用完整的 http 或 https 网页地址。");
            return u;
        }
        public static string BookmarkUrl(string raw) {
            var u=WebUrl(raw);
            string v=u.GetLeftPart(UriPartial.Path);
            var q=HttpUtility.ParseQueryString(u.Query);
            var safe=new List<string>();
            foreach(string key in q.AllKeys)
                if(key!=null && Regex.IsMatch(key,@"^(?:id|(?:app|resource|course|column|lesson|chapter|product|shop|goods|content|class|video|term)_?id|resource_?type|type)$",RegexOptions.IgnoreCase))
                    safe.Add(Uri.EscapeDataString(key)+"="+Uri.EscapeDataString(q[key]??""));
            if(safe.Count>0)v+="?"+string.Join("&",safe);
            if(u.Fragment.StartsWith("#/") || u.Fragment.StartsWith("#!/"))v+=u.Fragment.Split('?','&')[0];
            return v;
        }
        [System.Runtime.InteropServices.DllImport("kernel32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode,SetLastError=true)]
        static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFile(string name,uint access,uint share,IntPtr security,uint mode,uint flags,IntPtr template);
        static void MarkInternetFile(string path) {
            // NTFS alternate data stream, as used by Windows for Internet downloads.
            using(var h=CreateFile(path+":Zone.Identifier",0x40000000,0,IntPtr.Zero,2,128,IntPtr.Zero)){
                if(h.IsInvalid)return; // A FAT/exFAT destination lacks alternate data streams.
                using(var f=new FileStream(h,FileAccess.Write)){
                    var bytes=Encoding.ASCII.GetBytes("[ZoneTransfer]\r\nZoneId=3\r\n");
                    f.Write(bytes,0,bytes.Length);
                }
            }
        }
        static readonly HttpClient http = new HttpClient(new HttpClientHandler {UseCookies=false,UseDefaultCredentials=false}) { Timeout=TimeSpan.FromMinutes(2) };
        public static async Task Copy(Stream input,string stage,long? total,Action<long,long?> report,CancellationToken ct) {
            using(var output=new FileStream(stage,FileMode.CreateNew,FileAccess.Write,FileShare.None,131072,true)){
                byte[] buf=new byte[131072];
                long read=0;
                var tick=System.Diagnostics.Stopwatch.StartNew();
                using(ct.Register(()=>input.Dispose())){
                    int count;
                    while((count=await input.ReadAsync(buf,0,buf.Length,ct).ConfigureAwait(false))>0){
                        await output.WriteAsync(buf,0,count,ct).ConfigureAwait(false);
                        read+=count;
                        if(tick.ElapsedMilliseconds>300){report(read,total);tick.Restart();}
                    }
                }
                ct.ThrowIfCancellationRequested();
                if(total.HasValue && total.Value!=read)throw new IOException("下载不完整，请重试。");
            }
        }
        public static async Task<string> Fetch(string url,string name,string stage,Action<long,long?> report,CancellationToken ct) {
            var uri=WebUrl(url);
            using(var response=await http.GetAsync(uri,HttpCompletionOption.ResponseHeadersRead,ct)){
                if(!response.IsSuccessStatusCode)throw new IOException("链接返回 "+(int)response.StatusCode+"。请在原网页点击下载。");
                var headers=response.Content.Headers;
                string mime=headers.ContentType==null?"":headers.ContentType.MediaType;
                if(mime=="text/html" || mime=="application/json")throw new IOException("返回了网页，请登录后在原网页点击下载。");
                name=NormalizeFile(name,mime);
                using(var input=await response.Content.ReadAsStreamAsync())
                    await Copy(input,stage,headers.ContentLength,report,ct);
                MarkInternetFile(stage);
                return name;
            }
        }
    }
}
