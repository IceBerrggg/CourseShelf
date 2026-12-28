(() => {
  const rows=[], seen=new Set();
  const file=/\.(mp4|m4v|mov|avi|flv|webm|mkv|wmv|mpg|mpeg|pdf|docx?|xlsx?|pptx?|txt|md|rtf|csv|epub|odt|ods|odp|wps|et|dps|zip|rar|7z|png|jpe?g|webp|gif|mp3|wav|m4a|aac|flac|ogg)$/i;
  const visible=e=>e.getClientRects().length && getComputedStyle(e).visibility==='visible' && !e.closest('[disabled],[aria-disabled="true"],[inert]');
  const clean=t=>(t||'').replace(/\s+/g,' ').trim().slice(0,155);
  function walk(doc){
    for(const a of doc.querySelectorAll('a[href]')){
      if(rows.length>=2000)break;
      if(!visible(a))continue;
      try{
        const u=new URL(a.href);
        if(!/^https?:$/.test(u.protocol)||u.username||u.password||seen.has(u.href)||u.href.length>8192)continue;
        let tail=decodeURIComponent(u.pathname.split('/').pop()||'');
        let label=clean(a.download||a.innerText||a.title||a.getAttribute('aria-label')).replace(/^(点击)?下载[：: ]*/,'');
        let ext=(tail.match(file)||label.match(file)||[])[0];
        if(!ext && !a.hasAttribute('download'))continue;
        if(!label || /^(查看|附件|文件|保存|下载|立即下载|下载附件|下载文件|下载资料|download)$/i.test(label))label=tail||'课程资料';
        if(!file.test(label) && ext)label+=ext;
        seen.add(u.href);
        rows.push({url:u.href,name:label,host:u.hostname});
      }catch{}
    }
    // Only visible, native players offering ordinary media files.
    for(const video of doc.querySelectorAll('video[controls]')){
      if(rows.length>=2000)break;
      if(!visible(video)||video.mediaKeys||video.srcObject||video.controlsList?.contains('nodownload')||
         video.hasAttribute('oncontextmenu')||video.closest('[oncontextmenu]')||video.duration===Infinity)continue;
      try{
        const u=new URL(video.currentSrc||video.src);
        const ext=u.pathname.match(/\.(?:mp4|webm|mov|m4v)$/i)?.[0];
        if(!ext||!/^https?:$/.test(u.protocol)||u.username||u.password||seen.has(u.href)||u.href.length>8192)continue;
        let label=clean(video.title||video.getAttribute('aria-label')||doc.title)||'课程视频';
        if(!label.toLowerCase().endsWith(ext.toLowerCase()))label+=ext;
        seen.add(u.href);
        rows.push({url:u.href,name:label,host:u.hostname,player:doc===document});
      }catch{}
    }
    for(const f of doc.querySelectorAll('iframe')) {
      try {if(visible(f)&&f.contentDocument)walk(f.contentDocument)} catch{}
    }
  }
  walk(document);
  const first=sel=>clean([...document.querySelectorAll(sel)].find(visible)?.innerText);
  const title=first('[class*="course-title"],[class*="course_name"],[class*="course-name"],[class*="column-title"],[class*="column_name"],h1') || clean(document.title).replace(/\s*[-_|]\s*小鹅通.*$/,'');
  const lesson=first('[class*="chapter"] .active,[class*="lesson"].active,[class*="catalog"] .active,[aria-current="page"],[class*="resource-title"]');
  return {title,lesson,rows};
})()
