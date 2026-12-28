/* Called in the course browser. Reads rendered content only, never app state or credentials. */
(request => {
  const all=(s,root=document)=>Array.from(root.querySelectorAll(s));
  const shown=e=>!!e && e.getClientRects().length && getComputedStyle(e).visibility!=='hidden' &&
    !e.closest('[hidden],[inert],[aria-hidden="true"],[aria-disabled="true"],[disabled]');
  const clean=s=>(s||'').replace(/\s+/g,' ').trim();
  const text=e=>clean(e?.innerText||e?.getAttribute('aria-label')||e?.title);
  const classes=e=>String(e?.className||'');
  const outside='footer,nav,.ss-footer,[class*="recommend"],[class*="comment"],[class*="shop-info"],[class*="advert"],[class*="banner"],[class*="guess-like"]';
  const usable=e=>shown(e)&&!e.closest(outside);
  const active=e=>/(?:^|\s|[-_])(active|selected|current|is-active)(?:$|\s)/i.test(classes(e))||e.getAttribute('aria-selected')==='true';
  const visible=all('a,button,span,li,div,p,[role=tab],[role=button],i').filter(e=>e.childElementCount<=5&&usable(e));
  const exact=re=>visible.filter(e=>re.test(text(e))&&!Array.from(e.children).some(c=>shown(c)&&re.test(text(c))));
  const body=document.body?.innerText||'';
  const gate=/购买后查看全部课程|登录后查看全部课程|请先登录后学习|请登录后查看|扫码登录|验证码登录|登录后学习|登录已过期|登录已失效/.test(body);
  const click=e=>{
    if(!e||!usable(e)||e.closest('form,[disabled],[aria-disabled=true]'))return false;
    e.scrollIntoView({block:'center'});e.click();return true;
  };
  if(request.action==='status')return {gate,ready:document.readyState!=='loading'&&(body.trim().length>0||all('video,iframe,embed').some(shown))};
  const html=document.documentElement;
  if(request.action==='unmark'){
    html.removeAttribute('data-shelf-marking');
    return {};
  }
  if(gate)return {gate:true,items:[]};
  if(request.action==='mark'){
    if(!html.hasAttribute('data-shelf-marking')){
      html.setAttribute('data-shelf-marking','1');
      html.removeAttribute('data-shelf-choice');
      document.addEventListener('click',function choose(ev){
        if(!html.hasAttribute('data-shelf-marking'))return;
        ev.preventDefault();ev.stopImmediatePropagation();
        html.removeAttribute('data-shelf-marking');
        const cls=e=>Array.from(e.classList).filter(c=>/^[a-zA-Z][a-zA-Z0-9_-]{0,80}$/.test(c)&&!/selected|active|locked|current|theme-|disabled/i.test(c));
        const part=e=>e.tagName.toLowerCase()+cls(e).slice(0,2).map(c=>'.'+c).join('');
        let found='';
        for(let e=ev.target;e&&e.parentElement&&e!==document.body;e=e.parentElement){
          if(!usable(e)||e.closest('form,nav,footer,[role=tab]')||text(e).length>350)break;
          let p=e.parentElement;
          const alike=Array.from(p.children).filter(n=>n.matches(part(e))&&usable(n)&&text(n));
          if(alike.length<2||!text(e))continue;
          if(new Set(alike.map(text)).size<2)continue;
          const gp=p.parentElement;
          if(!cls(e).length&&!cls(p).length&&(!gp||!cls(gp).length))continue;
          found=(gp&&cls(gp).length?part(gp)+' > ':'')+part(p)+' > '+part(e);
          break;
        }
        html.setAttribute('data-shelf-choice',found||'none');
      },{capture:true,once:true});
    }
    return {marked:true};
  }
  if(request.action==='choice')return {choice:html.getAttribute('data-shelf-choice')||''};
  const blocked=/购买|立即订阅|付费|已锁定|未解锁|解锁后|未开放|暂未开放|开通会员|去支付|加入购物车|预约直播|报名|打卡|开始考试|提交作业/;
  const forbidden=e=>blocked.test(text(e))||!!e.closest('.locked,.disabled,.is-lock,[data-locked=true]');
  const tab=e=>e.closest('[role=tab],.item,[class*="tab-item"],[class*="tab_item"],li')||e;
  const materials=/^(?:课程|课时|随堂|配套|相关|学习|课后)?(?:资料|附件|课件|讲义|文档)(?:下载)?(?:\s*[（(]?\d+[）)]?)?$/;
  const dl=/^(?:点击|立即)?下载(?:附件|课件|资料|视频|原文件|文档|文件|讲义|PDF|PPTX?)?$/i;
  if(request.action==='media'){
    const tabs=exact(materials).filter(e=>!e.closest('a[href]')&&!active(tab(e))&&!/下载$/.test(text(e)));
    const buttons=visible.filter(e=>dl.test(text(e))||/^(?:icon-)?download(?:-icon)?$/.test(classes(e)))
      .filter(e=>!e.closest('a[href]:not([href="#"]):not([href^="javascript:"])')&&!forbidden(e)
        && !Array.from(e.children).some(c=>shown(c)&&dl.test(text(c))) &&
        !/下载(?:APP|客户端|应用|小鹅通)/i.test(text(e.parentElement)));
    const unique=[...new Set(buttons.map(e=>e.closest('button,[role=button],a')||e))];
    if(request.tab!=null)return {clicked:click(tabs.find(e=>text(e)===request.tab))};
    if(request.index!=null)return {clicked:click(unique[request.index])};
    return {tabs:tabs.map(text),buttons:unique.map(e=>text(e.parentElement).slice(0,90)),video:all('video').some(shown)};
  }
  if(request.action==='file'){
    const link=all('a[href]').find(e=>usable(e)&&e.href===request.url);
    if(!link||forbidden(link))return {clicked:false};
    if(link.hasAttribute('download'))return {clicked:click(link)};
    if(new URL(link.href).origin!==location.origin)return {clicked:false};
    const a=document.createElement('a');a.href=link.href;a.download=request.name;document.body.append(a);a.click();a.remove();
    return {clicked:true};
  }
  const regionSel='.course-panel,.course_bottom_wrap,[class*="catalog"],[class*="curriculum"],[class*="chapter"],[class*="lesson-list"],[class*="course-list"],[class*="course_list"],[class*="resource-list"],[class*="resource_list"],[class*="course-menu"],[class*="course_menu"],[class*="section-list"],[class*="directory"],[role=tree]';
  const regions=all(regionSel).filter(usable);
  const catalog=exact(/^(?:课程)?目录(?:\s*[（(]?\d+[）)]?)?$/).find(e=>e.closest('[class*="tab"],[role=tab]'));
  if(request.action==='open'&&catalog&&!active(tab(catalog))&&click(tab(catalog)))return {changed:true,items:[]};
  const asset=/\.(?:mp4|webm|mov|avi|mkv|m4v|wmv|flv|mpg|mpeg|pptx?|pdf)(?:$|[?#])/i;
  const pathRE=/\/(?:course|lesson|video|document|article|resource|column|chapter|section|audio|live|detail|learning|study|ecourse|content)(?:[\/_?#-]|$)|[?&](?:resource|lesson|video|course)_?id=/i;
  const rowClass=/(?:catalog(?:ue)?|chapter|lesson|course|section|resource|period|class-hour|curriculum|unit|directory|content|video|subcourse)[_-]*(?:list[-_]?)?(?:row|card|cell|item|node|entry|line|info)(?:$|[-_\s])|(?:^|\s)(?:lesson|resource|courseware|period|courseware-item)(?:\s|$)/i;
  const probablyRow=e=>rowClass.test(classes(e)) || e.matches('[role=treeitem],[data-lesson-id],[data-resource-id],[data-course-id]') ||
    (e.closest(regionSel)&&e.matches('li,.item,.cell,.row,[role=listitem],.list-item,.list_item,.van-cell,[role=link]'));
  const titleSel='[class*="title"],[class*="name"],h2,h3,h4,strong';
  const nodes=all(request.selector||'a[href],li,div,section,article,[role=treeitem],[role=listitem],[role=link],button');
  const candidates=new Set();
  for(const e of nodes){
    if(!usable(e)||e.closest('form,[role=tab],.tabs-container'))continue;
    if(request.selector){candidates.add(e);continue;}
    if(e.matches('a[href]') && e.origin===location.origin && e.href!==location.href &&
       !asset.test(e.href)&&!e.download&&pathRE.test(e.pathname+e.search+e.hash) &&
       !/\/(?:buy|order|pay|login|cart|user|share|coupon|profile|shop|home|evaluation)(?:[/?_]|$)/i.test(e.pathname)
       && !e.matches('[href="#"],[href=""]'))candidates.add(e);
    else if(probablyRow(e))candidates.add(e);
    else if(e.closest(regionSel)&&e.childElementCount>0&&e.parentElement?.children.length>1&&
      classes(e)&&Array.from(e.parentElement.children).some(s=>s!==e&&s.className===e.className)&&
      e.querySelector(titleSel)&&/(?:视频|文档|课时|回放|未学习|已学习|已学|未学|\d+:\d\d|PPT|PDF)/i.test(text(e)))candidates.add(e);
  }
  const parents=new Set();
  for(const e of candidates)for(let p=e.parentElement;p;p=p.parentElement)if(candidates.has(p))parents.add(p);
  const items=[],targets=[],counts=new Map();
  for(const e of candidates){
    if(parents.has(e))continue;
    const region=e.closest(regionSel);
    const label=text(e);
    if(!label||label.length>330||/^(?:目录|课程目录|查看全部|学习记录|详情|评价|全部|课程|加入学习|继续学习|开始学习|立即学习|下一页|上一页|加载更多|展开|收起|更多|章节|下载|资料|附件)$/.test(label))continue;
    const a=e.closest('a[href]');
    if(a&&(a.origin!==location.origin||asset.test(a.href)||a.hasAttribute('download'))&& !/^javascript:\s*void/i.test(a.getAttribute('href')))continue;
    if(!request.selector&&!region&&!a&&!e.matches('[data-lesson-id],[data-resource-id]')&&!rowClass.test(classes(e)))continue;
    const title=text(all(titleSel,e).find(shown)) || (e.innerText||'').split('\n').map(clean).find(t=>t.length>1&&!/^(视频|回放|文档|直播|未学习|已学习|\d+:\d+)$/.test(t)) ||label;
    const name=title.replace(/(?:已学(?:习)?|未学习|已完成|学习进度)\s*\d*%?$/,'').trim().slice(0,110)||label;
    const url=a&&a.href!==location.href&&a.origin===location.origin&&pathRE.test(a.pathname+a.search+a.hash)&&!a.matches('[href="#"]')?a.href:'';
    const id=e.getAttribute('data-lesson-id')||e.getAttribute('data-resource-id')||e.getAttribute('data-course-id')||'';
    const base=url||id||name, n=counts.get(base)||0;
    counts.set(base,n+1);
    items.push({name,url,key:base+(url||id?'':'@'+n),locked:forbidden(e),group:/子课程|专栏|共\s*\d+\s*(节|讲|课时)|课程包|系列课/.test(label)||/\/ecourse\/|\/column\//.test(url)});
    targets.push(e);
  }
  if(request.pick){
    const i=items.findIndex(x=>x.key===request.pick&&!x.locked);
    if(i>=0)return {picked:click(targets[i]),items:[]};
  }
  if(request.action==='read'||(request.action==='probe'&&items.length))return {items,hasCatalog:!!catalog};
  const expand=all('[aria-expanded=false],.van-collapse-item:not(.van-collapse-item--expanded) > .van-cell,[class*="chapter-title"],[class*="chapter_title"],[class*="chapter-header"],[class*="chapter_header"],[class*="chapter-head"],[class*="chapter_head"],[class*="section-header"]').find(e=>
      usable(e)&&!forbidden(e)&&!e.closest('a,form')&&e.closest(regionSel)&&!e.hasAttribute('data-shelf-tried')&&
      !active(e)&&e.getAttribute('aria-expanded')!=='true'&&!/(expanded|is-open)/.test(classes(e.parentElement))&&
      !targets.some(t=>t!==e&&e.parentElement.contains(t)));
  if(expand){expand.setAttribute('data-shelf-tried','1');if(click(expand))return {items,changed:true}}
  const more=exact(/^(?:点击)?(?:加载更多(?:课程|课时)?|展开全部(?:章节|课程)?|查看全部课时|展开更多|更多课时|下一页)$/).find(e=>
    !forbidden(e)&&!e.closest('.disabled,.is-disabled,[aria-disabled=true],form')&&
    (e.closest(regionSel)||e.closest('[class*="pagination"]')||e.closest('[class*="load-more"]'))&&
    !e.hasAttribute('data-shelf-tried'));
  const boxes=[...regions,document.scrollingElement].filter(e=>e&&e.clientHeight>60&&e.scrollHeight-e.clientHeight-e.scrollTop>6&&
    (e===document.scrollingElement||/(auto|scroll)/.test(getComputedStyle(e).overflowY)));
  for(const box of boxes){
    const old=box.scrollTop;box.scrollTop+=Math.max(180,Math.floor(box.clientHeight*.82));
    if(box.scrollTop>old)return {items,changed:true};
  }
  if(more&&request.advance){
    const signature=items.length+'|'+(items[0]?.key||'')+'|'+(items.at(-1)?.key||'');
    if(more.dataset.shelfPage!==signature){
      more.dataset.shelfPage=signature;if(click(more))return {items,changed:true};
    }
  }
  return {items,more:!!more};
})
