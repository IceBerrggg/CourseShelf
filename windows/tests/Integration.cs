using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
namespace CourseShelf {
    partial class Desk {
        TcpListener listener;
        string site;
        volatile bool authorized;
        volatile bool unusualLayout;
        string pdfPath;
        int activeParts,firstPartHits;
        volatile bool parallelParts;
        volatile bool slowParts;
        static string At(string name){return Path.Combine(Application.StartupPath,name);}
        void Log(string line){File.AppendAllText(At("test.log"),line+"\r\n");}
        void Assert(bool ok,string text){
            if(!ok)throw new Exception(text+" : "+status.Text);
            Log("PASS "+text);
        }
        void InstallFixture(CoreWebView2Environment env){
            File.WriteAllText(At("test.log"),"Ready "+dataDir+"\r\n");
            listener=new TcpListener(IPAddress.Loopback,0);
            listener.Start();
            site="http://127.0.0.1:"+((IPEndPoint)listener.LocalEndpoint).Port+"/";
            state.root=Path.Combine(dataDir,"中文资料");
            Task.Run(async()=>{
                while(true){
                    TcpClient client;
                    try{client=await listener.AcceptTcpClientAsync();}catch{return;}
                    ServeFixture(client);
                }
            });
        }
        // Browsers can preconnect without immediately issuing a request.
        async void ServeFixture(TcpClient client){
            try{
                    using(client)using(var stream=client.GetStream()){
                        try{
                            var reader=new StreamReader(stream);
                            string first=await reader.ReadLineAsync();
                            if(first==null)return;
                            bool signedIn=false;string line;
                            int range=-1;
                            while(!string.IsNullOrEmpty(line=await reader.ReadLineAsync())){
                                if(line.StartsWith("Cookie:")&&line.Contains("fixture=member"))signedIn=true;
                                if(line.StartsWith("Range: bytes="))range=int.Parse(line.Substring(13).Split('-')[0]);
                            }
                            string path=first.Split(' ')[1].Split('?')[0];
                            string type="text/html; charset=UTF-8",extra="";
                            byte[] bytes=Encoding.UTF8.GetBytes(@"<!doctype html><meta charset=utf-8><title>示例课堂 - 小鹅通</title><h1>数学课</h1><div class='chapter'><b class='active'>第一节</b></div>
                            <video controls preload='none' title='课程视频' src='short.mp4'></video>
                            <video controls controlslist='nodownload' preload='none' src='restricted.mp4'></video>
                            <a href='doc.txt'>测试讲义</a><a hidden href='hide.pdf'>隐藏</a>
                            <a href='doc.txt'>测试讲义</a><a href='bad.pdf'>错误响应</a><a href='no.m3u8'>无关链接</a>
                            <button id='native' onclick=""let a=document.createElement('a');a.href='/doc.txt';a.download='课件.txt';a.click()"">下载</button>");
                            if(path=="/p/course/video/long")bytes=Encoding.UTF8.GetBytes(@"<meta charset=utf-8><title>本地长视频测试</title><video width='480' preload='metadata' src='/clock.mp4'></video><script>fetch('/clock.m3u8')</script>");
                            if(path=="/clock.mp4"){
                                using(var input=File.OpenRead(At(@"long\clock.mp4"))){
                                    byte[] h=Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nConnection: close\r\nContent-Type: video/mp4\r\nContent-Length: "+input.Length+"\r\n\r\n");
                                    await stream.WriteAsync(h,0,h.Length);
                                    await input.CopyToAsync(stream);
                                }
                                return;
                            }
                            if(path=="/clock.m3u8"){type="application/vnd.apple.mpegurl";bytes=File.ReadAllBytes(At(@"long\clock.m3u8"));}
                            if(System.Text.RegularExpressions.Regex.IsMatch(path,@"^/part\d{4}\.ts$")){
                                type="video/mp2t";bytes=File.ReadAllBytes(At(Path.Combine("long",path.Substring(1))));
                            }
                            if(path=="/p/course/video/hls")bytes=Encoding.UTF8.GetBytes(@"<meta charset=utf-8><title>高速测试</title><video width='480' preload='auto' src='/playback.mp4'></video><script>fetch('/demo.m3u8')</script>");
                            if(path=="/p/course/video/xhr")bytes=Encoding.UTF8.GetBytes(@"<meta charset=utf-8><title>测试课 - 小鹅通</title>
                                <script>
                                const url='../../../manifest?name=demo.M3U8';
                                for(let i=0;i<2;i++){
                                    const x=new XMLHttpRequest();x.open('GET',url);x.responseType='arraybuffer';x.send();
                                }
                                fetch(new Request('/other?name=bad.m3u8')).then(r=>r.text()).then(t=>window.readable=t==='not a playlist');
                                </script><h1>课程名</h1><div class='lesson-title__text'>脚本测试</div>
                                <video width='480' preload='auto' src='/playback.mp4'></video>");
                            if(path=="/manifest"){type="application/octet-stream";bytes=File.ReadAllBytes(At("demo.m3u8"));}
                            if(path=="/other"){type="text/plain";bytes=Encoding.UTF8.GetBytes("not a playlist");}
                            if(path=="/demo.m3u8"){
                                type="application/vnd.apple.mpegurl";
                                bytes=Encoding.UTF8.GetBytes(File.ReadAllText(At("demo.m3u8")).Replace("#EXTM3U","#EXTM3U\n#EXT-X-KEY:METHOD=NONE"));
                            }
                            if(System.Text.RegularExpressions.Regex.IsMatch(path,@"^/seg\d{3}\.ts$")){
                                if(path=="/seg000.ts"&&System.Threading.Interlocked.Increment(ref firstPartHits)==1){
                                    byte[] busy=Encoding.ASCII.GetBytes("HTTP/1.1 503 Busy\r\nConnection: close\r\nContent-Length: 0\r\n\r\n");
                                    await stream.WriteAsync(busy,0,busy.Length);
                                    return;
                                }
                                if(System.Threading.Interlocked.Increment(ref activeParts)>1)parallelParts=true;
                                await Task.Delay(slowParts?1800:(path=="/seg001.ts"?180:55));
                                System.Threading.Interlocked.Decrement(ref activeParts);
                                type="video/mp2t";bytes=File.ReadAllBytes(At(path.Substring(1)));
                            }
                            if(path=="/playback.mp4"||path=="/playback30.mp4"){
                                bytes=File.ReadAllBytes(At(path=="/playback30.mp4"?"playback30.mp4":"playback.mp4"));
                                int start=Math.Max(0,range);
                                string h=range<0?"200 OK":"206 Partial Content\r\nContent-Range: bytes "+start+"-"+(bytes.Length-1)+"/"+bytes.Length;
                                byte[] headerBytes=Encoding.ASCII.GetBytes("HTTP/1.1 "+h+"\r\nAccept-Ranges: bytes\r\nConnection: close\r\nContent-Length: "+(bytes.Length-start)+"\r\nContent-Type: video/mp4\r\n\r\n");
                                await stream.WriteAsync(headerBytes,0,headerBytes.Length);
                                await stream.WriteAsync(bytes,start,bytes.Length-start);
                                return;
                            }
                            if(path=="/p/course/video/record")bytes=Encoding.UTF8.GetBytes(@"<meta charset=utf-8><title>实时测试</title><video width='480' preload='auto' src='/playback.mp4'></video>");
                            if(path=="/p/course/video/record"&&File.Exists(At("playback30.mp4")))bytes=Encoding.UTF8.GetBytes(@"<meta charset=utf-8><title>实时测试</title><video width='480' preload='auto' src='/playback30.mp4'></video>");
                            if(path=="/short.mp4"){type="video/mp4";bytes=File.ReadAllBytes(At("sample.mp4"));}
                            if(path=="/doc.txt"||path=="/slow.txt"){type="text/plain";bytes=Encoding.UTF8.GetBytes("第一节 课件内容");}
                            if(path=="/bad.pdf")type="application/octet-stream";
                            if(path=="/p/course/ecourse/course_demo"){
                                extra="Cache-Control: no-store\r\n";
                                if(authorized)extra+="Set-Cookie: fixture=member; HttpOnly; Path=/\r\n";
                                bytes=Encoding.UTF8.GetBytes(!authorized?"<meta charset=utf-8>购买后查看全部课程":@"<!doctype html><meta charset=utf-8>
                                <div class='catalog_box'>2027-03-31 00:00 到期
                                <div id='tabs'></div><main id='panel'></main></div>
                                <script>
                                const data=[
                                  [['01. 导论','视频','video/a'],['02. 讲义','文档','document/pdf'],['头部说明','文档','bad'],['1. 单位','文档','bad']],
                                  [['01. 第二讲','文档','document/b'],['100. 录播','视频','video/clip'],['02.缺空格','文档','bad']],
                                  [['01. 附录','文档','document/c'],['05. 实时测试','视频','video/record'],['04. 高速测试','视频','video/hls'],['02. 仅在线','视频','video/restricted'],['03. 错误页面','文档','document/wrong']]
                                ];
                                ['基础课','强化课','冲刺课'].forEach((name,i)=>{
                                   let box=document.createElement('div');box.className='subcourse-card__wrapper';
                                   box.innerHTML='<div class=subcourse-card__title>零壹408'+name+'</div>共 '+data[i].filter(r=>/^[0-9]{2,}\. /.test(r[0])).length+' 小节';
                                   tabs.append(box);
                                   box.onmousedown=()=>{
                                     [...tabs.children].forEach(c=>c.classList.toggle('subcourse-card__selected',c===box));
                                     let count=data[i].filter(r=>/^[0-9]{2,}\. /.test(r[0])).length;
                                     panel.innerHTML='<div class=chapter_box><div class=chapter_title>计算机'+name+'('+count+'小节)</div><div hidden></div></div>';
                                     panel.querySelector('.chapter_title').onclick=e=>{
                                       let list=e.target.nextElementSibling;list.hidden=false;
                                       list.innerHTML='';
                                       data[i].forEach(([title,kind,path])=>{
                                         let row=document.createElement('div');row.className='sections_list_item';
                                         row.innerHTML='<div class=sections_title_info>'+title+'</div><span class=secitons_type_content>'+kind+'</span>';
                                         row.onclick=()=>location.href='/p/course/'+path;list.append(row);
                                       })
                                     }
                                   };
                                   if(!i)box.onmousedown();
                                });
                                </script>");
                            }
                            if(path=="/p/course/ecourse/course_demo"&&unusualLayout)
                                bytes=Encoding.UTF8.GetBytes(@"<meta charset=utf-8><main class='odd'><div class='tiles'>
                                <div class='tile' onclick=""location.href='/p/course/document/b'""><span>01. 第二讲</span></div>
                                <div class='tile' onclick=""location.href='/p/course/document/c'""><span>02. 附录</span></div></div></main>");
                            if(path=="/p/course/video/a")bytes=Encoding.UTF8.GetBytes(@"<meta charset=utf-8><title>导论</title><video controls preload='none' title='导论' src='/short.mp4'></video>");
                            if(path=="/p/course/document/pdf")bytes=Encoding.UTF8.GetBytes(@"<meta charset=utf-8><title>讲义</title><a href='/a.pdf'>导论讲义.pdf</a>");
                            if(path=="/p/course/video/clip")bytes=Encoding.UTF8.GetBytes(@"<meta charset=utf-8><title>录播</title><a href='/short.webm'>录像</a>");
                            if(path=="/short.webm"){type="video/webm";bytes=File.ReadAllBytes(At("sample.webm"));}
                            if(path=="/p/course/document/b")bytes=Encoding.UTF8.GetBytes(@"<meta charset=utf-8><title>第二讲</title><button onclick=""let a=document.createElement('a');a.download='课件.ppt';a.href='/b.ppt';a.click()"">下载课件</button>");
                            if(path=="/p/course/document/c")bytes=Encoding.UTF8.GetBytes(@"<meta charset=utf-8><title>附录</title><a download='附录.pptx' href='/c.pptx'>下载</a>");
                            if(path=="/p/course/document/wrong")bytes=Encoding.UTF8.GetBytes(@"<meta charset=utf-8><title>其他课</title><a href='/a.pdf'>错误讲义.pdf</a>");
                            if(path=="/p/course/video/restricted")bytes=Encoding.UTF8.GetBytes(@"<meta charset=utf-8><title>仅在线</title>仅在线<video controls controlslist='nodownload' preload='none' src='/short.mp4'></video>");
                            if(path=="/a.pdf"&&signedIn){type="application/pdf";bytes=File.ReadAllBytes(pdfPath);}
                            if(path=="/b.ppt"&&signedIn){type="application/vnd.ms-powerpoint";bytes=new byte[]{208,207,17,224,161,177,26,225,0,0,0,0};}
                            if(path=="/c.pptx"&&signedIn){type="application/vnd.openxmlformats-officedocument.presentationml.presentation";bytes=new byte[]{80,75,5,6,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0};}
                            byte[] header=Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nConnection: close\r\nContent-Length: "+bytes.Length+"\r\nContent-Type: "+type+"\r\n"+extra+"\r\n");
                            await stream.WriteAsync(header,0,header.Length);
                            if(path=="/slow.txt")await Task.Delay(2000);
                            await stream.WriteAsync(bytes,0,bytes.Length);
                        }catch{}
                    }
            }catch(Exception ex){Log("Fixture connection: "+ex.Message);}
        }
        async Task Until(Func<bool> f,string label){
            for(int i=0;i<120 && !f();i++)await Task.Delay(100);
            Assert(f(),label);
        }
        async Task CaptureView(CoreWebView2 view,string name) {
            using(var f=File.Create(At(name)))await view.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,f);
        }
        async Task TestVod(){
            var uri=new Uri(site+"demo.m3u8");
            var body=File.ReadAllText(At("demo.m3u8"));
            Assert(Vod.Parse(uri,body).parts.Count==16,"VOD playlist with 16 relative segments");
            const string none="#EXT-X-KEY:METHOD=NONE";
            string clear=body.Replace("#EXTM3U","#EXTM3U\n"+none);
            var plain=Vod.Parse(uri,clear);
            Assert(plain.explicitClear&&plain.parts.Count==16,"explicit clear VOD accepted");
            foreach(var tag in new[]{"#EXT-X-KEY:METHOD=AES-128","#EXT-X-KEY:METHOD=SAMPLE-AES",
                "#EXT-X-SESSION-KEY:METHOD=NONE","#EXT-X-SESSION-KEY:METHOD=SAMPLE-AES",
                none+",URI=\"not-for-logs\"",none+",METHOD=AES-128","#EXT-X-KEY:METHOD=UNKNOWN",
                "#EXT-X-KEY:","#EXT-X-KEY:METHOD=none"}){
                foreach(var playlist in new[]{clear.Replace(none,tag+"\n"+none),clear+"\n"+tag}){
                    bool blocked=false;
                    try{Vod.Parse(uri,playlist);}
                    catch(UnauthorizedAccessException ex){blocked=!ex.Message.Contains("not-for-logs");}
                    if(!blocked)throw new Exception("protected or ambiguous declaration mishandled");
                }
            }
            Assert(true,"mixed, session and ambiguous declarations blocked without exposing tag parameters");
            Assert(Vod.Parse(uri,body.Replace("#EXT-X-ENDLIST",""))==null&&
                Vod.Parse(uri,body.Replace("seg000.ts","https://invalid.example/other.ts"))==null&&
                Vod.Parse(uri,body.Replace("seg000.ts","#EXT-X-BYTERANGE:100\nseg000.ts"))==null,"live, foreign and partial segments rejected");
            var ui=side.CoreWebView2;
            firstPartHits=0;parallelParts=false;
            Web.Navigate(site+"p/course/video/hls");
            await Until(()=>Web.DocumentTitle=="高速测试"&&!loading&&hlsSources.Count==1,"detected playlist on current page");
            await Task.Delay(350);
            var sniff=await PlayerSources();
            Assert(sniff.items.Length==1&&sniff.items[0].plain&&sniff.items[0].transport=="Fetch","document-start Fetch captured a standard list");
            var watch=System.Diagnostics.Stopwatch.StartNew();
            await ui.ExecuteScriptAsync("$('realtime').checked=false;$('record').click()");
            await Until(()=>run!=null,"fast download started");
            await Until(()=>run==null,"fast download ended");
            Log(status.Text+" in "+watch.Elapsed.TotalSeconds+" s for 32 s VOD");
            Assert(fileCount==1&&saved.ContainsKey(sequence)&&saved[sequence].EndsWith("高速测试.mp4")&&parallelParts&&firstPartHits==2,"concurrent, retry, ordered mux, validated tracks with recording disabled");
            Assert(saveMethod.Contains("METHOD=NONE"),"explicit clear playlist saved as MP4");
            Log(saved[sequence]);
            await ui.ExecuteScriptAsync("$('record').click()");
            await Until(()=>run==null&&skipped==1&&fileCount==0,"same-name HLS skipped");
            state.chapter="取消下载测试";Settings();
            slowParts=true;
            await ui.ExecuteScriptAsync("$('record').click()");
            await Until(()=>run!=null&&activeParts>0,"download running");
            await ui.ExecuteScriptAsync("$('halt').click()");
            await Until(()=>run==null,"download cancelled");
            Assert(fileCount==0&&!Directory.EnumerateFiles(state.root,".part-*.tmp",SearchOption.AllDirectories).Any(),"cancel left no partial MP4");
            slowParts=false;state.chapter="";Settings();
            Web.Navigate(site+"p/course/video/xhr");
            await Until(()=>Web.DocumentTitle=="测试课 - 小鹅通"&&!loading&&hlsSources.Count==2,"query-only playlist names");
            await Task.Delay(450);
            sniff=await PlayerSources();
            Assert(sniff.items.Length==2&&sniff.items.Any(x=>x.transport=="XHR"&&x.plain&&x.url==site+"manifest?name=demo.M3U8")
                &&sniff.items.Any(x=>x.transport=="Fetch"&&!x.plain)&&await Web.ExecuteScriptAsync("window.readable")=="true",
                "XHR relative URL, dedup, binary response and Request object preserve page reads");
            hlsSources.Clear(); // Simulate missing response bodies in WebView2.
            await ui.ExecuteScriptAsync("$('record').click()");
            await Until(()=>run!=null,"script-only download started");
            await Until(()=>run==null,"script-only download completed");
            Assert(fileCount==1&&saved.ContainsKey(sequence)&&saved[sequence].EndsWith("脚本测试.mp4")&&playlistStatus.StartsWith("XHR"),
                "script-only download without recording, lesson title selected");
            await Web.ExecuteScriptAsync("history.pushState({},'', '/p/course/video/next')");
            Assert((await PlayerSources()).items.Length==0,"same-document lesson clears old script results");
            Web.Navigate(site+"p/course/video/a");
            await Until(()=>Web.DocumentTitle=="导论"&&!loading&&hlsSources.Count==0,"previous playlist cleared");
            await ui.ExecuteScriptAsync("$('record').click()");
            await Until(()=>run==null&&saveMethod=="原件下载"&&fileCount==1,"single player file saved without recording");
            await ui.ExecuteScriptAsync("$('realtime').checked=true");
        }
        async Task TestSpeed(){
            Web.Navigate(site+"p/course/video/record");
            await Until(()=>Web.DocumentTitle=="实时测试"&&!loading,"speed player ready");
            await Task.Delay(500);
            Web.IsMuted=true;
            run=new System.Threading.CancellationTokenSource();
            var f=new Folder(state.root,"倍速测试","声音");
            foreach(int factor in new[]{6,8}){
                speed=factor;
                var timer=System.Diagnostics.Stopwatch.StartNew();
                Log(await RecordPlayback(f,speed+"x"));
                Log("Time "+timer.Elapsed.TotalSeconds);
            }
            run.Dispose();run=null;
        }
        async Task TestRecording(){
                var ui=side.CoreWebView2;
                Web.Navigate(site+"p/course/video/record");
                await Until(()=>Web.DocumentTitle=="实时测试"&&!loading,"player page loaded");
                await Task.Delay(500);
                await ui.ExecuteScriptAsync("$('record').click()");
                await Until(()=>run!=null,"single recording started");
                Assert(quality&&speed==1&&lanes>=2,"quality mode by default");
                for(int i=0;i<650&&run!=null;i++)await Task.Delay(100);
                Log(status.Text);
                Assert(run==null&&fileCount==1&&saved.ContainsKey(sequence)&&saved[sequence].EndsWith("实时测试.mp4"),"MP4 captured to natural end with both tracks");
                Assert(Video.Is30(saved[sequence],960,System.Threading.CancellationToken.None),"exact 30 fps and 960 frames");
                Log(saved[sequence]);
                int prior=sequence;
                await ui.ExecuteScriptAsync("$('record').click()");
                await Until(()=>run==null&&skipped==1&&fileCount==0,"single video same-name skipped");
                Assert(sequence==prior,"same-name video not recorded again");
                state.chapter="取消录制测试";Settings();
                await ui.ExecuteScriptAsync("$('record').click()");
                await Until(()=>run!=null,"restart quality mode");
                await Task.Delay(3800);
                await ui.ExecuteScriptAsync("$('halt').click()");
                await Until(()=>run==null,"stop parallel recording");
                Assert(!saved.ContainsKey(sequence)&&!Directory.EnumerateDirectories(state.root,".parallel-*",SearchOption.AllDirectories).Any(),"cancel cleaned up all workers");
                Web.Reload();
                await Task.Delay(1000);
                await ui.ExecuteScriptAsync("$('lanes').value='-1';$('lanes').onchange();$('speed').value='2';$('record').click()");
                await Until(()=>run!=null,"second recording started");
                Assert(speed==2,"2x user selection");
                await Task.Delay(4700);
                await ui.ExecuteScriptAsync("$('halt').click()");
                await Until(()=>run==null,"manual stop");
                Assert(fileCount==0&&saved.ContainsKey(sequence)&&saved[sequence].Contains("未录完"),"partial clearly labelled");
        }
        async Task RunTests(){
            try{
                var ui=side.CoreWebView2;
                await Task.Delay(650);
                if(Environment.GetCommandLineArgs().Contains("--long-local")){
                    Web.Navigate(site+"p/course/video/long");
                    await Until(()=>Web.DocumentTitle=="本地长视频测试"&&!loading&&hlsSources.Count==1,"long fixture ready");
                    var sw=System.Diagnostics.Stopwatch.StartNew();
                    await ui.ExecuteScriptAsync("$('realtime').checked=false;$('record').click()");
                    await Until(()=>run!=null,"long export started");
                    for(int i=0;i<3600&&run!=null;i++){
                        await Task.Delay(100);
                        if(i%100==0)Log(status.Text);
                    }
                    Log(status.Text+" elapsed "+sw.Elapsed.TotalSeconds);
                    Assert(run==null&&fileCount==1&&saved.ContainsKey(sequence)&&saveMethod=="HLS 高速下载","complete 3h33 local export");
                    Log(saved[sequence]);return;
                }
                if(Environment.GetCommandLineArgs().Contains("--quality-local")){
                    await TestRecording();return;
                }
                if(Environment.GetCommandLineArgs().Contains("--speed-test")){
                    await TestSpeed();return;
                }
                if(Environment.GetCommandLineArgs().Contains("--playback")){
                    await TestVod();
                    await TestRecording();return;
                }
                if(Environment.GetCommandLineArgs().Contains("--catalog-check")){
                    Web.IsMuted=true;
                    Web.Navigate(CourseUrl);
                    run=new System.Threading.CancellationTokenSource();
                    reportFile=At("test.log");
                    Outline outline=null;
                    bool interactive=Environment.GetCommandLineArgs().Contains("--interactive");
                    if(interactive){waiting=true;NotifyRun("请登录购买账号，点“返回课程”。识别到目录后将自动测试长视频。");}
                    for(int n=0;n<(interactive?1600:50);n++){
                        await Task.Delay(550);
                        if(run.IsCancellationRequested){Log("Login wait cancelled");return;}
                        outline=await Stage(new{});
                        if(outline.stages!=null&&outline.stages.Length>0&&n>=6)break;
                        if(n==12||n==44)Log("Store "+SameStore(Web.Source)+" course "+RootPage()+" "+await Web.ExecuteScriptAsync(@"(()=>{const t=document.body?.innerText||'';return {ready:document.readyState,count:t.length,login:/登录|购买后查看|扫码/.test(t),error:/网络错误|加载失败|访问异常/.test(t),catalog:!!document.querySelector('.catalog_box')}})()"));
                        if(n==23&&!interactive)Web.Navigate(CourseUrl);
                        if(run.IsCancellationRequested)return;
                    }
                    waiting=false;
                    Assert(outline.stages!=null&&outline.stages.Length>0,"stage list available");
                    if(Environment.GetCommandLineArgs().Contains("--outline-only")){
                        Log("阶段 "+string.Join(" | ",outline.stages));
                        var preview=await IndexStages(outline.stages);
                        Log("目录合计 "+preview.Count);
                        foreach(var item in preview.Where(x=>(x.phase+x.chapter+x.name).Contains("复试")))Log(item.phase+" / "+item.chapter+" / "+item.name+" "+item.media);
                        return;
                    }
                    if(Environment.GetCommandLineArgs().Contains("--long-check")){
                        var timer=System.Diagnostics.Stopwatch.StartNew();
                        courseDir=Path.Combine(state.root,CourseName);
                        realTime=false;
                        foreach(var phase in outline.stages){
                            if(!RootPage())await NavigateCourse(CourseUrl);
                            var level=await Switch(phase);
                            var chapter=level.chapters.First(c=>!c.name.Contains("讲义")&&!c.name.Contains("PPT"));
                            var options=await ReadChapter(phase,chapter);
                            var item=options.FirstOrDefault(x=>x.media=="视频"&&!x.locked);
                            if(item==null)continue;
                            await OpenNumbered(item);
                            Log(phase+" / "+chapter.name+" / "+item.name);
                            var player=await Recorder("vod","prepare");
                            for(int k=0;player.duration==0&&k<28;k++){await Task.Delay(400);player=await Recorder("vod","inspect");}
                            var view=await ReadView(new{action="media"});
                            var info=json.Deserialize<PageInfo>(await Web.ExecuteScriptAsync(Resource("scan.js")));
                            Log("Duration "+player.duration+" s, download controls "+(view.buttons??new string[0]).Length+" video links "+info.rows.Count(l=>Wanted(l.name)&&Folder.TypeOf(l.name)=="视频"));
                            if(player.duration<=10800){await FindVod(version,Web.DocumentTitle);continue;}
                            var target=new Folder(state.root,CourseName,phase,item.chapter,item.name,"视频");
                            await Collect(target,true);
                            if(fileCount>0){Log("Saved in "+timer.Elapsed.TotalSeconds+" s");return;}
                        }
                        Log("No fast source matched in "+timer.Elapsed.TotalSeconds+" s");
                        return;
                    }
                    bool checkHls=Environment.GetCommandLineArgs().Contains("--hls-check");
                    if(checkHls||Environment.GetCommandLineArgs().Contains("--video-check")){
                        var phase=outline.stages.First(p=>p.EndsWith("基础课"));
                        var level=await Switch(phase);
                        var first=(await ReadChapter(phase,level.chapters[0])).First(x=>x.media=="视频");
                        await OpenNumbered(first);
                        if(Environment.GetCommandLineArgs().Contains("--quality-check")){
                            await FindVod(version,Web.DocumentTitle);
                            if(Environment.GetCommandLineArgs().Contains("--eight"))lanes=8;
                            var destTest=new Folder(state.root,CourseName,phase,first.chapter,first.name,"视频");
                            Log(await ParallelPlayback(destTest,"原速并行实测",version,Web.DocumentTitle,2700,128));
                            return;
                        }
                        if(Environment.GetCommandLineArgs().Contains("--whole-playback")){
                            await WholePlayback(first);
                            return;
                        }
                        if(checkHls){
                            var vod=await FindVod(version,Web.DocumentTitle);
                            Log("Observed "+hlsSources.Count+" playlist(s). "+(vod==null?"No matching clear VOD":"Matched "+vod.parts.Count+" parts, "+vod.seconds+" s"));
                            return;
                        }
                        await FindVod(version,Web.DocumentTitle);
                        if(Environment.GetCommandLineArgs().Contains("--fast"))speed=8;
                        var dest=new Folder(state.root,CourseName,phase,first.chapter,first.name,"视频");
                        var watch=System.Diagnostics.Stopwatch.StartNew();
                        Log(await RecordPlayback(dest,"试录 45分 "+first.name,64));
                        Log("Total seconds "+watch.Elapsed.TotalSeconds);
                        Log("PASS Video");
                        run.Dispose();run=null;
                        return;
                    }
                    var catalog=await IndexStages(outline.stages);
                    Log("TOTAL "+catalog.Count);
                    foreach(var g in catalog.GroupBy(x=>x.phase))Log(g.Key+" "+g.Count()+" "+string.Join(" ",g.GroupBy(x=>x.media).Select(m=>m.Key+"="+m.Count())));
                    courseDir=Path.Combine(state.root,CourseName);
                    seenPages=new HashSet<string>();
                    var samples=new List<Lesson>();
                    foreach(var group in catalog.GroupBy(r=>r.phase)){
                        samples.Add(group.First(r=>r.media=="文档"&&(!group.Key.EndsWith("基础课")||r.name.StartsWith("11. "))));
                    }
                    await SaveNumbered(samples);
                    Log("SAVED "+fileCount+" ISSUES "+issues);
                    run.Dispose();run=null;
                    return;
                }
                if(Environment.GetCommandLineArgs().Contains("--public-page")){
                    Web.Navigate("https://appmrmhrls02762.h5.xet.pomoho.com/p/course/ecourse/course_30axMiVYrLspKrLBLgS60u45dTv?sub_course_list_mode=0");
                    await Task.Delay(8500);
                    Log(await Web.ExecuteScriptAsync(@"(()=>({title:document.title,body:document.body.innerText.slice(0,1000),classes:[...new Set([...document.body.querySelectorAll('[class]')].filter(e=>e.getClientRects().length).map(e=>e.className).filter(n=>typeof n==='string'))].slice(0,180)}))()"));
                    Log(await Web.ExecuteScriptAsync(Resource("catalog.js")+"({action:'open'})"));
                    return;
                }
                Log("Window "+Size+" address "+address.Bounds+" browser "+browser.Bounds+" side "+side.Bounds);
                await CaptureView(Web,"start.png");await CaptureView(ui,"panel.png");
                Assert(Folder.Clean("../CON. ","",30)=="_CON","reserved filename");
                Assert(Folder.BookmarkUrl("https://example.test/v?id=1&sign=private&token=secret#/test?token=private")=="https://example.test/v?id=1#/test","sensitive query removed");
                address.Text=site+"?id=123&token=secret";Go();
                await Until(()=>Web.DocumentTitle.Contains("示例课堂"),"course loaded");
                await Task.Delay(200);
                await ui.ExecuteScriptAsync("$('scan').click()");
                await Until(()=>links.Length==3 && state.course=="数学课" && state.chapter=="第一节","read course, filter and deduplicate visible links");
                await Task.Delay(150);
                await CaptureView(ui,"scan.png");
                await ui.ExecuteScriptAsync("$('all').click();$('take').click()");
                await Until(()=>sequence==3 && jobs.Count==0,"batch complete");
                var folder=Current();
                Assert(saved.Count==2 && File.Exists(Path.Combine(folder.Dir,"视频","课程视频.mp4")) && File.Exists(Path.Combine(folder.Dir,"文档","测试讲义.txt")),"video and document saved, invalid response excluded");
                await Web.ExecuteScriptAsync("document.getElementById('native').click()");
                await Until(()=>sequence>=4 && jobs.Count==0,"browser native download complete");
                Assert(File.Exists(Path.Combine(folder.Dir,"文档","课件.txt")),"browser filename correct");
                await SavePage(true);
                Assert(saved.ContainsKey(sequence)&&File.ReadAllBytes(saved[sequence]).Length>300,"print real PDF");
                pdfPath=saved[sequence];
                await SavePage(false);
                Assert(saved.ContainsKey(sequence)&&!File.ReadAllText(saved[sequence]).Contains("secret"),"shortcut saved");
                string src=Path.Combine(dataDir,"测试讲义.txt"); File.WriteAllText(src,"其他内容");
                Queue(folder,new Link{name=Path.GetFileName(src)},src);
                await Until(()=>jobs.Count==0,"local copy");
                string last=saved[sequence];
                Assert(last.EndsWith("测试讲义.txt") && File.Exists(src)&&File.ReadAllText(last)!="其他内容"&&
                    !File.Exists(Path.Combine(folder.Dir,"文档","测试讲义 (2).txt")),"different content, same name skipped and original preserved");
                Queue(folder,new Link{name=Path.GetFileName(src)},src);
                await Until(()=>jobs.Count==0,"duplicate check");
                Assert(saved[sequence]==last,"identical skipped");
                Queue(folder,new Link{name="slow.txt",url=site+"slow.txt"},null);
                await Task.Delay(250);
                jobs[sequence]();
                await Until(()=>jobs.Count==0,"cancel transfer");
                Assert(!File.Exists(Path.Combine(folder.Dir,"文档","slow.txt")),"cancelled transfer not committed");
                Assert(!Directory.EnumerateFiles(folder.Dir,"*.tmp",SearchOption.AllDirectories).Any(),"temporary files cleaned");
                await Task.Delay(300);
                await CaptureView(ui,"tasks.png");
                await ui.ExecuteScriptAsync("$('whole').click()");
                await Until(()=>run!=null&&RootPage()&&!loading,"course waiting for login");
                await Task.Delay(500);
                Assert(quality&&speed==1&&lanes>=2,"30 fps default for full course");
                Assert(waiting&&discovered==0&&reportFile==null,"purchase gate never treated as completed");
                authorized=true;
                await ui.ExecuteScriptAsync("$('return').click()");
                await Until(()=>reportFile!=null,"recognized authorized course");
                await CaptureView(ui,"running.png");
                for(int i=0;i<1200&&run!=null;i++)await Task.Delay(100);
                Assert(run==null,"course ended");
                Log(File.ReadAllText(reportFile));
                Assert(discovered==9&&visited==9&&fileCount==7&&issues==2,"numbered only, three stages, wrong page and playback-only reported");
                var catalogLines=File.ReadAllLines(Path.Combine(courseDir,"课程目录.txt"));
                Assert(catalogLines.Length==10&&catalogLines[1].Contains("01. 导论")&&catalogLines[9].Contains("03. 错误页面"),"ordered index includes unavailable lessons");
                foreach(string ext in new[]{"mp4","pdf","ppt","pptx"})
                    Assert(Directory.GetFiles(courseDir,"*.*",SearchOption.AllDirectories).Count(f=>Path.GetExtension(f)=="."+ext)==(ext=="mp4"?4:1),ext+" saved");
                Assert(File.Exists(Path.Combine(courseDir,"零壹408强化课","计算机强化课","视频","100. 录播.mp4")),"three-digit title and real MP4 output");
                var qfolder=new Folder(state.root,CourseName,"零壹408冲刺课","计算机冲刺课","05. 实时测试","视频");
                Assert(AlreadyRecorded(qfolder)&&Video.Is30(Path.Combine(qfolder.Dir,"视频","05. 实时测试.mp4"),960,System.Threading.CancellationToken.None),"batch 30 fps recording and completion index");
                Assert(Directory.GetFiles(courseDir,"*.mp4",SearchOption.AllDirectories).All(f=>Video.Is30(f,0,System.Threading.CancellationToken.None)),"all direct, converted, HLS and recorded videos are 30 fps");
                var completed=new Folder(state.root,CourseName,"零壹408冲刺课","计算机冲刺课","04. 高速测试","视频");
                Assert(AlreadyRecorded(completed)&&File.ReadAllText(reportFile).Contains("HLS 高速下载"),"fast download indexed in correct phase and chapter");
                await Task.Delay(200);await CaptureView(ui,"complete.png");
                Web.Navigate(site+"p/course/document/b");
                await Until(()=>!loading&&Web.DocumentTitle=="第二讲","open document as start");
                string originalRoot=state.root;
                state.root=Path.Combine(dataDir,"resume");
                var resume=new Folder(state.root,CourseName,"零壹408冲刺课","计算机冲刺课","05. 实时测试","视频");
                string existing=resume.Target(resume.LessonName(".mp4"));
                Directory.CreateDirectory(Path.GetDirectoryName(existing));
                File.WriteAllText(existing,"existing");
                File.WriteAllText(resume.Target("04. 高速测试.mp4"),"other");
                await ui.ExecuteScriptAsync("$('fromHere').click()");
                await Until(()=>run!=null,"start from current document");
                for(int i=0;i<300&&run!=null&&!(CanSkip&&visited==1);i++)await Task.Delay(100);
                Assert(CanSkip&&discovered==7&&visited==1&&fileCount==1,"inclusive start after two earlier items");
                await Task.Delay(130);
                await ui.ExecuteScriptAsync("$('skip').click()");
                await Until(()=>visited>=5,"skip continues with next chapter");
                Assert(skipped==3&&fileCount==2&&File.ReadAllText(existing)=="existing"&&
                    Directory.GetFiles(courseDir,"*.mp4",SearchOption.AllDirectories).Length==2,"skip one plus two unindexed same-name files");
                await ui.ExecuteScriptAsync("$('halt').click()");
                await Until(()=>run==null,"stop while inside a lesson");
                state.root=originalRoot;
                authorized=false;Web.Navigate(CourseUrl);await Task.Delay(500);
                await ui.ExecuteScriptAsync("$('whole').click()");
                await Until(()=>run!=null,"second run");
                await ui.ExecuteScriptAsync("$('halt').click()");
                await Until(()=>run==null,"stop before login");
                authorized=unusualLayout=true;Web.Navigate(CourseUrl);await Task.Delay(500);
                await ui.ExecuteScriptAsync("$('whole').click()");
                await Until(()=>canMark,"fallback prompt");
                await ui.ExecuteScriptAsync("$('mark').click()");await Task.Delay(350);
                await Web.ExecuteScriptAsync("document.querySelector('.tile span').click()");
                await Until(()=>run==null,"custom list ended");
                Assert(fileCount==2&&visited==2&&issues==0,"custom row matched and replayed across navigation");
                await TestVod();
                await TestRecording();
                Log("PASS ALL");
            }catch(Exception ex){
                Log("FAIL "+ex.ToString());Environment.ExitCode=1;
            }finally{
                listener.Stop();jobs.Clear();if(run!=null){run.Cancel();run=null;}Close();
            }
        }
    }
}

