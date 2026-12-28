using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Globalization;
using System.Collections.Generic;
using System.Linq;

namespace CourseShelf {
    class RecorderState {
        public string error {get;set;}
        public string phase {get;set;}
        public string chunk {get;set;}
        public bool more {get;set;}
        public bool ended {get;set;}
        public bool done {get;set;}
        public string codec {get;set;}
        public int frames {get;set;}
        public int dropped {get;set;}
        public int width {get;set;}
        public int height {get;set;}
        public double position {get;set;}
        public double duration {get;set;}
    }
    partial class Desk {
        bool realTime;
        int speed=4;
        // Remember only finished, checked recordings. Never skip a partial file.
        string IndexPath(Folder f){
            using(var sha=System.Security.Cryptography.SHA256.Create()){
                var bytes=System.Text.Encoding.UTF8.GetBytes(Path.Combine(f.Dir,f.lesson));
                return Path.Combine(dataDir,quality?"Completed30":"Completed",BitConverter.ToString(sha.ComputeHash(bytes))+".txt");
            }
        }
        void IndexVideo(Folder f,string path){
            try{
                string index=IndexPath(f);
                Directory.CreateDirectory(Path.GetDirectoryName(index));
                var info=new FileInfo(path);
                File.WriteAllLines(index,new[]{info.Name,info.Length.ToString(),info.LastWriteTimeUtc.Ticks.ToString()});
            }catch(IOException){}catch(UnauthorizedAccessException){}
        }
        bool AlreadyRecorded(Folder f){
            try{
                string index=IndexPath(f);
                if(!File.Exists(index))return false;
                string[] lines=File.ReadAllLines(index);
                if(lines.Length!=3||!lines[0].EndsWith(".mp4")||lines[0]!=Path.GetFileName(lines[0]))return false;
                var info=new FileInfo(Path.Combine(f.Dir,"视频",lines[0]));
                return info.Exists&&info.Length.ToString()==lines[1]&&info.LastWriteTimeUtc.Ticks.ToString()==lines[2];
            }catch(IOException){return false;}catch(UnauthorizedAccessException){return false;}
        }
        static string ClockText(double sec){return TimeSpan.FromSeconds(Math.Max(0,sec)).ToString(@"hh\:mm\:ss");}
        async Task<RecorderState> Recorder(string id,string action,int seconds=0){
            int offset=0;
#if TEST
            if(seconds>0&&Environment.GetCommandLineArgs().Contains("--video-check"))offset=2700;
#endif
            var command=json.Serialize(new{id,action,seconds,offset,speed});
            string data=await Web.ExecuteScriptAsync(Resource("record.js")+"("+command+")");
            var state=json.Deserialize<RecorderState>(data);
            if(state==null)throw new IOException("无法读取播放器状态。");
            if(!String.IsNullOrEmpty(state.error))throw new IOException(state.error);
            return state;
        }
        async Task<string> RecordPlayback(Folder dest,string title,int seconds=0){
            Video.CheckTools();
            string key=Guid.NewGuid().ToString("N"),original=Web.Source;
            int id=++sequence;
            string name=dest.VideoName(title);
            string stage=dest.Stage(),output=dest.Stage();
            bool stopping=false;
            var ct=run.Token;
            var stall=Stopwatch.StartNew();
            var progress=Stopwatch.StartNew();
            double last=-1;
            long bytes=0;
            Update(id,name,"正在连接网页播放器",null,false);
            try{
                RecorderState snap=await Recorder(key,"start",seconds);
                using(var file=new FileStream(stage,FileMode.CreateNew,FileAccess.Write,FileShare.Read,262144,true)){
                    while(true){
                        if(Web.Source!=original)throw new IOException("页面发生跳转，录制中断。");
                        bool halt=ct.IsCancellationRequested&&!stopping;
                        if(halt){stopping=true;stall.Restart();}
                        snap=await Recorder(key,halt?"stop":"poll");
                        if(!String.IsNullOrEmpty(snap.chunk)){
                            byte[] b=Convert.FromBase64String(snap.chunk);
                            await file.WriteAsync(b,0,b.Length);bytes+=b.Length;
                        }
                        if(snap.position>last){last=snap.position;stall.Restart();}
                        if(stall.Elapsed.TotalSeconds>(stopping?12:70))throw new IOException("播放器长时间没有进度，录制中断。");
                        if(progress.ElapsedMilliseconds>=700){
                            var msg=speed+"× "+snap.phase+" · "+ClockText(snap.position)+" / "+ClockText(snap.duration)+" · "+(bytes/1048576.0).ToString("F1")+" MB";
                            Update(id,name,msg,snap.duration>0?(int?)(100*snap.position/snap.duration):null,false);
                            string eta=snap.duration>snap.position&&snap.position>0?" · 预计还需 "+ClockText((snap.duration-snap.position)/speed):"";
                            NotifyRun(name+" · "+msg+eta);
                            progress.Restart();
#if TEST
                            if(seconds>0)Log(msg);
#endif
                        }
                        if(snap.ended)break;
                        if(!snap.more)await Task.Delay(185);
                    }
                }
                if(!snap.done&&!stopping)throw new IOException("没有录到视频结尾，未作为完整视频归档。");
                if(batch!=null)ct.ThrowIfCancellationRequested();
                if(stopping&&snap.position<3)throw new OperationCanceledException();
                if(bytes<4096)throw new IOException("录制数据不足，未生成视频。");
                if(!snap.done)name=Path.GetFileNameWithoutExtension(name)+"（未录完）.mp4";
                NotifyRun("正在生成和校验 MP4 · "+name);
                Update(id,name,"合并音视频并校验时长",null,false);
                var expected=seconds>0||!snap.done?snap.position:snap.duration;
                await Task.Run(()=>Video.FinalizeRecording(stage,output,expected,speed,stopping?CancellationToken.None:ct));
                var result=await Task.Run(()=>dest.Commit(output,name));
                if(result.duplicate)throw new ExistingFile();
                saved[id]=result.path;Remember(dest);
                if(snap.done&&seconds==0&&dest.lesson!="")IndexVideo(dest,result.path);
                Update(id,Path.GetFileName(result.path),snap.done?"已保存 MP4":"已保留录制片段",100,false,true);
                if(!snap.done){Note("录制中断，保留片段 "+Path.GetFileName(result.path),true);throw new OperationCanceledException();}
                return result.path;
            }catch(Exception ex){
                if(!saved.ContainsKey(id))Fail(id,name,null,ct.IsCancellationRequested?"已停止":ex.Message);
                throw;
            }finally{
                Folder.Discard(stage);Folder.Discard(output);
                if(Web.Source==original)CloseRecording(key);
            }
        }
        async void CloseRecording(string key){try{await Recorder(key,"close");}catch{}}
        async Task SinglePlayback(){
            if(!SameStore(Web.Source)||RootPage())throw new IOException("请先进入这门课的视频播放页。");
            if(run!=null||jobs.Count!=0||printing)throw new IOException("请先结束其他任务。");
            if(String.IsNullOrWhiteSpace(state.course)){state.course=CourseName;Settings();}
            Folder f=Current();
            string title=Web.DocumentTitle;
            reportFile=null;visited=skipped=0;discovered=1;issues=0;fileCount=0;
            run=new CancellationTokenSource();
            bool wasMuted=Web.IsMuted;
            Web.IsMuted=true;
            string summary="已停止";
            try{
                var page=version;
                var info=json.Deserialize<PageInfo>(await Web.ExecuteScriptAsync(Resource("scan.js")));
                run.Token.ThrowIfCancellationRequested();
                if(page!=version||title!=Web.DocumentTitle)throw new IOException("页面已切换。");
                string path=null;
                var videos=info==null||info.rows==null?new Link[0]:info.rows.Where(l=>l.player).ToArray();
                if(videos.Length==1){
                    saveMethod="原件下载";
                    NotifyRun("正在下载网页视频原件 · "+title);
                    try{path=await FileLink(f,videos[0]);}
                    catch(IOException){CheckLesson(page,title);}
                    catch(System.Net.Http.HttpRequestException){CheckLesson(page,title);}
                }
                if(path==null)path=await SavePlayback(f,title);
                visited=fileCount=1;summary=saveMethod+" · 已保存 "+Path.GetFileName(path);
            }catch(ExistingFile ex){visited=skipped=1;summary=ex.Message;}
            catch(OperationCanceledException){}
            catch(Exception ex){summary=ex.Message;}
            finally{Web.IsMuted=wasMuted;run.Dispose();run=null;NotifyRun(summary);}
        }
    }
}
