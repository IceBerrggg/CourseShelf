// Adapted from the supplied 小鹅通视频 m3u8 地址嗅探提取器.
// Run before the page's first player request. Keep results in this document only.
((origin)=>{
  'use strict';
  if(window!==top || location.origin!==origin)return;
  const sources=new Map(), limit=2*1024*1024;
  let page=location.href;
  function sync(){
    if(page!==location.href){page=location.href;sources.clear()}
  }
  for(const event of ['popstate','hashchange','pageshow'])addEventListener(event,sync);
  function address(input){
    try{
      const url=new URL(input instanceof Request?input.url:input,document.baseURI);
      url.hash='';
      if(!url.username&&!url.password&&url.href.length<=16384&&/\.m3u8/i.test(url.href))return url.href;
    }catch{}
  }
  function start(url,method){
    sync();
    if(!url||!/^GET$/i.test(method))return;
    return {page,url};
  }
  function accept(request,response,transport){
    sync();
    if(request.page!==page||response.status!==200)return;
    const url=response.responseURL||response.url||request.url;
    if(!sources.has(url)&&sources.size>=8)sources.delete(sources.keys().next().value);
    const item={url,transport,body:'',pending:true};
    sources.set(url,item);
    return item;
  }
  function keep(item,text){
    if(text.length<=limit&&/^\uFEFF?#EXTM3U(?:\r?\n|$)/.test(text))item.body=text;
  }
  const open=XMLHttpRequest.prototype.open, requests=new WeakMap();
  XMLHttpRequest.prototype.open=function(method,url){
    const result=open.apply(this,arguments);
    const req=/\.m3u8/i.test(url)?start(address(url),method):null;
    requests.set(this,req);
    if(req)this.addEventListener('load',()=>{
      if(requests.get(this)!==req)return;
      const item=accept(req,this,'XHR');
      if(!item)return;
      try{
        if(this.responseType===''||this.responseType==='text')keep(item,this.responseText);
        if(this.responseType==='arraybuffer'&&this.response?.byteLength<=limit)
          keep(item,new TextDecoder().decode(this.response));
      }catch{}finally{item.pending=false}
    },{once:true});
    return result;
  };
  async function observe(req,response){
    const item=accept(req,response,'Fetch');
    if(!item)return;
    let reader;
    try{
      if(!response.body||Number(response.headers.get('Content-Length'))>limit)return;
      reader=response.clone().body.getReader();
      const decoder=new TextDecoder();
      let length=0,text='';
      for(;;){
        const {value,done}=await reader.read();
        if(done){keep(item,text+decoder.decode());break}
        length+=value.byteLength;
        if(length>limit){reader.cancel().catch(()=>{});break}
        text+=decoder.decode(value,{stream:true});
      }
    }finally{item.pending=false}
  }
  const fetchOriginal=window.fetch;
  window.fetch=function(input,init){
    const result=fetchOriginal.apply(this,arguments);
    const name=typeof input==='string'?input:input?.url||input?.href;
    if(!name||!/\.m3u8/i.test(name))return result;
    const req=start(address(input),init?.method||input?.method||'GET');
    if(req)result.then(response=>observe(req,response)).catch(()=>{});
    return result;
  };
  function title(){
    for(const selector of ['.video-title__font div','.video-title__font','.video-title','.lesson-title__text',
      '.lesson-title','.video-info-title','.video-name','#video-title','.xe-player-title','h1']){
      const el=document.querySelector(selector);
      const name=el?.innerText?.trim();
      if(name&&el.getClientRects().length)return name.slice(0,150);
    }
    return document.title.replace(/\s+-\s+(小鹅通|小鹅通平台|小鹅知识店铺|xiaoeknow)$/i,'').trim();
  }
  Object.defineProperty(window,'__courseShelfPlaylists',{value:(url)=>{
    sync();
    if(url)return sources.get(url)?.body||'';
    return {title:title(),items:Array.from(sources.values(),x=>({
      url:x.url,transport:x.transport,pending:x.pending,plain:!!x.body
    }))};
  }});
})
