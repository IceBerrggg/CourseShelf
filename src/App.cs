using System;
using System.IO;
using System.Windows.Forms;
using System.Drawing;
using System.Reflection;
using System.Threading.Tasks;
using System.Threading;
using System.Collections.Generic;
using System.Linq;
using System.Diagnostics;
using System.Web.Script.Serialization;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace CourseShelf {
    static class Program {
        [System.Runtime.InteropServices.DllImport("user32.dll")]static extern bool SetProcessDPIAware();
        [STAThread] static void Main() {
            SetProcessDPIAware();
            System.Net.ServicePointManager.SecurityProtocol=(System.Net.SecurityProtocolType)0;
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            try {
                string mutexName="Local\\CourseShelf.Main."+Application.ProductName;
#if TEST
                if(Environment.GetCommandLineArgs().Contains("--long-local"))mutexName+=".LocalTest";
                if(Environment.GetCommandLineArgs().Contains("--catalog-check"))mutexName+=".CatalogTest";
#endif
                using(var mutex=new Mutex(false,mutexName)) {
                    if(!mutex.WaitOne(0)){MessageBox.Show("课匣已经打开，请查看任务栏。");return;}
                    try{Application.Run(new Desk());}finally{mutex.ReleaseMutex();}
                }
            } catch(Exception ex){Desk.Fatal(ex);}
        }
    }
    class Preferences {
        public string source,label;
        public string root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),"小鹅通课程");
        public string course="",chapter="";
        public List<string> recent=new List<string>();
    }
    class Link { public bool player {get;set;} public string name {get;set;} public string url {get;set;} public string host {get;set;} }
    class PageInfo { public string title {get;set;} public string lesson {get;set;} public Link[] rows {get;set;} }
    class Command { public string source {get;set;} public string label {get;set;} public bool includePlain {get;set;} public int lanes {get;set;} public int speed {get;set;} public bool realtime {get;set;} public string action {get;set;} public string course {get;set;} public string chapter {get;set;} public int[] ids {get;set;} public int id {get;set;} }
    partial class Desk:Form {
        [System.Runtime.InteropServices.DllImport("user32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode)]
        static extern IntPtr SendMessage(IntPtr hwnd,int message,IntPtr wParam,string text);
        static readonly JavaScriptSerializer json=new JavaScriptSerializer {MaxJsonLength=5000000};
        static readonly string dataDir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
#if TEST
            Path.Combine(Application.StartupPath,"tmp-"+Guid.NewGuid().ToString("N").Substring(0,6))
#else
            "CourseShelf"
#endif
        );
        static readonly string prefs=Path.Combine(dataDir,"settings.json");
        Preferences state=new Preferences();
        WebView2 browser=new WebView2(), side=new WebView2();
        CoreWebView2 Web {get{return browser.CoreWebView2;}}
        TextBox address=new TextBox();
        Label status=new Label();
        Button prev,next;
        Dictionary<int,Action> jobs=new Dictionary<int,Action>();
        Dictionary<int,string> saved=new Dictionary<int,string>();
        int sequence,version;
        bool ready,printing;
        Link[] links=new Link[0];
        float scale;
        int Px(int n){return (int)(n*scale);}
        string Resource(string file) {
            using(var reader=new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream(file)))return reader.ReadToEnd();
        }
        public static void Fatal(Exception ex) {
#if TEST
            File.WriteAllText(Path.Combine(Application.StartupPath,"failure.txt"),ex.ToString()); Environment.ExitCode=1;
#else
            MessageBox.Show("启动失败，请检查 Microsoft Edge WebView2 运行时是否已安装，程序文件是否完整。\n"+ex.Message,"课匣",MessageBoxButtons.OK,MessageBoxIcon.Error);
#endif
        }
        public Desk() {
            using(var g=CreateGraphics())scale=g.DpiX/96f;
            AutoScaleMode=AutoScaleMode.None;
            Font=new Font("Microsoft YaHei UI",9f);
            Text="课匣  ·  小鹅通课程归档";
            Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            StartPosition=FormStartPosition.CenterScreen;
            var screen=Screen.FromControl(this).WorkingArea;
            Size=new Size(Math.Min(screen.Width,Px(1420)),Math.Min(screen.Height,Px(890)));
            MinimumSize=new Size(Math.Min(screen.Width,Px(860)),Math.Min(screen.Height,Px(570)));
            BackColor=Color.FromArgb(215,222,224);
            var bar=new Panel {Dock=DockStyle.Top,Height=Px(55),BackColor=Color.FromArgb(24,51,55)};
            var main=new Panel {Dock=DockStyle.Fill};
            var right=new Panel {Dock=DockStyle.Right,Width=Px(374),Padding=new Padding(1,0,0,0)};
            side.Dock=browser.Dock=DockStyle.Fill;
            right.Controls.Add(side);
            main.Controls.Add(browser);main.Controls.Add(right);
            Controls.Add(main);Controls.Add(bar);
            status.Dock=DockStyle.Bottom;status.Height=Px(28);status.BackColor=Color.FromArgb(238,244,243);
            status.Padding=new Padding(Px(14),0,0,0);status.TextAlign=ContentAlignment.MiddleLeft;
            status.ForeColor=Color.FromArgb(46,78,78);status.AutoEllipsis=true;
            Controls.Add(status);
            prev=Nav(bar,"←",8,36,()=>{if(Web.CanGoBack)Web.GoBack();});
            next=Nav(bar,"→",46,36,()=>{if(Web.CanGoForward)Web.GoForward();});
            Nav(bar,"刷新",85,55,()=>{if(IsPage())Web.Reload();else Home();});
            Nav(bar,"首页",143,56,Home);
            var box=new Panel{Left=Px(210),Top=Px(10),Height=Px(35),Width=bar.Width-Px(310),BackColor=Color.White,Anchor=AnchorStyles.Left|AnchorStyles.Top|AnchorStyles.Right};
            address.BorderStyle=BorderStyle.None;address.Font=new Font("Microsoft YaHei UI",10);
            address.SetBounds(Px(10),(box.Height-address.PreferredHeight)/2,box.Width-Px(20),address.PreferredHeight);
            address.Anchor=AnchorStyles.Left|AnchorStyles.Top|AnchorStyles.Right;
            address.KeyDown+=(s,e)=>{if(e.KeyCode==Keys.Enter){e.SuppressKeyPress=true;Go();}};
            address.Enter+=(s,e)=>BeginInvoke((Action)address.SelectAll);
            box.Controls.Add(address);bar.Controls.Add(box);
            var go=Nav(bar,"打开",0,78,Go);go.Left=bar.Width-Px(89);go.Anchor=AnchorStyles.Top|AnchorStyles.Right;
            go.BackColor=Color.FromArgb(48,128,114);
            KeyPreview=true;
            KeyDown+=(s,e)=>{if(e.Control && e.KeyCode==Keys.L){address.Focus();address.SelectAll();e.SuppressKeyPress=true;}};
            bar.Enabled=false;
            Shown+=async(s,e)=>{
                try {await Init();bar.Enabled=true;SendMessage(address.Handle,0x1501,new IntPtr(1),"粘贴小鹅通课程或店铺网址，按 Enter 打开");}
                catch(Exception ex){Fatal(ex);Close();}
            };
            FormClosing+=(s,e)=>{
                if(jobs.Count>0 || printing || run!=null){e.Cancel=true;Hint("还有任务正在处理，请等待完成或停止整课归档后再关闭。");return;}
                if(ready)Persist();
            };
#if TEST
            if(!Environment.GetCommandLineArgs().Contains("--interactive")){ShowInTaskbar=false;Opacity=0;}
            else Text="课匣 · 登录后返回课程目录，将自动测试一个 3 小时以上的视频";
#endif
        }
        Button Nav(Panel p,string label,int left,int width,Action click) {
            var b=new Button{Text=label,Left=Px(left),Width=Px(width),Height=Px(35),Top=Px(10),FlatStyle=FlatStyle.Flat,ForeColor=Color.White,Cursor=Cursors.Hand};
            b.FlatAppearance.BorderSize=0;
            b.FlatAppearance.MouseOverBackColor=Color.FromArgb(54,101,99);
            if(width==36)b.Font=new Font("Segoe UI",14);
            b.Click+=(s,e)=>click();p.Controls.Add(b);return b;
        }
        void Hint(string msg){status.Text=msg;}
        void Send(object msg){if(ready && !IsDisposed)side.CoreWebView2.PostWebMessageAsJson(json.Serialize(msg));}
        void Error(string msg){Hint(msg);Send(new{kind="error",msg});}
        void Settings(){Send(new{kind="settings",state,source=CourseUrl});}
        void Persist() {
            try{File.WriteAllText(prefs,json.Serialize(state));}catch(Exception ex){Hint("设置未保存  "+ex.Message);}
        }
        Folder Current() {
            if(string.IsNullOrWhiteSpace(state.course))throw new IOException("请先在右侧填写课程名称。");
            return new Folder(state.root,state.course,state.chapter);
        }
        void Remember(Folder f){
            state.recent.Remove(f.course); state.recent.Insert(0,f.course);
            state.recent=state.recent.Take(24).ToList();
            Send(new{kind="recent",recent=state.recent});Persist();
        }
        bool IsPage(){return Web!=null && (Web.Source.StartsWith("https://")||Web.Source.StartsWith("http://"));}
        void Home(){Web.NavigateToString(Resource("home.html"));address.Clear();address.Focus();}
        void Go(){
            try{
                string raw=address.Text.Trim();
                if(raw.Length==0){Hint("请粘贴课程或店铺网址。");address.Focus();return;}
                if(!raw.Contains("://"))raw="https://"+raw;
                var uri=Folder.WebUrl(raw);
                if(uri.HostNameType==UriHostNameType.Dns && !uri.Host.Contains(".") && !uri.IsLoopback)throw new IOException("请输入完整的课程网址。");
                Web.Navigate(uri.AbsoluteUri);browser.Focus();
            }catch(Exception ex){Error(ex.Message);}
        }
        async Task Init(){
            Directory.CreateDirectory(dataDir);
            if(File.Exists(prefs)){
                try{var p=json.Deserialize<Preferences>(File.ReadAllText(prefs));if(p!=null && Path.IsPathRooted(p.root)&&p.recent!=null)state=p;}catch{}
            }
            Hint("正在启动内置浏览器…");
            var browserPath=Path.Combine(dataDir,"Browser");
#if TEST
            if(Environment.GetCommandLineArgs().Contains("--catalog-check")) browserPath=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CourseShelf","Browser");
#endif
            var env=await CoreWebView2Environment.CreateAsync(null,browserPath);
            await side.EnsureCoreWebView2Async(env);
            await browser.EnsureCoreWebView2Async(env);
            browser.AllowExternalDrop=side.AllowExternalDrop=false;
            var panel=side.CoreWebView2;
            panel.Settings.AreDevToolsEnabled=false;
            panel.Settings.AreDefaultContextMenusEnabled=false;
            panel.Settings.IsZoomControlEnabled=false;
            panel.Settings.AreBrowserAcceleratorKeysEnabled=false;
            panel.Settings.AreHostObjectsAllowed=false;
            panel.NavigationStarting+=(s,e)=>{if(ready)e.Cancel=true;};
            panel.NewWindowRequested+=(s,e)=>e.Handled=true;
            panel.WebMessageReceived+=(s,e)=>{
                if(e.Source!="about:blank")return;
                string raw=e.WebMessageAsJson;
                BeginInvoke((Action)(()=>ProcessMessage(raw)));
            };
            Web.Settings.IsWebMessageEnabled=false;
            Web.Settings.AreHostObjectsAllowed=false;
            Web.Settings.IsPasswordAutosaveEnabled=false;
            Web.Settings.IsGeneralAutofillEnabled=false;
            Web.NewWindowRequested+=(s,e)=>{
                e.Handled=true;
                if(e.Uri.StartsWith("http://")||e.Uri.StartsWith("https://"))Web.Navigate(e.Uri);
                else Hint("请在当前窗口打开课程或下载附件。");
            };
            Web.LaunchingExternalUriScheme+=(s,e)=>{e.Cancel=true;Hint("已阻止网页启动外部应用，请使用网页端登录和学习。");};
            Web.NavigationStarting+=(s,e)=>{
                if(e.Uri.StartsWith("file:",StringComparison.OrdinalIgnoreCase)){e.Cancel=true;return;}
                hlsSources.Clear();loading=true;
                Hint("正在打开网页…");
            };
            Web.SourceChanged+=(s,e)=>{
                hlsSources.Clear();version++;links=new Link[0];address.Text=IsPage()?Web.Source:"";
                Send(new{kind="page",active=IsPage()});
            };
            Web.HistoryChanged+=(s,e)=>{prev.Enabled=Web.CanGoBack;next.Enabled=Web.CanGoForward;};
            Web.NavigationCompleted+=(s,e)=>{
                loading=false;
                if(e.IsSuccess)Hint(IsPage()?"请确认地址栏中的店铺域名，再按网页提示登录。可直接点击网页下载按钮，或在右侧查找文件。":"将已购课程的网址粘贴到顶部地址栏，按 Enter 打开。");
                else if(e.WebErrorStatus!=CoreWebView2WebErrorStatus.OperationCanceled)Hint("网页未能打开  "+e.WebErrorStatus+"。请检查网址或网络。");
            };
            Web.DownloadStarting+=OnDownload;
            Web.WebResourceResponseReceived+=ObservePlaylist;
#if TEST
            InstallFixture(env);
#endif
            var origin=new Uri(CourseUrl).GetLeftPart(UriPartial.Authority);
            CourseName=SourceName();
            playlistScript=await Web.AddScriptToExecuteOnDocumentCreatedAsync(Resource("playlist.js")+"("+json.Serialize(origin)+");");
            panel.NavigateToString(Resource("side.html"));
            Home();
        }
        async void ProcessMessage(string raw){
            try{
                Command m=json.Deserialize<Command>(raw);
                if(m.action=="ready"){
                    ready=true;Settings();Send(new{kind="page",active=IsPage()});
#if TEST
                    await RunTests();
#endif
                    return;
                }
                if(!ready)return;
                if(run!=null && !new[]{"mark","halt","skip","return","report","show","stop","open"}.Contains(m.action))return;
                if(m.action=="whole"||m.action=="fromHere"||m.action=="outline"||m.action=="return")await SelectCourse(m);
                if(m.action=="whole"||m.action=="fromHere"||m.action=="record"){
                    quality=m.lanes>=0;
                    lanes=m.lanes>0?Math.Min(8,m.lanes):Math.Min(8,Math.Max(2,Environment.ProcessorCount/3));
                    speed=quality?1:(m.speed>=1&&m.speed<=4||m.speed==6||m.speed==8)?m.speed:1;
                }
                switch(m.action){
                    case "mark":await MarkRow();break;
                    case "whole":case "fromHere":realTime=m.realtime;await RunCourse(m.action=="fromHere");break;
                    case "outline":await RunCourse(false,true);break;
                    case "skip":SkipLesson(m.id);break;
                    case "record":realTime=m.realtime;await SinglePlayback();break;
                    case "halt":StopCourse();break;
                    case "return":if(run==null||waiting)Web.Navigate(CourseUrl);break;
                    case "report":if(reportFile!=null && File.Exists(reportFile))Process.Start(new ProcessStartInfo("explorer.exe","/select,\""+reportFile+"\""){UseShellExecute=false});break;
                    case "fields":state.course=m.course??"";state.chapter=m.chapter??"";return;
                    case "choose":
                        using(var dialog=new FolderBrowserDialog{Description="选择课程资料的保存位置",SelectedPath=state.root})
                            if(dialog.ShowDialog(this)==DialogResult.OK){state.root=dialog.SelectedPath;Persist();Settings();}
                        break;
                    case "open":
                        var dest=string.IsNullOrWhiteSpace(state.course)?state.root:(String.IsNullOrWhiteSpace(state.chapter)?Path.Combine(state.root,Current().course):Current().Dir);
                        Directory.CreateDirectory(dest);ShowFolder(dest);break;
                    case "show":if(saved.ContainsKey(m.id))ShowFolder(Path.GetDirectoryName(saved[m.id]));break;
                    case "stop":if(jobs.ContainsKey(m.id))jobs[m.id]();break;
                    case "scan":case "title":await Scan(m.action);break;
                    case "take":
                        var target=Current();
                        var files=m.ids.Distinct().Where(i=>i>=0 && i<links.Length).Select(i=>links[i]).ToArray();
                        foreach(var item in files)Queue(target,item,null);
                        break;
                    case "import":
                        var folder=Current();
                        using(var d=new OpenFileDialog{Multiselect=true,Title="复制文件到当前章节（保留原件）",Filter="课程文件|*.mp4;*.m4v;*.webm;*.mov;*.avi;*.flv;*.mkv;*.wmv;*.mpg;*.mpeg;*.pdf;*.doc*;*.xls*;*.ppt*;*.txt;*.md;*.csv;*.rtf;*.epub;*.zip;*.rar;*.7z;*.png;*.jpg;*.jpeg;*.mp3;*.wav;*.m4a|所有文件|*.*"})
                            if(d.ShowDialog(this)==DialogResult.OK)foreach(var path in d.FileNames)Queue(folder,new Link{name=Path.GetFileName(path)},path);
                        break;
                    case "bookmark":case "pdf":await SavePage(m.action=="pdf");break;
                    case "clear":
                        if(jobs.Count>0||printing)throw new IOException("请等保存任务结束后再清除登录信息。");
                        if(MessageBox.Show(this,"清除内置浏览器所有店铺的登录状态、缓存和浏览记录？本地课程文件会保留。","清除浏览数据",MessageBoxButtons.OKCancel)==DialogResult.OK){
                            Home();await Web.Profile.ClearBrowsingDataAsync();Hint("内置浏览器的数据已清除。");
                        }break;
                }
            }catch(Exception ex){Error(ex.Message);}
        }
        void ShowFolder(string dir){
            if(!Directory.Exists(dir))throw new IOException("文件夹已被移动或删除。");
            Process.Start(new ProcessStartInfo("explorer.exe","\""+dir+"\""){UseShellExecute=false});
        }
        async Task Scan(string action){
            if(!IsPage())throw new IOException("请先在上方打开课程网页。");
            int page=version;
            var detail=json.Deserialize<PageInfo>(await Web.ExecuteScriptAsync(Resource("scan.js")));
            if(page!=version || detail==null)throw new IOException("网页有变化，请等加载完成后重新查找。");
            if(action=="title"){
                state.course=detail.title??"";state.chapter=detail.lesson??"";Settings();return;
            }
            if(string.IsNullOrWhiteSpace(state.course)){state.course=detail.title??"";if(string.IsNullOrWhiteSpace(state.chapter))state.chapter=detail.lesson??"";Settings();}
            links=detail.rows;
            Send(new{kind="found",names=links.Select(x=>x.name).ToArray(),hosts=links.Select(x=>x.host).ToArray()});
        }
        async Task SavePage(bool pdf) {
            if(!IsPage())throw new IOException("请先打开要保存的课程网页。");
            Folder f=Current();
            string name=Folder.Clean(Web.DocumentTitle,f.chapter,95)+(pdf?".pdf":".url");
            string url=Folder.BookmarkUrl(Web.Source);
            if(pdf && printing)throw new IOException("正在导出 PDF，请稍候。");
            int id=++sequence;
            string stage=f.Stage();
            if(pdf)printing=true;
            Update(id,name,"正在保存",null,false);
            try{
                if(pdf){
                    var settings=Web.Environment.CreatePrintSettings();
                    settings.ShouldPrintBackgrounds=true;settings.ShouldPrintHeaderAndFooter=false;
                    if(!await Web.PrintToPdfAsync(stage,settings))throw new IOException("网页未能导出，请使用页面提供的下载按钮。");
                }else File.WriteAllText(stage,"[InternetShortcut]\r\nURL="+url+"\r\n",System.Text.Encoding.ASCII);
                await Finish(id,f,stage,name,!pdf);
            }catch(Exception ex){Fail(id,name,stage,ex.Message);}
            finally{if(pdf)printing=false;}
        }
        void Update(int id,string name,string msg,int? progress=null,bool stop=true,bool done=false,bool failed=false){
            Send(new{kind="task",id,name,msg,progress,stop,done,failed});
        }
        async Task Finish(int id,Folder f,string stage,string name,bool bookmark=false){
            Update(id,name,"正在检查文件",null,false);
            if(!bookmark&&f.lesson!=""){
                var category=Folder.TypeOf(name);
                if(f.media!=""&&category!=f.media)throw new IOException("下载类型与课时不符，文件未归档。");
                var title=MatchTitle(Web.DocumentTitle);
                if(title!=MatchTitle(f.lesson)&&title!=MatchTitle(f.lesson)+"小鹅通")throw new IOException("网页标题发生变化，已停止本项归档。");
                if(File.Exists(f.Target(f.LessonName(category=="视频"?".mp4":Path.GetExtension(name)))))throw new ExistingFile();
                if(category=="文档"){
                    string hash=await Task.Run(()=>{using(var input=File.OpenRead(stage))using(var h=System.Security.Cryptography.SHA256.Create())return Convert.ToBase64String(h.ComputeHash(input));});
                    string prior;
                    if(documentHashes.TryGetValue(hash,out prior)&&prior!=f.lesson)throw new IOException("与“"+prior+"”内容相同，请核对网页，未重复保存。");
                    documentHashes[hash]=f.lesson;
                }
                name=f.LessonName(Path.GetExtension(name));
            }
            string prepared=stage;
            Folder.Result result;
            try{
                if(!bookmark&&Folder.TypeOf(name)=="视频"){
                    var ct=run==null?CancellationToken.None:run.Token;
                    Update(id,name,"正在检查并转换为 MP4",null,false);
                    prepared=await Task.Run(()=>Video.Prepare(f,stage,name,ct));
                    if(run!=null&&quality){
                        Update(id,name,"正在核对 30 fps，保留原音轨",null,false);
                        string nextFile=await Task.Run(()=>Video.File30(f,prepared,ct));
                        if(nextFile!=prepared&&prepared!=stage)Folder.Discard(prepared);
                        prepared=nextFile;
                    }
                    name=Path.ChangeExtension(name,".mp4");
                }
                if(run!=null)run.Token.ThrowIfCancellationRequested();
                result=await Task.Run(()=>f.Commit(prepared,name,bookmark));
                if(result.duplicate&&f.lesson!="")throw new ExistingFile();
            }finally{if(prepared!=stage){Folder.Discard(stage);Folder.Discard(prepared);}}
            saved[id]=result.path; Remember(f);
            string info=(result.duplicate?"已跳过重复文件":"已保存")+" · "+f.course+" / "+f.chapter;
            Update(id,Path.GetFileName(result.path),info,100,false,true);
            Hint((result.duplicate?"文件已存在  ":"已保存  ")+result.path);
        }
        void Fail(int id,string name,string stage,string reason){
            Folder.Discard(stage);
            Update(id,name,reason,null,false,false,true);Hint(reason);
        }
        void Progress(int id,string name,long bytes,long? total){
            int? percent=total>0?(int?)Math.Min(100,100.0*bytes/total.Value):null;
            string value=bytes<1048576?(bytes/1024)+" KB":(bytes/1048576.0).ToString("F1")+" MB";
            Update(id,name,value+(percent.HasValue?" · "+percent+"%":" …"),percent);
        }
        readonly SemaphoreSlim slots=new SemaphoreSlim(2);
        async void Queue(Folder f,Link link,string local){
            int id=++sequence;
            string stage=null,name=link.name;
            using(var token=new CancellationTokenSource()){
                jobs[id]=()=>token.Cancel(); Update(id,name,"等待保存");
                try{
                    await slots.WaitAsync(token.Token);
                    try{
                        stage=f.Stage();
                        Update(id,name,local==null?"正在连接":"正在复制");
                        Action<long,long?> report=(b,t)=>BeginInvoke((Action)(()=>{if(jobs.ContainsKey(id))Progress(id,name,b,t);}));
                        if(local==null)name=await Folder.Fetch(link.url,name,stage,report,token.Token);
                        else{
                            Folder.TypeOf(name);
                            using(var input=File.OpenRead(local))await Folder.Copy(input,stage,input.Length,report,token.Token);
                        }
                        token.Token.ThrowIfCancellationRequested();
                        await Finish(id,f,stage,name);
                    }finally{slots.Release();}
                }catch(Exception ex){Fail(id,name,stage,token.IsCancellationRequested?"已取消":ex.Message);}
                finally{jobs.Remove(id);}
            }
        }
        void OnDownload(object sender,CoreWebView2DownloadStartingEventArgs e) {
            e.Handled=true;
            var request=ticket;
            if(run!=null && (request==null||request.started||run.IsCancellationRequested)){e.Cancel=true;return;}
            if(request!=null)request.started=true;
            var deferral=e.GetDeferral();
            BeginInvoke((Action)(()=>{
                string stage=null;
                try{
                    Folder f=request==null?Current():request.dest;
                    var op=e.DownloadOperation;
                    string name=Folder.NormalizeFile(Path.GetFileName(e.ResultFilePath),op.MimeType);
                    if(request!=null && (!Wanted(name)||run==null||run.IsCancellationRequested))throw new IOException("已跳过非视频、PPT 或 PDF 的下载，或任务已停止。");
                    if(request!=null&&f.lesson!=""&&File.Exists(f.Target(f.LessonName(Folder.TypeOf(name)=="视频"?".mp4":Path.GetExtension(name)))))throw new ExistingFile();
#if !TEST
                    if(request==null && MessageBox.Show(this,"将此文件归档到当前章节？\n\n"+name+"\n\n"+f.Dir+"\\"+Folder.TypeOf(name),"网页下载",MessageBoxButtons.OKCancel,MessageBoxIcon.Question)!=DialogResult.OK){e.Cancel=true;return;}
#endif
                    stage=f.Stage();e.ResultFilePath=stage;
                    int id=++sequence;
                    jobs[id]=()=>op.Cancel();Update(id,name,"网页下载中");
                    bool finished=false;
                    var watch=Stopwatch.StartNew();
                    op.BytesReceivedChanged+=(a,b)=>{if(!finished&&watch.ElapsedMilliseconds>250){Progress(id,name,op.BytesReceived,(long?)op.TotalBytesToReceive);watch.Restart();}};
                    op.StateChanged+=async(a,b)=>{
                        if(finished||op.State==CoreWebView2DownloadState.InProgress)return;
                        finished=true;
                        try{
                            if(op.State!=CoreWebView2DownloadState.Completed)throw new IOException("下载中断 · "+op.InterruptReason);
                            await Finish(id,f,stage,name);
                            if(request!=null)request.completion.TrySetResult(saved[id]);
                        }catch(Exception ex){Fail(id,name,stage,ex.Message);if(request!=null)request.completion.TrySetException(ex);}
                        finally{jobs.Remove(id);}
                    };
                }catch(Exception ex){e.Cancel=true;Folder.Discard(stage);if(request!=null)request.completion.TrySetException(ex);else Error(ex.Message+" 请在网页上重新点击下载。");}
                finally{deferral.Complete();}
            }));
        }
    }
}
