using System;
using System.IO;
using System.Linq;
using System.Globalization;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Diagnostics;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace CourseShelf {
    partial class Desk {
        // Test the same allowed HTML video playback in a few independent time ranges.
        async Task<RecorderState> PlayCommand(CoreWebView2 view,string id,string action,int offset,int seconds,int speed){
            string command=json.Serialize(new{id,action,offset,seconds,speed,preload=true});
            string raw=await view.ExecuteScriptAsync(Resource("record.js")+"("+command+")");
            var state=json.Deserialize<RecorderState>(raw);
            if(state==null)throw new IOException("播放器不可用");
            if(!String.IsNullOrEmpty(state.error))throw new InvalidOperationException(state.error);
            return state;
        }
        async Task RecordPart(CoreWebView2 view,string original,string title,double total,int offset,double length,int rate,string file){
            string key=Guid.NewGuid().ToString("N"),temp=file+"."+key+".tmp",output=temp+".mp4";
            var ct=run.Token;
            var idle=Stopwatch.StartNew();
            var elapsed=Stopwatch.StartNew();
            int waits=0,report=45;
            double pos=-1;
            try{
                await PlayCommand(view,key,"start",offset,(int)Math.Ceiling(length)+1,rate);
                using(var sink=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.Read,262144,true)){
                    while(true){
                        ct.ThrowIfCancellationRequested();
                        if(view.Source!=original||view.DocumentTitle!=title)throw new InvalidOperationException("课时页面已切换");
                        var snap=await PlayCommand(view,key,"poll",0,0,rate);
                        if(snap.duration>0&&Math.Abs(total-snap.duration)>1)throw new InvalidOperationException("播放器时长改变");
                        if(!String.IsNullOrEmpty(snap.chunk)){
                            var b=Convert.FromBase64String(snap.chunk);
                            await sink.WriteAsync(b,0,b.Length,ct);
                        }
                        if(snap.phase=="正在缓冲")waits++;
                        if(snap.position>pos){pos=snap.position;idle.Restart();}
                        if(idle.Elapsed.TotalSeconds>45)throw new IOException("播放停滞");
                        if(elapsed.Elapsed.TotalSeconds>=report){
                            Log("Progress "+offset+" + "+(int)pos+" / "+(int)length+" s, buffering polls "+waits);
                            report+=45;
                        }
                        if(snap.ended){
                            if(!snap.done||pos<length-.3)throw new IOException("片段未完整播放");
                            break;
                        }
                        if(!snap.more)await Task.Delay(140,ct);
                    }
                }
                await Task.Run(()=>Video.Part(temp,output,length,rate,ct));
                ct.ThrowIfCancellationRequested();
                File.Move(output,file);
                Log("OK "+offset+" + "+length.ToString("F2")+" s at "+rate+"x in "+elapsed.Elapsed.TotalSeconds.ToString("F1")+" s, buffering polls "+waits);
            }finally{
                Folder.Discard(temp);Folder.Discard(output);
                ClosePart(view,key,rate);
            }
        }
        async void ClosePart(CoreWebView2 view,string key,int rate){
            try{await PlayCommand(view,key,"close",0,0,rate);}catch{}
        }
        async Task WholePlayback(Lesson row){
            var watch=Stopwatch.StartNew();
            var ct=run.Token;
            await FindVod(version,Web.DocumentTitle);
            double total=(await Recorder("vod","inspect")).duration;
            Assert(total>10800&&total<18000,"long video in authorized player");
            string original=Web.Source,title=Web.DocumentTitle;
            bool joins=Environment.GetCommandLineArgs().Contains("--joins");
            int width=355;
            int count=(int)Math.Ceiling((total-1)/width);
            string work=At("capture-"+Folder.Clean(row.name,"lesson",48)+"-"+(int)total);
            Directory.CreateDirectory(work);
            // 35 joins and two independent samples of long quiet passages.
            if(joins&&Math.Abs(total-12780.166)>1)throw new IOException("测试时长不匹配");
            if(joins)count++;
            var files=Enumerable.Range(0,count).Select(i=>Path.Combine(work,(joins?"join":"clip")+i.ToString("000")+".mp4")).ToArray();
            var todo=new Queue<int>(Enumerable.Range(0,count).Where(i=>!File.Exists(files[i])));
            var views=new List<CoreWebView2>{Web};
            var extra=new List<WebView2>();
            int slots=Environment.GetCommandLineArgs().Contains("--one-player")?1:4;
            try{
                for(int i=1;i<Math.Min(slots,todo.Count);i++){
                    var host=new WebView2{Width=960,Height=560};
                    extra.Add(host);Controls.Add(host);
                    await host.EnsureCoreWebView2Async(Web.Environment);
                    var view=host.CoreWebView2;
                    view.Settings.IsWebMessageEnabled=false;view.Settings.AreHostObjectsAllowed=false;
                    view.IsMuted=true;
                    view.NewWindowRequested+=(s,e)=>e.Handled=true;
                    view.LaunchingExternalUriScheme+=(s,e)=>e.Cancel=true;
                    view.Navigate(original);
                    views.Add(view);
                }
                Log("Playbacks "+views.Count+" remaining parts "+todo.Count);
                Func<CoreWebView2,Task> worker=async view=>{
                    try{
                        bool ready=false;
                        for(int n=0;n<50&&!ready;n++){
                            await Task.Delay(400,ct);
                            if(view.Source!=original||view.DocumentTitle!=title)continue;
                            if(await view.ExecuteScriptAsync("!!document.querySelector('video')")!="true")continue;
                            var snap=await PlayCommand(view,"test","prepare",0,0,1);
                            ready=Math.Abs(snap.duration-total)<1;
                        }
                        if(!ready){Log("Player unavailable, stopping that worker");return;}
                        int rate=8;
                        while(todo.Count>0){
                            ct.ThrowIfCancellationRequested();
                            int i=todo.Dequeue(),offset=i*width;
                            double duration=i==count-1?total-offset:width;
                            if(joins){
                                if(i==count-1){offset=11538;duration=90;}
                                else if(i==count-2){offset=5905;duration=90;}
                                else{offset+=width-15;duration=30;}
                            }
                            for(int attempt=0;attempt<3;attempt++){
                                try{
                                    await RecordPart(view,original,title,total,offset,duration,rate,files[i]);
                                    break;
                                }catch(IOException ex){
                                    Log("Retry "+offset+" "+ex.Message);
                                    if(attempt==2)throw;
                                    rate=rate>6?6:4;
                                }
                            }
                        }
                    }catch{run.Cancel();throw;}
                };
                await Task.WhenAll(views.Select(worker));
            }finally{foreach(var host in extra)host.Dispose();}
            if(files.Any(f=>!File.Exists(f)))throw new IOException("缺少录制片段");
            if(joins){Log("PASS all junctions in "+watch.Elapsed.TotalSeconds+" s");return;}
            string list=Path.Combine(work,"list.txt");
            File.WriteAllLines(list,files.Select(f=>"file "+Path.GetFileName(f)+"\nduration "+width),System.Text.Encoding.ASCII);
            var target=new Folder(Path.GetFullPath(At(@"..\..\实测导出")),CourseName,row.phase,row.chapter,row.name,"视频");
            var stage=target.Stage();
            try{
                await Task.Run(()=>Video.Combine(list,stage,total,ct));
                var result=target.Commit(stage,row.name+".mp4");
                Log(result.path);
                Log("PASS long video "+total+" s in "+watch.Elapsed.TotalSeconds+" s");
            }finally{Folder.Discard(stage);}
        }
    }
}
