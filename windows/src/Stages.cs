using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
namespace CourseShelf {
    class Section {
        public string name {get;set;}
        public int total {get;set;}
    }
    class Outline {
        public string phase {get;set;}
        public string[] stages {get;set;}
        public Section[] chapters {get;set;}
        public int expected {get;set;}
        public int total {get;set;}
        public int displayed {get;set;}
        public bool picked {get;set;}
        public bool changed {get;set;}
        public Lesson[] items {get;set;}
    }
    partial class Desk {
        static readonly Regex Numbered=new Regex(@"^[0-9]{2,}\.\s+\S");
        async Task<Outline> Stage(object command){
            run.Token.ThrowIfCancellationRequested();
            if(!RootPage())return new Outline();
            var raw=await Web.ExecuteScriptAsync(Resource("stages.js")+"("+json.Serialize(command)+")");
            return json.Deserialize<Outline>(raw)??new Outline();
        }
        async Task<Outline> Switch(string phase){
            int lastTap=-10,readyTicks=0;
            string previous="";
            for(int i=0;i<80;i++){
                if(i==35){
                    Web.Navigate(CourseUrl);readyTicks=0;previous="";await Delay(1300);
                }
                var s=await Stage(new{phase,select=readyTicks>=3&&i-lastTap>=9});
                if(s.stages!=null&&s.stages.Length>0)readyTicks++;else readyTicks=0;
#if TEST
                if(i%10==0||s.changed)Log("Check phase "+phase+" step "+i+" active "+s.phase+" loading="+loading+" chapters="+(s.chapters==null?0:s.chapters.Length));
#endif
                if(s.changed)lastTap=i;
                if(s.phase==phase&&s.chapters!=null&&s.chapters.Length>0){
                    var signature=string.Join("|",s.chapters.Select(c=>c.name));
                    if(signature==previous && (s.expected==0||s.expected==s.chapters.Sum(c=>c.total)||i>68))return s;
                    previous=signature;
                }
                await Delay(420);
            }
            throw new IOException("没有确认阶段切换到 "+phase+"，已跳过以免错存。");
        }
        async Task<List<Lesson>> ReadChapter(string phase,Section section,string pick=null){
            var results=new List<Lesson>();
            var names=new HashSet<string>();
            int lastTap=-10,stalled=0;
            for(int n=0;n<48;n++){
                var s=await Stage(new{phase,chapter=section.name,pick,includePlain,expand=n-lastTap>=10});
                if(s.picked||(pick!=null&&!RootPage()))return results;
                if(s.changed)lastTap=n;
                int before=results.Count;
                foreach(var row in s.items??new Lesson[0])
                    if(Numbered.IsMatch(row.name)&&names.Add(row.name))results.Add(row);
                if(results.Count>before)stalled=0;else stalled++;
                if(s.displayed>0&&(s.total>0&&s.displayed>=s.total||stalled>=7))break;
                await Delay(450);
            }
            if(pick!=null)throw new IOException("未能在所选阶段和章节中定位目标课时。");
            if(section.total>0&&section.total!=results.Count)Note(phase+" / "+section.name+" · 网页 "+section.total+" 项，匹配编号 "+results.Count+" 项。",true);
            return results;
        }
        async Task<List<Lesson>> IndexStages(string[] stages){
            var rows=new List<Lesson>();
            foreach(var phase in stages){
                try{
                    var current=await Switch(phase);
                    int start=rows.Count;
                    foreach(var section in current.chapters){
                        NotifyRun("核对目录 · "+phase+" / "+section.name);
                        var found=(await ReadChapter(phase,section)).Where(x=>x.media=="视频"||x.media=="文档").ToList();
                        rows.AddRange(found);
                        Note(phase+" / "+section.name+" · "+found.Count+" 个编号课时");
                    }
                    Note(phase+" · 识别 "+(rows.Count-start)+" / "+current.expected,current.expected>0&&rows.Count-start!=current.expected);
                }catch(OperationCanceledException){throw;}
                catch(Exception ex){Note(phase+" · "+ex.Message,true);}
            }
            return rows;
        }
        void WriteOutline(List<Lesson> rows){
            int order=0;
            var lines=new List<string>{"序号\t阶段\t章节\t类型\t课时\t状态"};
            foreach(var row in rows){
                var dest=new Folder(state.root,CourseName,row.phase,row.chapter,row.name,row.media);
                Directory.CreateDirectory(Path.Combine(dest.Dir,row.media));
                lines.Add(string.Join("\t",(++order).ToString("D4"),row.phase,row.chapter,row.media,row.name,
                    row.locked?"未开放":dest.ExistingLesson()?"同名已存在":"已识别"));
            }
            File.WriteAllLines(Path.Combine(courseDir,"课程目录.txt"),lines,System.Text.Encoding.UTF8);
        }
        static string MatchTitle(string s){
            return Regex.Replace(Regex.Replace(s??"",@"^\s*\d+\.\s+",""),@"[\s\p{P}\p{S}]","").ToLowerInvariant();
        }
        async Task OpenNumbered(Lesson row){
            if(!RootPage())Web.Navigate(CourseUrl);
            await Switch(row.phase);
            await ReadChapter(row.phase,new Section{name=row.chapter},row.name);
            string expected=MatchTitle(row.name);
            int stable=0;
            for(int i=0;i<48;i++){
                await Delay(500);
                #if TEST
                if(i%10==4)Log("Await "+row.name+" at "+Web.DocumentTitle+" loading="+loading);
#endif
                if(RootPage()||!SameStore(Web.Source))continue;
                string path=new Uri(Web.Source).AbsolutePath;
                if(row.media=="文档"&&!path.Contains("/document/"))continue;
                if(row.media=="视频"&&!Regex.IsMatch(path,@"/(alive|live|video)/"))continue;
                string actual=MatchTitle(Web.DocumentTitle);
                if(actual!=expected&&actual!=expected+"小鹅通"){stable=0;continue;}
                var view=await ReadView(new{action="media"});
                if(view.gate)throw new IOException("请重新授权。");
                if(row.media=="文档"&&(view.buttons==null||view.buttons.Length==0)&&i<26)continue;
                if(row.media=="视频"&&!view.video&&i<16)continue;
                if(++stable>=2){
                    if(row.media=="视频")await Web.ExecuteScriptAsync("document.querySelectorAll('video').forEach(v=>v.pause())");
                    return;
                }
            }
            throw new IOException("实际页面标题或类型与目标不符，或页面未加载完成，未下载。");
        }
        Lesson CurrentAnchor(){
            if(SameStore(Web.Source)&&!loading){
                string path=new Uri(Web.Source).AbsolutePath.TrimEnd('/');
                string media=path.Contains("/document/")?"文档":Regex.IsMatch(path,@"/(video|alive|live)/")?"视频":"";
                if(media!=""&&MatchTitle(Web.DocumentTitle)!="")
                    return new Lesson{url=path,name=Web.DocumentTitle,media=media};
            }
            throw new IOException("请在左侧打开本课程的视频或文档页，等标题加载完再开始。");
        }
        async Task<List<Lesson>> FromAnchor(List<Lesson> rows,Lesson anchor){
            string title=MatchTitle(anchor.name);
            string number=Regex.Match(anchor.name,@"^\s*(\d+)\.\s+").Groups[1].Value;
            var matches=new List<int>();
            for(int i=0;i<rows.Count;i++){
                var row=rows[i];
                if(row.media!=anchor.media||row.locked)continue;
                if(number!=""&&!row.name.StartsWith(number+". "))continue;
                var expected=MatchTitle(row.name);
                if(title!=expected&&title!=expected+"小鹅通")continue;
                NotifyRun("核对起点 · "+row.phase+" / "+row.chapter+" / "+row.name);
                await OpenNumbered(row);
                if(new Uri(Web.Source).AbsolutePath.TrimEnd('/')==anchor.url)matches.Add(i);
            }
            if(matches.Count!=1)throw new IOException("无法唯一定位当前课时，未从头归档。请核对页面和目录。");
            Note("从当前页面开始 · "+rows[matches[0]].name+" · 略过前 "+matches[0]+" 项");
            return rows.Skip(matches[0]).ToList();
        }
        async Task SaveNumbered(List<Lesson> rows){
            discovered=rows.Count;
            foreach(var row in rows){
                run.Token.ThrowIfCancellationRequested();
                string line=row.phase+" / "+row.chapter+" / "+row.name;
                StartLesson();
                try{
                    Note(line);NotifyRun(line);
                    if(row.locked){Note("未解锁或尚未开放",true);continue;}
                    var f=new Folder(state.root,CourseName,row.phase,row.chapter,row.name,row.media);
                    if(f.ExistingLesson()){Skipped("目标文件夹已有同名文件");continue;}
                    if(row.media=="视频"&&AlreadyRecorded(f)){
                        Skipped("已核对此前完成的 MP4");continue;
                    }
                    bool retry=false;
                    try{await OpenNumbered(row);}
                    catch(IOException){retry=true;}
                    if(retry){
                        run.Token.ThrowIfCancellationRequested();
                        NotifyRun("重新核对 · "+line);
                        Web.Navigate(CourseUrl);
                        await Delay(1500);
                        await OpenNumbered(row);
                    }
                    string identity=row.phase+"|"+new Uri(Web.Source).AbsolutePath;
                    if(!seenPages.Add(identity)){Note("页面与先前课时重复，未重复下载。",true);continue;}
                    await Collect(f,true);
                }catch(Exception ex){LessonError(ex);}
                finally{EndLesson();}
            }
        }
    }
}
