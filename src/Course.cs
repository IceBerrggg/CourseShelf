using System;
using System.Linq;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Text.RegularExpressions;
using Microsoft.Web.WebView2.Core;

namespace CourseShelf {
    class Lesson {
        public string name {get;set;}
        public string url {get;set;}
        public string key {get;set;} public string phase {get;set;} public string chapter {get;set;} public string media {get;set;}
        public bool locked {get;set;}
        public bool group {get;set;}
    }
    class ViewState {
        public bool gate {get;set;}
        public bool ready {get;set;}
        public bool picked {get;set;}
        public bool clicked {get;set;}
        public bool changed {get;set;}
        public bool more {get;set;}
        public bool video {get;set;}
        public bool marked {get;set;}
        public bool hasCatalog {get;set;}
        public string choice {get;set;}
        public Lesson[] items {get;set;}
        public string[] tabs {get;set;}
        public string[] buttons {get;set;}
    }
    partial class Desk {
        const string DefaultName="27零壹计算机考研408全程班";
        const string DefaultUrl="https://appmrmhrls02762.h5.xet.pomoho.com/p/course/ecourse/course_30axMiVYrLspKrLBLgS60u45dTv?sub_course_list_mode=0";
        string CourseName=DefaultName;
        bool includePlain;
        string playlistScript;
#if TEST
        string CourseUrl { get { if(Environment.GetCommandLineArgs().Contains("--catalog-check"))return "https://appmrmhrls02762.h5.xet.pomoho.com/p/course/ecourse/course_30axMiVYrLspKrLBLgS60u45dTv?sub_course_list_mode=0";return site+"p/course/ecourse/course_demo?sub_course_list_mode=0"; } }
#else
        string CourseUrl {get{return state.source??DefaultUrl;}}
#endif
        async Task SelectCourse(Command cmd){
            if(run!=null)return;
#if TEST
            if(cmd.source==CourseUrl){includePlain=cmd.includePlain;return;}
#endif
            if(cmd.source!=null){
                var uri=Folder.WebUrl(cmd.source.Trim());
                if(uri.Scheme!="https"||uri.IsLoopback||uri.HostNameType!=UriHostNameType.Dns||!uri.Host.Contains("."))
                    throw new IOException("请使用小鹅通店铺的 HTTPS 课程目录地址。");
                if(CourseUrl!=uri.AbsoluteUri){
                    string next=await Web.AddScriptToExecuteOnDocumentCreatedAsync(Resource("playlist.js")+"("+json.Serialize(uri.GetLeftPart(UriPartial.Authority))+");");
                    Web.RemoveScriptToExecuteOnDocumentCreated(playlistScript);
                    playlistScript=next;hlsSources.Clear();
                    state.source=uri.AbsoluteUri;
                    state.course=state.chapter="";
                }
                state.label=cmd.label;
                includePlain=cmd.includePlain;
                CourseName=SourceName();
                Persist();Settings();
            }
        }
        string SourceName(){
            if(!String.IsNullOrWhiteSpace(state.label))return Folder.Clean(state.label,"课程",48);
            if(new Uri(CourseUrl).GetLeftPart(UriPartial.Path)==new Uri(DefaultUrl).GetLeftPart(UriPartial.Path))return DefaultName;
#if TEST
            return DefaultName;
#else
            var uri=new Uri(CourseUrl);
            using(var hash=System.Security.Cryptography.SHA256.Create()){
                var key=BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(CourseUrl)),0,5).Replace("-","");
                return Folder.Clean(uri.AbsolutePath.TrimEnd('/').Split('/').Last(),"我的课程",36)+"-"+key;
            }
#endif
        }
        CancellationTokenSource run;
        CancellationTokenSource batch;
        int taskSerial,skipped;
        bool CanSkip {get{return batch!=null&&!run.IsCancellationRequested;}}
        class ExistingFile:Exception {
            public ExistingFile():base("已有同名文件，已跳过。"){}
        }
        void StartLesson(){
            batch=run;
            run=CancellationTokenSource.CreateLinkedTokenSource(batch.Token);
            taskSerial++;
        }
        void EndLesson(){
            run.Dispose();run=batch;batch=null;visited++;
        }
        void SkipLesson(int id){
            if(!CanSkip||id!=taskSerial)return;
            run.Cancel();
            foreach(var cancel in jobs.Values.ToArray())cancel();
            NotifyRun("正在跳过当前课时，清理临时文件…");
        }
        void Skipped(string reason){
            skipped++;Note("  已跳过 · "+reason);
        }
        void LessonError(Exception error){
            batch.Token.ThrowIfCancellationRequested();
            if(run.IsCancellationRequested)Skipped("手动跳过当前课时");
            else if(error is ExistingFile)Skipped("目标文件夹已有同名文件");
            else Note(error.Message,true);
        }
        string courseDir,reportFile;
        bool waiting,loading;
        bool marking,canMark;
        string rowSelector;
        int discovered,visited,fileCount,issues;
        HashSet<string> seenPages;
        readonly Dictionary<string,string> documentHashes=new Dictionary<string,string>();
        class Ticket {
            public Folder dest;
            public TaskCompletionSource<string> completion=new TaskCompletionSource<string>();
            public bool started;
        }
        Ticket ticket;
        static bool Wanted(string name) {
            return Regex.IsMatch(name??"", @"\.(mp4|m4v|mov|avi|flv|webm|mkv|wmv|mpg|mpeg|pdf|pptx?)$",RegexOptions.IgnoreCase);
        }
        bool SameStore(string link){
            Uri u;
            return Uri.TryCreate(link,UriKind.Absolute,out u) && u.UserInfo=="" &&
                u.GetLeftPart(UriPartial.Authority)==new Uri(CourseUrl).GetLeftPart(UriPartial.Authority);
        }
        bool RootPage(){
            return SameStore(Web.Source)&&new Uri(Web.Source).AbsolutePath.TrimEnd('/')==new Uri(CourseUrl).AbsolutePath.TrimEnd('/');
        }
        void NotifyRun(string msg){
            Hint(msg);
            Send(new{kind="course",busy=run!=null,waiting,msg,discovered,visited,fileCount,issues,skipped,canSkip=CanSkip,task=taskSerial,folder=reportFile!=null,canMark,marking});
        }
        void Note(string line,bool issue=false){
            if(issue)issues++;
            if(reportFile!=null)File.AppendAllText(reportFile,(issue?"[待检查] ":"")+Regex.Replace(line,@"[\r\n\t]+"," ")+"\r\n",Encoding.UTF8);
        }
        async Task<ViewState> ReadView(object request){
            run.Token.ThrowIfCancellationRequested();
            if(!SameStore(Web.Source))return new ViewState{gate=true};
            string value=await Web.ExecuteScriptAsync(Resource("catalog.js")+"(Object.assign("+json.Serialize(request)+",{selector:"+json.Serialize(RootPage()?rowSelector:null)+"}))");
            run.Token.ThrowIfCancellationRequested();
            return json.Deserialize<ViewState>(value)??new ViewState();
        }
        async Task MarkRow(){
            if(!waiting||!RootPage()||!canMark)return;
            marking=true;
            var result=await ReadView(new{action="mark"});
            marking=result.marked;
            NotifyRun(marking?"在左侧点一下目录中的某个课时标题，程序会尝试匹配同类行。":"请先完成授权并打开目录。");
        }
        async Task Delay(int ms){
#if TEST
            if(!Environment.GetCommandLineArgs().Contains("--catalog-check"))ms=Math.Max(70,ms/5);
#endif
            await Task.Delay(ms,run.Token);
        }
        async Task Settle(){
            await Delay(1150);
            for(int i=0;i<25;i++){
                if(!SameStore(Web.Source)&&!loading)throw new IOException("页面已离开原店铺，可能需要重新登录。");
                if(!loading&&SameStore(Web.Source)){
                    var v=await ReadView(new{action="status"});
                    if(v.ready){await Delay(850);return;}
                }
                await Delay(550);
            }
            throw new IOException("网页加载超时，未确认课时内容。");
        }
        async Task NavigateCourse(string link){
            if(!SameStore(link))throw new IOException("已跳过其他店铺的链接。");
            Web.Navigate(link);
            await Settle();
            if(!SameStore(Web.Source))throw new IOException("课程跳转到了其他域名。");
        }

        // Walk through rendered and lazily loaded rows. A pick replays the same
        // expansion and paging sequence for rows without their own href.
        async Task<List<Lesson>> Catalog(string pick=null){
            var entries=new List<Lesson>();
            var keys=new HashSet<string>();
            int idle=0,unchanged=0;
            for(int turn=0;turn<1200;turn++){
                var v=await ReadView(new{action=turn==0?"open":"step",pick,advance=idle>0});
                if(v.gate)throw new IOException("目录要求登录或购买，请在原网页核对授权。");
                if(v.picked){await Settle();return entries;}
                int before=entries.Count;
                foreach(var row in v.items??new Lesson[0]){
                    if(!string.IsNullOrWhiteSpace(row.name)&&!string.IsNullOrEmpty(row.key)&&keys.Add(row.key))
                        entries.Add(row);
                }
                if(entries.Count!=before){
                    unchanged=idle=0;
                    if(pick==null)NotifyRun("正在读取目录 · 当前层已识别 "+entries.Count+" 项");
                }else if(!v.changed)idle++;
                else {idle=0;unchanged++;}
                if(idle>=(entries.Count==0?5:3))break;
                if(unchanged>=70||turn==1199){Note("目录滚动或翻页没有继续取得新课时，可能有遗漏。",true);break;}
                await Delay(v.changed?650:800);
            }
            if(pick!=null)throw new IOException("重开目录后未找到该课时，已跳过。");
            return entries;
        }
        async Task EnterLesson(List<Lesson> trail){
            int index=trail.FindLastIndex(x=>!String.IsNullOrEmpty(x.url));
            await NavigateCourse(index<0?CourseUrl:trail[index].url);
            for(int i=index+1;i<trail.Count;i++)await Catalog(trail[i].key);
        }
        async Task<string> Trigger(Folder dest,object command){
            var t=new Ticket{dest=dest};
            ticket=t;
            try{
                var result=await ReadView(command);
                if(!result.clicked&&!t.started)throw new IOException("下载入口不可用。");
                var timeout=Task.Delay(22000,run.Token);
                await Task.WhenAny(t.completion.Task,timeout);
                if(!t.started){
                    run.Token.ThrowIfCancellationRequested();
                    throw new IOException("网页没有发起文件下载，可能只提供预览。");
                }
                return await t.completion.Task;
            }finally{ticket=null;}
        }
        async Task<string> FileLink(Folder dest,Link l){
            string ext=Folder.TypeOf(l.name)=="视频"?".mp4":Path.GetExtension(l.name);
            if(File.Exists(dest.Target(dest.lesson!=""?dest.LessonName(ext):Path.ChangeExtension(l.name,ext))))throw new ExistingFile();
            var uri=Folder.WebUrl(l.url);
            if(SameStore(l.url)){
                try{return await Trigger(dest,new{action="file",url=l.url,name=l.name});}
                catch(IOException){if(!SameStore(Web.Source))throw;}
            }else if(uri.Scheme!="https"||uri.IsLoopback||uri.HostNameType!=UriHostNameType.Dns||!uri.Host.Contains("."))
                throw new IOException("文件地址不属于可用的 HTTPS 资源。");
            run.Token.ThrowIfCancellationRequested();
            int id=++sequence;
            string stage=dest.Stage();
            try{
                Update(id,l.name,"正在保存",null,false);
                Action<long,long?> report=(b,total)=>BeginInvoke((Action)(()=>{
                    if(!saved.ContainsKey(id)&&run!=null)Progress(id,l.name,b,total);
                }));
                string name=await Folder.Fetch(l.url,l.name,stage,report,run.Token);
                run.Token.ThrowIfCancellationRequested();
                if(!Wanted(name))throw new IOException("文件类型不在整课归档范围内。");
                await Finish(id,dest,stage,name);
                return saved[id];
            }catch(Exception ex){
                Fail(id,l.name,stage,run.IsCancellationRequested?"已停止":ex.Message);throw;
            }
        }
        async Task Collect(Folder dest,bool lesson){
            var handled=new HashSet<string>();
            var tabs=new Queue<string>();
            var tabNames=new HashSet<string>();
            bool video=false,gotVideo=false;
            int before=fileCount;
            string initial=Web.Source;
            for(int pass=0;pass<12;pass++){
                if(pass>0){
                    if(tabs.Count==0)break;
                    string tab=tabs.Dequeue();
                    var hit=await ReadView(new{action="media",tab});
                    if(!hit.clicked)continue;
                    await Delay(1500);
                }
                var view=await ReadView(new{action="media"});
                if(view.gate)throw new IOException("页面需要登录或没有开放访问。");
                if(dest.lesson!=""&&MatchTitle(Web.DocumentTitle)!=MatchTitle(dest.lesson)&&MatchTitle(Web.DocumentTitle)!=MatchTitle(dest.lesson)+"小鹅通")
                    throw new IOException("页面已切换，拒绝错存。");
                video|=view.video;
                if(dest.media=="")foreach(string tab in view.tabs??new string[0])if(tabNames.Add(tab))tabs.Enqueue(tab);
                var info=json.Deserialize<PageInfo>(await Web.ExecuteScriptAsync(Resource("scan.js")));
                if(info==null||info.rows==null)throw new IOException("无法读取当前课时。");
                foreach(var l in info.rows){
                    run.Token.ThrowIfCancellationRequested();
                    if(!Wanted(l.name)||!handled.Add(l.url)||dest.media!=""&&Folder.TypeOf(l.name)!=dest.media)continue;
                    try{
                        string path=await FileLink(dest,l);
                        gotVideo|=Folder.TypeOf(path)=="视频";fileCount++;
                        Note("  文件  "+path.Substring(courseDir.Length+1));
                    }catch(OperationCanceledException){throw;}
                    catch(ExistingFile){throw;}
                    catch(Exception ex){run.Token.ThrowIfCancellationRequested();Note("  "+l.name+" · "+ex.Message,true);}
                }
                var buttons=view.buttons??new string[0];
                for(int i=0;i<buttons.Length;i++){
                    if(fileCount>before&&dest.media=="文档")break;
                    if(!handled.Add("button|"+i+"|"+buttons[i]))continue;
                    try{
                        string path=await Trigger(dest,new{action="media",index=i});
                        gotVideo|=Folder.TypeOf(path)=="视频";fileCount++;
                        Note("  网页下载  "+path.Substring(courseDir.Length+1));
                    }catch(OperationCanceledException){throw;}
                    catch(ExistingFile){throw;}
                    catch(Exception ex){run.Token.ThrowIfCancellationRequested();Note("  下载按钮 "+(i+1)+" · "+ex.Message,true);}
                    if(Web.Source!=initial){if(fileCount==before)Note("  下载按钮跳转到其他页面，请核对。",true);break;}
                }
                if(Web.Source!=initial||dest.media=="文档"&&fileCount>before)break;
            }
            if(lesson){
                string reason="";
                if(video&&!gotVideo&&dest.media!="文档"&&Web.Source==initial){
                    try{
                        string path=await SavePlayback(dest,dest.lesson);
                        gotVideo=true;fileCount++;
                        Note("  "+saveMethod+"  "+path.Substring(courseDir.Length+1));
                    }catch(OperationCanceledException){throw;}
                    catch(ExistingFile){throw;}
                    catch(Exception ex){run.Token.ThrowIfCancellationRequested();reason="  "+ex.Message;}
                }
                run.Token.ThrowIfCancellationRequested();
                if(video&&!gotVideo)Note("  未取得完整 MP4。"+reason,true);
                else if(before==fileCount)Note("  未发现可保存的视频、PPT 或 PDF，可能只有预览、在线播放或尚未加载。",true);
                if(before==fileCount&&SameStore(initial)){
                    string stage=dest.Stage();
                    try{
                        File.WriteAllText(stage,"[InternetShortcut]\r\nURL="+Folder.BookmarkUrl(initial)+"\r\n",Encoding.ASCII);
                        dest.Commit(stage,dest.lesson+".url",true);
                    }finally{Folder.Discard(stage);}
                }
            }
        }
        async Task Walk(List<Lesson> rows,List<Lesson> parent,string prefix){
            discovered+=rows.Count;
            for(int i=0;i<rows.Count;i++){
                run.Token.ThrowIfCancellationRequested();
                Lesson row=rows[i];
                string number=prefix+(i+1).ToString("D3");
                string display=number+" "+row.name;
                StartLesson();
                var trail=new List<Lesson>(parent){row};
                try{
                    Note(display);NotifyRun("正在处理 "+display);
                    if(row.locked){Note("  未解锁或需要额外授权。",true);continue;}
                    if(!String.IsNullOrEmpty(row.url)){
                        if(!SameStore(row.url)){Note("  已跳过其他店铺的链接。",true);continue;}
                        if(!seenPages.Add(row.url)){Note("  重复目录链接，已跳过。");continue;}
                    }
                    await EnterLesson(trail);
                    var status=await ReadView(new{action="status"});
                    if(status.gate)throw new IOException("登录过期或课时需要另外授权。");
                    if(RootPage())throw new IOException("课时跳回了总目录。");
                    var dest=new Folder(state.root,CourseName,"辅助识别","手选目录",row.name,"");
                    if(MatchTitle(row.name)!=MatchTitle(Web.DocumentTitle))throw new IOException("所选课时与实际页面标题不匹配。");
                    await Collect(dest,true);
                }catch(Exception ex){LessonError(ex);}
                finally{EndLesson();}
            }
        }
        void StopCourse(){
            if(run==null)return;
            if(marking&&RootPage())awaitUnmark();
            (batch??run).Cancel();
            foreach(var cancel in jobs.Values.ToArray())cancel();
            NotifyRun("正在停止，已归档的文件会保留。");
        }
        async void awaitUnmark(){
            try{await Web.ExecuteScriptAsync(Resource("catalog.js")+"({action:'unmark'})");}catch{}
        }
        async Task RunCourse(bool fromHere=false,bool outlineOnly=false){
            if(run!=null||jobs.Count!=0||printing)throw new IOException("请先结束正在运行的任务。");
            Lesson anchor=fromHere?CurrentAnchor():null;
            run=new CancellationTokenSource();waiting=true;
            canMark=marking=false;rowSelector=null;
            discovered=visited=fileCount=issues=skipped=0;reportFile=null;
            documentHashes.Clear();seenPages=new HashSet<string>{CourseUrl};
            state.course=CourseName;state.chapter="";Settings();
            courseDir=Path.Combine(state.root,CourseName);
            string outcome="已停止";
            bool wasMuted=Web.IsMuted;
            try{
                NotifyRun("等待授权 · 请在课程店铺登录已购账号。");
                if(!RootPage())Web.Navigate(CourseUrl);
                bool opened=false;
                string[] phases=null;
                int checks=0;
                while(true){
                    await Delay(1400);
                    if(!RootPage()){
                        opened=marking=canMark=false;NotifyRun("等待课程页 · 登录完成后可点“返回课程”。");continue;
                    }
                    var outline=await Stage(new{});
                    if(outline.stages!=null&&outline.stages.Length>0){
                        if(checks++<1)continue;
                        phases=outline.stages;break;
                    }
                    if(marking){
                        var selection=await ReadView(new{action="choice"});
                        if(string.IsNullOrEmpty(selection.choice))continue;
                        marking=false;
                        if(!Regex.IsMatch(selection.choice,@"^[A-Za-z][A-Za-z0-9_.> -]{1,600}$")||selection.choice=="none"){
                            NotifyRun("未匹配到同类课时，请再点选一次其他标题。");continue;
                        }
                        rowSelector=selection.choice;
                    }
                    var view=await ReadView(new{action=opened?"probe":"open"});
                    if(marking)continue;
                    if(view.gate){opened=canMark=false;NotifyRun("等待授权 · 请在个人中心登录购买课程的账号，再返回课程。");continue;}
                    opened=true;
                    if(view.items!=null&&view.items.Any(x=>Numbered.IsMatch(x.name))&&rowSelector!=null)break;
                    if(++checks>=5){canMark=true;NotifyRun("等待可见课时 · 请打开目录。如已有列表，可点“点选课时”辅助识别。");}
                    if(checks%6==0)opened=false;
                }
                Web.IsMuted=true;waiting=canMark=false;NotifyRun("已看到目录，正在读取课时…");
                Directory.CreateDirectory(courseDir);
                reportFile=Path.Combine(courseDir,"归档清单-"+DateTime.Now.ToString("yyyyMMdd-HHmmss-fff")+".txt");
                using(var f=new FileStream(reportFile,FileMode.CreateNew,FileAccess.Write)){}
                Note(CourseName+"    "+DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                if(phases!=null){
                    var rows=await IndexStages(phases);
                    if(rows.Count==0)throw new IOException("没有识别到编号课时。");
                    WriteOutline(rows);
                    if(outlineOnly)discovered=rows.Count;
                    else{
                        if(anchor!=null)rows=await FromAnchor(rows,anchor);
                        await SaveNumbered(rows);
                    }
                }else{
                    if(anchor!=null)throw new IOException("当前页起点需要标准课程目录，未自动从头开始。");
                    var rows=(await Catalog()).Where(x=>Numbered.IsMatch(x.name)).ToList();
                    if(rows.Count==0)throw new IOException("所选列表里没有编号课时。");
                    if(outlineOnly){discovered=rows.Count;foreach(var row in rows)Note(row.name);}
                    else await Walk(rows,new List<Lesson>(),"");
                }
                run.Token.ThrowIfCancellationRequested();
                outcome=issues==0?"已处理识别到的目录，请核对清单":"遍历结束，存在待检查项";
                if(outlineOnly)outcome="已按网页顺序建立目录 · "+discovered+" 节，未下载资源";
                Web.Navigate(CourseUrl);
            }catch(OperationCanceledException){outcome="已停止，已保存文件保留";}
            catch(Exception ex){outcome="归档中断 · "+ex.Message;issues++;}
            finally{
                Web.IsMuted=wasMuted;canMark=marking=waiting=false;run.Dispose();run=null;
                string summary=outcome+" · 目录 "+visited+"/"+discovered+" · 文件 "+fileCount+" · 跳过 "+skipped+" · 待检查 "+issues;
                try{Note(summary);}catch{summary+=" · 清单写入失败";}
                NotifyRun(summary);
            }
        }
    }
}
