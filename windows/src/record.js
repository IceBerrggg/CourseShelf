(req=>{
 const key='__courseShelfRecord_'+req.id;
 const ctx=window[key];
 if(req.action==='close'){
   if(ctx){ctx.dispose();delete window[key]}
   return {};
 }
 if(req.action!=='start'&&req.action!=='inspect'&&req.action!=='prepare'){
   if(!ctx)return {error:'课时页面已切换。'};
   if(req.action==='stop')ctx.stop();
   const chunk=ctx.queue.shift();
   const q=ctx.stats?.()||{};
   return {...q,codec:ctx.codec,error:ctx.error,phase:ctx.phase,duration:ctx.duration,position:ctx.position,
     ended:ctx.ended&&!ctx.pending&&!ctx.queue.length,done:ctx.complete,chunk:chunk||'',more:ctx.queue.length>0};
 }
 const video=[...document.querySelectorAll('video')].filter(e=>e.getClientRects().length&&getComputedStyle(e).visibility!=='hidden')
   .sort((a,b)=>b.clientWidth*b.clientHeight-a.clientWidth*a.clientHeight)[0];
 if(!video)return {error:'未找到可见的网页视频，请进入视频课时再试。'};
 if(video.mediaKeys||video.controlsList?.contains('nodownload')||video.srcObject)
   return {error:'该播放器设有保护或下载限制，已跳过。'};
 if(req.action==='inspect'||req.action==='prepare'){
   if(req.action==='prepare'&&video.readyState<1&&video.paused)video.play().catch(()=>{});
   if(video.duration===Infinity)return {error:'直播不支持离线保存。'};
   const duration=Number.isFinite(video.duration)&&video.videoWidth?video.duration:0;
   if(duration>0)video.pause();
   return {duration,width:video.videoWidth,height:video.videoHeight};
 }
 if(!video.captureStream||!window.MediaRecorder)return {error:'当前浏览器不支持从播放器录制。'};
 let rec,stream,stopping=false,started=false,disposed=false;
 const state=window[key]={phase:'等待播放器',duration:0,position:0,pending:0,queue:[],error:'',ended:false,complete:false};
 const guard=new AbortController();
 const on=(name,fn)=>video.addEventListener(name,fn,{signal:guard.signal});
 const wait=ms=>new Promise(ok=>setTimeout(ok,ms));
 const stop=state.stop=()=>{
   if(stopping)return;
   stopping=true;
   video.pause();
   if(rec&&rec.state!=='inactive')rec.stop();else state.ended=true;
 };
 const fail=msg=>{state.error=msg;stop()};
 const offset=req.offset||0;
 const speed=req.speed||1,originalRate=video.playbackRate,originalPitch=video.preservesPitch,loop=video.loop;
 state.dispose=()=>{
   disposed=true;guard.abort();stop();
   if(stream)stream.getTracks().forEach(t=>t.stop());
   video.loop=loop;video.playbackRate=originalRate;video.preservesPitch=originalPitch;
 };
 on('encrypted',()=>fail('受保护的媒体无法录制。'));
 on('error',()=>fail('网页播放器报告错误。'));
 on('ended',()=>{if(started&&!stopping){state.position=video.currentTime-offset;state.complete=state.position+offset>=state.duration-1;stop()}});
 on('waiting',()=>{if(rec?.state==='recording'&&!stopping){rec.pause();state.phase='正在缓冲'}});
 on('playing',()=>{if(rec?.state==='paused'&&!stopping){rec.resume();state.phase='正在录制'}});
 on('seeking',()=>{if(started&&!stopping&&Math.abs(video.currentTime-offset-state.position)>2)fail('播放进度发生跳转，已停止录制。')});
 on('timeupdate',()=>{
   if(!started||stopping)return;
   state.position=video.currentTime-offset;
   if(req.seconds>0&&state.position>=req.seconds){state.complete=true;stop()}
 });
 (async()=>{
   for(let i=0;i<200&&!stopping;i++){
     if(video.readyState>=1&&Number.isFinite(video.duration)&&video.duration>0&&video.videoWidth)break;
     if(i===20&&video.paused)video.play().catch(()=>{});
     await wait(120);
   }
   if(stopping)return;
   if(video.mediaKeys||video.controlsList?.contains('nodownload'))return fail('受保护或限制下载的视频已跳过。');
   if(!Number.isFinite(video.duration)||!video.videoWidth||video.duration<=0)return fail('没有得到点播时长，请确认视频可以播放。');
   state.duration=video.duration;
   state.phase='定位视频开头';
   video.pause();video.loop=false;video.playbackRate=1;
   if(Math.abs(video.currentTime-offset)>0.02)video.currentTime=offset;
   for(let i=0;i<180&&!stopping&&(video.seeking||video.readyState<2||Math.abs(video.currentTime-offset)>0.5);i++){
     if(i===55&&!video.seeking&&Math.abs(video.currentTime-offset)>0.5)video.currentTime=offset;
     await wait(100);
   }
   if(stopping)return;
   if(video.seeking||Math.abs(video.currentTime-offset)>0.5)return fail('无法定位到开头，未保存不完整视频。');
   if(req.preload){
     state.phase='等待缓冲';
     for(let i=0;i<36&&!stopping;i++){
       const b=video.buffered,p=video.currentTime;
       if(Array.from({length:b.length},(_,j)=>j).some(j=>b.start(j)<=p+.1&&b.end(j)>=Math.min(p+16,video.duration-.2)))break;
       await wait(100);
     }
     if(stopping)return;
   }
   video.preservesPitch=req.quality?originalPitch:false;
   video.playbackRate=speed;
   if(video.playbackRate!==speed||(!req.quality&&video.preservesPitch)) return fail('播放器不支持所选倍速。');
   on('ratechange',()=>{if(started&&!stopping&&(video.playbackRate!==speed||(!req.quality&&video.preservesPitch)))fail('播放器改变了倍速，请降低录制速度。')});
   stream=video.captureStream();
   for(let i=0;i<30&&!stopping&&(!stream.getVideoTracks().length||!stream.getAudioTracks().length);i++)await wait(100);
   if(stopping)return;
   if(!stream.getVideoTracks().length||!stream.getAudioTracks().length)return fail('播放器没有提供可用的音视频轨。');
   const formats=['video/webm;codecs=h264,opus','video/webm;codecs=vp8,opus'];
   if(req.quality)formats.unshift('video/webm;codecs=h264,pcm');
   const mimeType=formats.find(t=>MediaRecorder.isTypeSupported(t));
   if(!mimeType)return fail('当前浏览器缺少可用编码器。');
   const before=video.getVideoPlaybackQuality();
   state.stats=()=>{
     const q=video.getVideoPlaybackQuality();
     return {frames:q.totalVideoFrames-before.totalVideoFrames,dropped:q.droppedVideoFrames-before.droppedVideoFrames};
   };
   state.codec=mimeType;
   rec=new MediaRecorder(stream,{mimeType,videoBitsPerSecond:req.quality?Math.min(24000000,Math.max(6000000,video.videoWidth*video.videoHeight*6)):Math.min(10500000,Math.max(1400000,video.videoWidth*video.videoHeight*2)*Math.sqrt(speed)),audioBitsPerSecond:req.quality?256000:192000});
   rec.onerror=()=>fail('浏览器录制失败。');
   rec.onstop=()=>{state.ended=true;if(!stopping&&!video.ended)state.error='播放器提前结束了录制。'};
   let chain=Promise.resolve();
   rec.ondataavailable=e=>{
     if(!e.data.size||disposed)return;
     state.pending++;
     chain=chain.then(async()=>{
       const bytes=new Uint8Array(await e.data.arrayBuffer());
       for(let i=0;i<bytes.length;i+=196608){
         if(state.queue.length>=96)return fail('磁盘写入跟不上录制速度，请检查保存位置。');
         const block=bytes.subarray(i,i+196608);
         if(block.toBase64)state.queue.push(block.toBase64());
         else{
           let str='';
           for(let j=0;j<block.length;j+=8192)str+=String.fromCharCode(...block.subarray(j,j+8192));
           state.queue.push(btoa(str));
         }
       }
     }).catch(()=>fail('音视频数据写入失败。')).finally(()=>state.pending--);
   };
   rec.start(req.quality?500:900);started=true;state.phase='正在录制';
   await video.play();
 })().catch(e=>fail('无法录制当前播放器 · '+e.name));
 return {phase:state.phase};
})
