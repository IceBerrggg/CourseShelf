using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace CourseShelf {
    partial class Desk {
        bool quality=true;
        int lanes=Math.Min(8,Math.Max(2,Environment.ProcessorCount/3));
        string captureCode;
        async Task<RecorderState> QualityCommand(CoreWebView2 view,string key,string action,PlaybackPiece part=null){
            if(captureCode==null)captureCode=Resource("record.js");
            var options=new{id=key,action,speed=1,quality=true,preload=true,offset=part==null?0:part.start,
                seconds=part==null?0:part.stop-part.start};
            var response=await view.ExecuteScriptAsync(captureCode+"("+json.Serialize(options)+")");
            var state=json.Deserialize<RecorderState>(response);
            if(state==null)throw new InvalidOperationException("无法读取课时播放器。");
            if(!String.IsNullOrEmpty(state.error))throw new InvalidOperationException(state.error);
            return state;
        }
        static PlaybackPiece[] Ranges(string work,double total,int workers){
            int count=Math.Max(1,Math.Min((int)(total/9),workers*(int)Math.Ceiling(total/(workers*240.0))));
            var result=new PlaybackPiece[count];
            int first=0;
            for(int i=0;i<count;i++){
                int end=i==count-1?(int)Math.Round(total*30):30*(int)Math.Round((i+1)*total/count);
                int lead=i==0?0:90;
                string file=Path.Combine(work,"p"+i.ToString("00000"));
                result[i]=new PlaybackPiece{frames=end-first,lead=lead,start=(first-lead)/30.0,
                    stop=i==count-1?total+1:Math.Min(total,end/30.0+2.5),raw=file+".webm",mp4=file+".mp4",pcm=file+".pcm"};
                first=end;
            }
            return result;
        }
        async Task RecordQuality(CoreWebView2 view,PlaybackPiece part,string url,string title,double total,Action tick,CancellationToken ct){
            string key=Guid.NewGuid().ToString("N");
            var stall=Stopwatch.StartNew();
            double last=-1;
            try{
                await QualityCommand(view,key,"start",part);
                using(var file=new FileStream(part.raw,FileMode.CreateNew,FileAccess.Write,FileShare.None,262144,true)){
                    while(true){
                        ct.ThrowIfCancellationRequested();
                        if(view.Source!=url||view.DocumentTitle!=title)throw new InvalidOperationException("并行窗口已切换课时。");
                        var snap=await QualityCommand(view,key,"poll");
                        if(snap.duration>0&&Math.Abs(total-snap.duration)>.5)throw new InvalidOperationException("并行播放器时长不匹配。");
                        if(!String.IsNullOrEmpty(snap.chunk)){
                            var b=Convert.FromBase64String(snap.chunk);
                            await file.WriteAsync(b,0,b.Length,ct);
                        }
                        if(snap.position>last){last=snap.position;stall.Restart();}
                        if(stall.Elapsed.TotalSeconds>45)throw new IOException("播放器长时间没有进度。");
                        part.progress=Math.Min(part.frames,Math.Max(0,snap.position*30-part.lead));
                        tick();
                        if(snap.ended){
                            part.played=snap.position;
                            if(!snap.done||snap.position<(part.frames+part.lead)/30.0-.1)throw new IOException("没有采集到完整片段。");
#if TEST
                            Log("Capture start="+part.start+" length="+snap.position+" codec="+snap.codec+
                                " presented="+snap.frames+" dropped="+snap.dropped+" rate="+(snap.frames/snap.position).ToString("F2"));
#endif
                            if(snap.frames>90&&snap.dropped>snap.frames*.05)throw new IOException("解码掉帧超过 5%，请降低并行路数。");
                            break;
                        }
                        if(!snap.more)await Task.Delay(95,ct);
                    }
                }
            }catch{
                CloseFailedCapture(view,key);
                throw;
            }
            await QualityCommand(view,key,"close");
        }
        async void CloseFailedCapture(CoreWebView2 view,string key){try{await QualityCommand(view,key,"close");}catch{}}
        async Task<bool> ReadyPlayer(CoreWebView2 view,string original,string title,double duration,CancellationToken ct){
            for(int n=0;n<45;n++){
                await Task.Delay(350,ct);
                if(view.Source!=original||view.DocumentTitle!=title)continue;
                if(await view.ExecuteScriptAsync("!!document.querySelector('video')")!="true")continue;
                var info=await QualityCommand(view,"ready","prepare");
                if(Math.Abs(info.duration-duration)<.5)return true;
            }
            return false;
        }
        async Task<string> ParallelPlayback(Folder dest,string title,int page,string actual,double from=0,double length=0){
            var ct=run.Token;
            CheckLesson(page,actual);
            string original=Web.Source;
            var meta=await QualityCommand(Web,"ready","inspect");
            double total=meta.duration;
            if(total<.5||total>86400||meta.width<2||meta.height<2)throw new IOException("没有读取到有效的音视频信息。");
            var started=Stopwatch.StartNew();
            string output=dest.Stage(),work=Path.Combine(dest.Dir,".parallel-"+Guid.NewGuid().ToString("N").Substring(0,12));
            string name=dest.VideoName(title);
            var parts=Ranges(work,total,lanes);
#if TEST
            if(length>0){
                if(from<0||from+length>=total)throw new IOException("试录区间无效。");
                parts=Ranges(work,length,lanes);
                foreach(var part in parts){part.start+=from;part.stop+=from;}
            }
#endif
            int id=++sequence;
            int slots=Math.Min(lanes,parts.Length),active=0,completed=0;
            int frames=parts.Sum(x=>x.frames);
            var pending=new Queue<PlaybackPiece>(parts);
            var extra=new List<WebView2>();
            var views=new List<CoreWebView2>{Web};
            var progress=Stopwatch.StartNew();
            var color=await Task.Run(()=>Video.QualityEncoder(ct));
            Update(id,name,"启动原速并行录制 · 30 fps · "+color,0,false);
            using(var stop=CancellationTokenSource.CreateLinkedTokenSource(ct))
            using(var encoders=new SemaphoreSlim(2)){
                Exception failure=null;
                var token=stop.Token;
                Action tick=()=>{
                    if(progress.ElapsedMilliseconds<650)return;
                    CheckLesson(page,actual);
                    double ratio=parts.Sum(x=>x.progress)/frames;
                    double effective=ratio*frames/30.0/Math.Max(1,started.Elapsed.TotalSeconds);
                    string msg="原速并行 "+active+" 路 · 已编码 "+completed+"/"+parts.Length+" · "+effective.ToString("F1")+"× · "+color;
                    Update(id,name,msg,(int)(ratio*94),false);NotifyRun(name+" · "+msg);
                    progress.Restart();
                };
                try{
                    Directory.CreateDirectory(work);
                    for(int n=1;n<slots;n++){
                        CheckLesson(page,actual);
                        var host=new WebView2{Width=960,Height=560,AllowExternalDrop=false};
                        extra.Add(host);Controls.Add(host);host.SendToBack();
                        await host.EnsureCoreWebView2Async(Web.Environment);
                        var view=host.CoreWebView2;
                        view.Settings.IsWebMessageEnabled=false;view.Settings.AreHostObjectsAllowed=false;
                        view.Settings.IsPasswordAutosaveEnabled=false;view.Settings.IsGeneralAutofillEnabled=false;
                        view.IsMuted=true;
                        view.NewWindowRequested+=(s,e)=>e.Handled=true;
                        view.LaunchingExternalUriScheme+=(s,e)=>e.Cancel=true;
                        view.DownloadStarting+=(s,e)=>e.Cancel=true;
                        view.NavigationStarting+=(s,e)=>{if(!SameStore(e.Uri))e.Cancel=true;};
                        view.Navigate(original);views.Add(view);
                    }
                    int peak=0;
                    Func<PlaybackPiece,Task> encode=async part=>{
                        await encoders.WaitAsync(token);
                        try{
                            await Task.Run(()=>Video.EncodePiece(part,meta.width/2*2,meta.height/2*2,token));
                            Folder.Discard(part.raw);completed++;part.progress=part.frames;tick();
                        }catch(IOException ex){
                            if(part.retries++>0||token.IsCancellationRequested){if(failure==null)failure=ex;stop.Cancel();throw;}
                            Folder.Discard(part.raw);Folder.Discard(part.mp4);Folder.Discard(part.pcm);
                            part.progress=0;pending.Enqueue(part);
                            NotifyRun("分段校验失败，重录该段 · "+ClockText(part.start));
#if TEST
                            Log("Retry segment "+part.start+" "+ex.Message);
#endif
                        }catch(Exception ex){if(failure==null)failure=ex;stop.Cancel();throw;}
                        finally{encoders.Release();}
                    };
                    Func<CoreWebView2,Task> worker=async view=>{
                        Task previous=null;
                        bool participating=false;
                        try{
                            if(view!=Web&&!await ReadyPlayer(view,original,actual,total,token))return;
                            active++;peak=Math.Max(peak,active);participating=true;
                            while(pending.Count>0||previous!=null){
                                token.ThrowIfCancellationRequested();
                                if(pending.Count==0){await previous;previous=null;continue;}
                                var part=pending.Dequeue();
                                for(int retry=0;;retry++){
                                    try{await RecordQuality(view,part,original,actual,total,tick,token);break;}
                                    catch(IOException){
                                        if(retry>0)throw;
                                        Folder.Discard(part.raw);part.progress=0;
                                    }
                                    await Task.Delay(700,token);
                                }
                                if(previous!=null)await previous;
                                previous=encode(part);
                            }
                        }catch(Exception ex){if(failure==null)failure=ex;stop.Cancel();}
                        if(participating)active--;
                        if(previous!=null)try{await previous;}catch(Exception ex){if(failure==null)failure=ex;stop.Cancel();}
                    };
                    await Task.WhenAll(views.Select(worker));
                    ct.ThrowIfCancellationRequested();
                    if(failure!=null)throw failure;
                    if(completed!=parts.Length)throw new IOException("未取得全部片段。");
                    foreach(var host in extra)host.Dispose();
                    extra.Clear();
                    CheckLesson(page,actual);
                    NotifyRun("正在对齐接缝、编码音频和核对帧数 · "+name);
                    Update(id,name,"30 fps · 正在校验音画",96,false);
                    await Task.Run(()=>Video.FinishQuality(work,parts,output,ct));
                    CheckLesson(page,actual);
                    var result=await Task.Run(()=>dest.Commit(output,name));
                    if(result.duplicate)throw new ExistingFile();
                    saved[id]=result.path;Remember(dest);
                    if(dest.lesson!=""&&length==0)IndexVideo(dest,result.path);
                    saveMethod=peak+" 路原速 · 30 fps · "+Video.QualityEncoder(CancellationToken.None);
                    Update(id,Path.GetFileName(result.path),saveMethod+" · 已校验 "+frames+" 帧",100,false,true);
#if TEST
                    Log(saveMethod+" "+frames+" frames in "+started.Elapsed.TotalSeconds.ToString("F2")+" s");
#endif
                    return result.path;
                }catch(Exception ex){
                    Fail(id,name,null,ct.IsCancellationRequested?"已停止":ex.Message);
                    throw;
                }finally{
                    foreach(var host in extra)host.Dispose();
                    Folder.Discard(output);
                    foreach(var p in parts){Folder.Discard(p.raw);Folder.Discard(p.mp4);Folder.Discard(p.pcm);}
                    Folder.Discard(Path.Combine(work,"clips.txt"));Folder.Discard(Path.Combine(work,"joined.pcm"));
                    try{Directory.Delete(work);}catch(IOException){}catch(UnauthorizedAccessException){}
                }
            }
        }
    }
}
