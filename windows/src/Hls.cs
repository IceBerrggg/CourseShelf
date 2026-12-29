using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Linq;
using System.Globalization;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;

namespace CourseShelf {
    // Only finite, unencrypted media playlists with complete, same-origin TS segments.
    sealed class Vod {
        public readonly List<Uri> parts=new List<Uri>();
        public double seconds;
        public bool explicitClear;
        // RFC 8216 §4.3.2.4: NONE permits no other attributes. It never
        // cancels protection on earlier segments or on other candidates.
        const string ClearTag="#EXT-X-KEY:METHOD=NONE";
        static bool CheckDeclarations(string[] lines){
            bool clear=false;
            foreach(string line in lines){
                if(line==ClearTag){clear=true;continue;}
                bool session=line.StartsWith("#EXT-X-SESSION-KEY",StringComparison.OrdinalIgnoreCase);
                if(!session&&!line.StartsWith("#EXT-X-KEY",StringComparison.OrdinalIgnoreCase))continue;
                // Only describe known declarations. Never return URLs or arbitrary tag data.
                string tag=session?"会话密钥":"分片密钥";
                string prefix=session?"#EXT-X-SESSION-KEY:METHOD=":"#EXT-X-KEY:METHOD=";
                foreach(string method in new[]{"AES-128","SAMPLE-AES","SAMPLE-AES-CTR"}){
                    if(line==prefix+method||line.StartsWith(prefix+method+",",StringComparison.Ordinal))
                        throw new UnauthorizedAccessException("候选播放列表声明"+tag+"方法 "+method+"，已跳过。");
                }
                throw new UnauthorizedAccessException("候选播放列表含"+tag+"标签，无法确认全部分片为明文，已跳过。");
            }
            return clear;
        }
        public static Vod Parse(Uri source,string body){
            var lines=body.TrimStart('\uFEFF').Split('\n').Select(x=>x.Trim()).ToArray();
            bool clear=CheckDeclarations(lines);
            var result=ParseMedia(source,lines);
            if(clear){
                if(result==null)throw new UnauthorizedAccessException("列表声明 METHOD=NONE，但不是支持的完整点播列表，已跳过。");
                result.explicitClear=true;
            }
            return result;
        }
        static Vod ParseMedia(Uri source,string[] lines){
            if(lines.Length<2||lines[0]!="#EXTM3U")return null;
            var vod=new Vod();
            bool pending=false,end=false;
            foreach(string line in lines.Skip(1)){
                if(line.Length==0)continue;
                if(end)return null;
                if(line==ClearTag)continue;
                if(line=="#EXT-X-ENDLIST"){end=true;continue;}
                if(line.StartsWith("#EXTINF:")){
                    double length;
                    if(pending||!double.TryParse(line.Substring(8).Split(',')[0],NumberStyles.AllowDecimalPoint,
                        CultureInfo.InvariantCulture,out length)||!(length>0&&length<=300))return null;
                    vod.seconds+=length;
                    pending=true;continue;
                }
                if(line.StartsWith("#")){
                    if(line.StartsWith("#EXT")&&!line.StartsWith("#EXT-X-VERSION:")&&!line.StartsWith("#EXT-X-TARGETDURATION:")
                        &&!line.StartsWith("#EXT-X-MEDIA-SEQUENCE:")&&line!="#EXT-X-PLAYLIST-TYPE:VOD"
                        &&line!="#EXT-X-INDEPENDENT-SEGMENTS"&&!line.StartsWith("#EXT-X-PROGRAM-DATE-TIME:")&&!line.StartsWith("#EXT-X-ALLOW-CACHE:"))return null;
                    continue;
                }
                Uri url;
                if(!pending||vod.parts.Count>=30000||!Uri.TryCreate(source,line,out url)
                    ||url.UserInfo!=""||url.Fragment!=""||url.GetLeftPart(UriPartial.Authority)!=source.GetLeftPart(UriPartial.Authority))return null;
                vod.parts.Add(url);pending=false;
            }
            return end&&!pending&&vod.parts.Count>0?vod:null;
        }

        static HttpClient Client(){
            return new HttpClient(new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false,UseDefaultCredentials=false,
                AutomaticDecompression=DecompressionMethods.GZip|DecompressionMethods.Deflate}){
                Timeout=TimeSpan.FromSeconds(45),MaxResponseContentBufferSize=24*1024*1024
            };
        }
        static async Task<byte[]> Fetch(HttpClient client,Uri url,CancellationToken ct){
            for(int attempt=0;attempt<3;attempt++){
                if(attempt!=0)await Task.Delay(500*attempt,ct);
                try{
                    using(var response=await client.GetAsync(url,ct)){
                        int status=(int)response.StatusCode;
                        if(status==408||status>=500)continue;
                        if(status!=200)throw new IOException("分片请求未获准或链接已过期，请重新打开课时。");
                        byte[] data=await response.Content.ReadAsByteArrayAsync();
                        if(data.Length<564||data.Length%188!=0||data[0]!=71||data[188]!=71||data[376]!=71)
                            throw new IOException("分片不是完整的标准 TS 视频。");
                        return data;
                    }
                }catch(HttpRequestException){ct.ThrowIfCancellationRequested();}
                catch(OperationCanceledException){ct.ThrowIfCancellationRequested();}
            }
            throw new IOException("分片下载连续三次失败，请检查网络。");
        }
        public async Task Download(string path,Action<int,long> progress,CancellationToken ct){
            const int width=6;
            var point=ServicePointManager.FindServicePoint(parts[0]);
            point.ConnectionLimit=Math.Max(point.ConnectionLimit,width);
            using(var client=Client())
            using(var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None,262144,true)){
                for(int i=0;i<parts.Count;i+=width){
                    ct.ThrowIfCancellationRequested();
                    var batch=await Task.WhenAll(parts.Skip(i).Take(width).Select(url=>Fetch(client,url,ct)));
                    foreach(var bytes in batch)await output.WriteAsync(bytes,0,bytes.Length,ct);
                    progress(i+batch.Length,output.Position);
                }
            }
        }
    }

    partial class Desk {
        readonly Dictionary<Uri,Task<string>> hlsSources=new Dictionary<Uri,Task<string>>();
        sealed class SourceInfo {
            public string url {get;set;}
            public string transport {get;set;}
            public bool plain {get;set;}
            public bool pending {get;set;}
        }
        sealed class PlayerInfo {
            public string title {get;set;}
            public SourceInfo[] items {get;set;}
        }
        string saveMethod,playlistStatus,playerTitle;
        async Task<PlayerInfo> PlayerSources(){
            var raw=await Web.ExecuteScriptAsync("window.__courseShelfPlaylists?.()");
            var info=json.Deserialize<PlayerInfo>(raw)??new PlayerInfo();
            if(info.items==null)info.items=new SourceInfo[0];
            return info;
        }
        void PlaylistStatus(string message){
            playlistStatus=message;
            Send(new{kind="playlist",msg=message});
        }
        void ObservePlaylist(object sender,CoreWebView2WebResourceResponseReceivedEventArgs e){
            Uri url;
            if(!SameStore(Web.Source)||RootPage()||e.Request.Method!="GET"||e.Response.StatusCode!=200
                ||!Uri.TryCreate(e.Request.Uri,UriKind.Absolute,out url)||url.UserInfo!="")return;
            if(url.Scheme!="https"||url.IsLoopback||!url.IsDefaultPort||url.HostNameType!=UriHostNameType.Dns){
#if TEST
                if(!url.IsLoopback||!SameStore(url.AbsoluteUri))return;
#else
                return;
#endif
            }
            if(url.PathAndQuery.IndexOf(".m3u8",StringComparison.OrdinalIgnoreCase)<0){
                var headers=e.Response.Headers;
                if(!headers.Contains("Content-Type")||headers.GetHeader("Content-Type").IndexOf("mpegurl",StringComparison.OrdinalIgnoreCase)<0)return;
            }
            if(!hlsSources.ContainsKey(url)&&hlsSources.Count>=8)hlsSources.Remove(hlsSources.Keys.First());
            hlsSources[url]=ReadPlaylist(e.Response);
            PlaylistStatus("已发现 "+hlsSources.Count+" 个播放列表地址，保存时校验内容");
        }
        // Use the response already delivered to this page. No second request or cookies.
        static async Task<string> ReadPlaylist(CoreWebView2WebResourceResponseView response){
            try{
                using(var stream=await response.GetContentAsync()){
                    if(stream==null)return "";
                    using(var buffer=new MemoryStream()){
                        byte[] block=new byte[65536];
                        int count;
                        while((count=stream.Read(block,0,block.Length))>0){
                            if(buffer.Length+count>8388608)return "";
                            buffer.Write(block,0,count);
                        }
                        return Encoding.UTF8.GetString(buffer.GetBuffer(),0,(int)buffer.Length);
                    }
                }
            }catch(IOException){return "";}
            catch(System.Runtime.InteropServices.COMException){return "";}
            catch(InvalidOperationException){return "";}
        }
        void CheckLesson(int page,string title){
            run.Token.ThrowIfCancellationRequested();
            if(page!=version||loading||Web.DocumentTitle!=title||!SameStore(Web.Source)||RootPage())
                throw new InvalidOperationException("课时页面已切换，已停止保存。");
        }
        async Task<Vod> FindVod(int page,string title){
            double duration=0;
            var ct=run.Token;
            for(int n=0;n<50&&loading;n++)await Task.Delay(150,ct);
            playerTitle=null;
            PlayerInfo info=null;
            int settled=0,previous=-1;
            for(int n=0;n<32;n++){
                CheckLesson(page,title);
                duration=(await Recorder("vod",n==2?"prepare":"inspect")).duration;
                info=await PlayerSources();
                CheckLesson(page,title);
                int total=hlsSources.Count+info.items.Length;
                bool pending=info.items.Any(x=>x.pending)||hlsSources.Values.Any(t=>!t.IsCompleted);
                settled=duration>0&&!pending&&total==previous?settled+1:0;
                previous=total;
                // Allow a master playlist or early player request to be followed by the media list.
                if(settled>=(total>0?3:6))break;
                await Task.Delay(250,ct);
            }
            CheckLesson(page,title);
            playerTitle=info.title;
            if(duration<=0){
                PlaylistStatus("播放器尚未提供时长，无法核对视频");
                return null;
            }
            var candidates=new Dictionary<Uri,string>();
            var transports=new Dictionary<Uri,string>();
            foreach(var entry in hlsSources.ToArray()){
                candidates[entry.Key]=entry.Value.Status==TaskStatus.RanToCompletion?entry.Value.Result:"";
                transports[entry.Key]="网页";
            }
            foreach(var item in info.items){
                Uri uri;
                if(!Uri.TryCreate(item.url,UriKind.Absolute,out uri)||uri.UserInfo!="")continue;
                // Only accept CDN locations independently observed by WebView2 or the current store.
                if(!candidates.ContainsKey(uri)&&!SameStore(item.url))continue;
                string via=item.transport=="XHR"?"XHR":"Fetch";
                if(item.plain){
                    string raw=await Web.ExecuteScriptAsync("window.__courseShelfPlaylists?.("+json.Serialize(item.url)+")");
                    CheckLesson(page,title);
                    string body=json.Deserialize<string>(raw);
                    if(!String.IsNullOrEmpty(body)){
                        // A protection marker on either copy must prevent a download.
                        if(candidates.ContainsKey(uri))Vod.Parse(uri,candidates[uri]);
                        candidates[uri]=body;
                    }
                }
                if(!candidates.ContainsKey(uri))candidates[uri]="";
                transports[uri]=via;
            }
            Vod selected=null;
            string method="";
            int standard=0,valid=0;
            bool sawClearTag=false;
            foreach(var entry in candidates){
                string body=entry.Value;
                if(body.TrimStart('\uFEFF').StartsWith("#EXTM3U"))standard++;
                var list=Vod.Parse(entry.Key,body);
                if(list==null)continue;
                sawClearTag|=list.explicitClear;
                valid++;
                if(Math.Abs(list.seconds-duration)>Math.Max(1.5,duration*.002))continue;
                selected=list;method=transports[entry.Key];
            }
            string viaText=String.Join(" / ",transports.Values.Distinct());
            string message=candidates.Count==0?"未发现 M3U8 地址":viaText+" · "+candidates.Count+" 个地址 · "+
                (standard==0?"未读到标准 M3U8 内容":valid==0?"没有完整的 TS 点播列表":"列表时长不匹配");
            if(selected!=null)message=method+" · 已匹配 "+selected.parts.Count+" 个视频分片"+(selected.explicitClear?" · METHOD=NONE":"");
            if(sawClearTag&&selected==null)throw new UnauthorizedAccessException("列表声明 METHOD=NONE，但无法匹配当前课时时长，已跳过。");
            PlaylistStatus(message);
#if TEST
            Log("Player "+duration+" s, Fetch "+info.items.Count(x=>x.transport=="Fetch")+
                ", XHR "+info.items.Count(x=>x.transport=="XHR")+", plain "+info.items.Count(x=>x.plain)+" / "+message);
#endif
            CheckLesson(page,title);
            return selected;
        }
        async Task<string> SavePlayback(Folder dest,string title){
            Video.CheckTools();
            int page=version;
            string actual=Web.DocumentTitle;
            NotifyRun("正在检查当前课时的高速下载方式 · "+title);
            Vod list;
            try{list=await FindVod(page,actual);}
            catch(UnauthorizedAccessException e){PlaylistStatus(e.Message);throw;}
            if(dest.lesson==""&&!String.IsNullOrWhiteSpace(playerTitle))title=playerTitle;
            if(File.Exists(dest.Target(dest.VideoName(title))))throw new ExistingFile();
            if(list!=null){
                saveMethod="HLS 高速下载"+(list.explicitClear?" · METHOD=NONE":"");
                try{return await SaveVod(dest,title,list,page,actual);}
                catch(IOException ex){
                    CheckLesson(page,actual);
                    if(!realTime||list.explicitClear)throw;
                    Note("  高速下载未完成，改用回放采集 · "+ex.Message);
                }
            }
            if(list==null)Note("  "+playlistStatus);
            if(!realTime)throw new IOException(playlistStatus+"，已关闭备用录制。");
            CheckLesson(page,actual);
            if(quality)return await ParallelPlayback(dest,title,page,actual);
            saveMethod=speed+"× 采集";
            NotifyRun("高速下载不可用，改用 "+saveMethod+" · "+title);
            return await RecordPlayback(dest,title);
        }
        async Task<string> SaveVod(Folder dest,string title,Vod list,int page,string actual){
            string name=dest.VideoName(title),stage=dest.Stage(),output=dest.Stage();
            var ct=run.Token;
            int id=++sequence;
            Update(id,name,"HLS · 正在并发下载",0,false);
            var watch=System.Diagnostics.Stopwatch.StartNew();
            try{
                await list.Download(stage,(count,size)=>{
                    CheckLesson(page,actual);
                    string msg="HLS · "+count+" / "+list.parts.Count+" 片 · "+(size/1048576.0/Math.Max(.1,watch.Elapsed.TotalSeconds)).ToString("F1")+" MB/s";
                    Update(id,name,msg,98*count/list.parts.Count,false);
                    NotifyRun(name+" · "+msg);
                },ct);
                NotifyRun("正在合并分片并校验 MP4 · "+name);
                Update(id,name,"无损封装并校验音视频时长",99,false);
                await Task.Run(()=>Video.RemuxTs(stage,output,list.seconds,ct));
                if(quality){
                    Folder.Discard(stage);
                    Update(id,name,"正在核对 30 fps，保留原音轨",99,false);
                    string nextFile=await Task.Run(()=>Video.File30(dest,output,ct));
                    if(nextFile!=output){Folder.Discard(output);output=nextFile;}
                }
                CheckLesson(page,actual);
                var player=await Recorder("vod","inspect");
                CheckLesson(page,actual);
                if(Math.Abs(player.duration-list.seconds)>Math.Max(1.5,list.seconds*.002))throw new InvalidOperationException("播放器内容已变化，未归档。");
                var result=await Task.Run(()=>dest.Commit(output,name));
                if(result.duplicate)throw new ExistingFile();
                saved[id]=result.path;Remember(dest);
                if(dest.lesson!="")IndexVideo(dest,result.path);
                Update(id,Path.GetFileName(result.path),"已高速保存 MP4",100,false,true);
                return result.path;
            }catch(Exception ex){
                Fail(id,name,null,ct.IsCancellationRequested?"已停止":ex.Message);
                throw;
            }finally{Folder.Discard(stage);Folder.Discard(output);}
        }
    }
}
