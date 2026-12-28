(r=>{
 const list=(root,s)=>Array.from(root.querySelectorAll(s)).filter(e=>e.getClientRects().length&&getComputedStyle(e).visibility!=='hidden');
 const clean=s=>(s||'').replace(/\s+/g,' ').trim();
 const text=e=>clean(e?.innerText);
 const title=e=>text(e.querySelector('.subcourse-card__title'));
 const count=e=>+(text(e).match(/(\d+)\s*小节/)?.[1]||0);
 const cards=list(document,'.catalog_box .subcourse-card__wrapper').filter(e=>title(e));
 const labels=(nodes,get)=>{const used=new Set();return nodes.map(e=>{
   const base=get(e);let label=base,n=1;
   while(used.has(label))label=base+' ('+(++n)+')';
   used.add(label);return label;
 })};
 const names=labels(cards,title);
 const selected=cards.find(e=>e.classList.contains('subcourse-card__selected')||e.getAttribute('aria-selected')==='true')||(cards.length===1?cards[0]:null);
 const state={phase:selected?names[cards.indexOf(selected)]:'',stages:names,expected:selected?count(selected):0};
 if(!cards.length&&list(document,'.catalog_box .chapter_box,.catalog_box .sections_list_item').length){
   state.phase='课程目录';state.stages=[state.phase];
 }
 const tap=e=>{
   e.scrollIntoView({block:'center',inline:'nearest',behavior:'instant'});
   const box=e.getBoundingClientRect(),x=box.left+Math.min(10,box.width/2),y=box.top+box.height/2;
   for(let type of ['mousedown','mouseup','click'])e.dispatchEvent(new MouseEvent(type,{bubbles:true,cancelable:true,view:window,clientX:x,clientY:y,button:0}));
 };
 if(r.phase&&state.phase!==r.phase){
   const card=cards[names.indexOf(r.phase)];
   if(card&&r.select){tap(card.querySelector('.subcourse-card__title'));state.changed=true}
   return state;
 }
 const boxes=list(document,'.catalog_box .chapter_box');
 if(!boxes.length)boxes.push(...list(document,'.catalog_box').filter(e=>e.querySelector('.sections_list_item')));
 const chapter=b=>text(b.querySelector('.chapter_title')).replace(/\s*[（(]\s*\d+\s*小节\s*[)）]$/,'').trim()||'未分章节';
 const rawRows=b=>list(b,'.sections_list_item .sections_title_info');
 const chapters=labels(boxes,chapter);
 const total=b=>count(b.querySelector('.chapter_title'))||(boxes.length===1?state.expected:0);
 state.chapters=boxes.map((b,i)=>({name:chapters[i],total:total(b)}));
 if(!r.chapter)return state;
 const b=boxes[chapters.indexOf(r.chapter)];
 if(!b)return state;
 const rows=rawRows(b);
 state.total=total(b);
 state.displayed=rows.length;
 state.items=[];
 for(const node of rows){
   let name=text(node);
   if(!name)continue;
   const item=node.closest('.sections_list_item');
   const kind=text(item.querySelector('.secitons_type_content,.secitons_type,.sections_type_content,.sections_type'))||text(item).slice(name.length);
   const media=/文档|课件|讲义|PDF|PPT/i.test(kind)?'文档':/直播|回放|视频|录播/.test(kind)?'视频':'';
   if(!/^[0-9]{2,}\.\s+\S/.test(name)){
     if(!r.includePlain||!media)continue;
     name=String(rows.indexOf(node)+1).padStart(2,'0')+'. '+name;
   }
   const locked=/未解锁|未开放|已锁定|暂未开放|待解锁/.test(text(item))||item.matches('.locked,.disabled,[aria-disabled=true]');
   state.items.push({name,media,phase:state.phase,chapter:r.chapter,locked});
   if(r.pick===name&&!locked){state.picked=true;node.click();return state}
 }
 if(!rows.length&&r.expand){
   const head=b.querySelector('.chapter_title');
   if(head&&(b.querySelector('.section-triangle.expand')||!b.querySelector('.list_loading,.van-list__loading'))){
     head.click();state.changed=true;
   }
 }else if(rows.length&&rows.length<state.total){
   rows.at(-1).scrollIntoView({block:'center',behavior:'instant'});
 }
 return state;
})
