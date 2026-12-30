(() => {
 const $=id=>document.getElementById(id);
 const states={all:"全部任务",running:"生成中",queued:"排队中",paused:"已暂停",failed:"生成失败",ready:"已完成",pending:"待检查"};
 const reasons={unavailable:"原文件不可用",decode:"未能提取有效画面",timeout:"预览生成超时"};
 let filter="all",page=1,version=0,busy=false,loading=false,searchTimer;
 const buttons={},rows=new Map();
 const bytes=n=>n<0?"—":n>=1073741824?(n/1073741824).toFixed(2)+" GiB":n>=1048576?(n/1048576).toFixed(1)+" MiB":Math.ceil(n/1024)+" KiB";
 const kind=x=>x.kind==="cover"?"视频封面":"16 宫格";
 function label(el,text){
  if(el.dataset.value!==String(text)){el.dataset.value=String(text);el.textContent=text}
 }
 for(const [id,title] of Object.entries(states)){
  const b=document.createElement("button");
  b.append(document.createTextNode(title+" "),document.createElement("span"));
  b.onclick=()=>{filter=id;page=1;refresh()};
  buttons[id]=b;$("filters").append(b);
 }
 async function api(suffix,method="GET"){
  const res=await fetch("/api/previews"+suffix,{method,headers:{"X-MediaHub-Key":localStorage.getItem("mh_api_key")||""},signal:AbortSignal.timeout(12000)});
  if(res.status===401)throw Error("请返回媒体库连接服务器。");
  if(!res.ok)throw Error(method==="POST"?"任务已变化，请刷新后重试。":"无法读取预览任务。");
  return res.json();
 }
 async function control(path){
  if(busy)return;
  busy=true;version++;
  try{await api("/"+path,"POST");$("notice").textContent=""}
  catch(e){$("notice").textContent=e.message;setTimeout(()=>$("notice").textContent="",4000)}
  finally{busy=false;refresh()}
 }
 function draw(data){
  const {counts,active,paused,yielding,cache}=data;
  label($("toggle"),paused?"继续队列":"暂停队列");$("toggle").disabled=false;
  $("toggle").onclick=()=>control(paused?"resume":"pause");
  $("retryAll").disabled=!counts.failed;
  label($("mode"),paused?"队列已暂停":yielding?"正在为播放或文件操作让行":active?"生成中":counts.queued||counts.pending?"等待处理":"队列空闲");
  label($("ratio"),counts.ready+" / "+data.total);
  $("overall").max=data.total||1;$("overall").value=counts.ready;
  label($("now"),active?.name||"");
  label($("stage"),active?kind(active)+(active.kind==="sheet"?" · "+active.frames+" / 16":" · 正在选帧"):paused?"继续队列后恢复生成":yielding?"空闲后自动继续":"每部影片包含封面和拼图两项任务");
  $("frames").hidden=active?.kind!=="sheet";$("frames").value=active?.frames||0;
  label($("size"),bytes(cache.diskBytes));label($("files"),cache.fileCount);label($("ram"),bytes(cache.memoryBytes));
  for(const [id,b] of Object.entries(buttons)){
   b.setAttribute("aria-pressed",String(id===filter));label(b.lastElementChild,id==="all"?data.total:counts[id]);
  }
  const wanted=new Set();
  data.items.forEach((job,index)=>{
   const key=job.id+"/"+job.kind;
   wanted.add(key);
   let row=rows.get(key);
   if(!row){row=$("entry").content.firstElementChild.cloneNode(true);rows.set(key,row)}
   if($("list").children[index]!==row)$("list").insertBefore(row,$("list").children[index]||null);
   row.dataset.state=job.state;
   label(row.querySelector("h2"),job.name);
   label(row.querySelector(".kind"),kind(job)+" · #"+job.id+(job.forced?" · 手动重建":""));
   const reason=row.querySelector(".reason");reason.hidden=!job.reason;label(reason,reasons[job.reason]||"");
   label(row.querySelector(".state"),states[job.state]+(job.position?" · "+job.position:job.state==="running"&&job.kind==="sheet"?" · "+job.frames+"/16":""));
   const [action,title]=job.state==="paused"?["resume","继续"]:job.state==="failed"?["retry","重试"]:
    ["running","queued"].includes(job.state)?["pause","暂停"]:["regenerate","重新生成"];
   const button=row.querySelector("button");label(button,title);button.onclick=()=>control(key+"/"+action);
  });
  for(const [key,row] of rows)if(!wanted.has(key)){row.remove();rows.delete(key)}
  $("empty").hidden=!!data.items.length;page=data.page;
  $("pager").hidden=data.pages<=1;$("prev").disabled=page===1;$("next").disabled=page>=data.pages;
  label($("page"),page+" / "+data.pages);
 }
 async function refresh(){
  if(busy)return;
  const ticket=++version;
  loading=true;
  try{
   const data=await api("?"+new URLSearchParams({search:$("searchTasks").value,filter,page}));
   if(ticket===version){draw(data);$("connection").textContent=""}
  }catch(e){if(ticket===version)$("connection").textContent=e.message}
  finally{if(ticket===version)loading=false}
 }
 $("searchTasks").oninput=()=>{clearTimeout(searchTimer);searchTimer=setTimeout(()=>{page=1;refresh()},220)};
 $("prev").onclick=()=>{page--;refresh()};$("next").onclick=()=>{page++;refresh()};
 $("retryAll").onclick=()=>control("retry");
 document.addEventListener("visibilitychange",()=>{if(!document.hidden)refresh()});
 setInterval(()=>{if(!document.hidden&&!loading)refresh()},1600);refresh();
})();
