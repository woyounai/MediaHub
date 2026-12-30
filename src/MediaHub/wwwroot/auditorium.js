const $=id=>document.getElementById(id);
const key=localStorage.getItem("mh_api_key")||"";
function toast(message){$("loadStatus").textContent=message}
async function api(url,opt={}){
 const response=await fetch(url,{...opt,headers:{...opt.headers,"X-MediaHub-Key":key}});
 if(response.status===401)throw Error("请返回媒体库连接服务器。");
 if(!response.ok)throw Error("无法打开影片，请返回媒体库重试。");
 return response.json();
}
window.addEventListener("DOMContentLoaded",async()=>{
 const id=new URLSearchParams(location.search).get("id");
 if(!/^[1-9]\d*$/.test(id||""))return toast("请从媒体库选择影片。");
 try{
  const item=await api("/api/items/"+id+"/player");
  document.title=item.name+" · MediaHub";
  fetch("/api/player/auditorium",{headers:{"X-MediaHub-Key":key}}).then(async response=>{
   if(!response.ok)return;
   const url=URL.createObjectURL(await response.blob());
   theater.style.setProperty("--hall",'url("'+url+'")');
   window.addEventListener("pagehide",()=>URL.revokeObjectURL(url),{once:true});
  }).catch(()=>{});
  await openLocalPlayer(item);
  const video=$("embeddedPlayerHost").querySelector("video");
  if(video)attachScreenSpill(video);
 }catch(e){toast(e.message)}
});

// Sample the existing video without starting another decoder or reading pixels back to JS.
function attachScreenSpill(video){
 const reduced=matchMedia("(prefers-reduced-motion: reduce)");
 const sample=document.createElement("canvas"),spill=document.createElement("canvas");
 sample.width=16;sample.height=8;
 spill.width=96;spill.height=56;
 spill.className="screen-spill";
 spill.setAttribute("aria-hidden","true");
 const small=sample.getContext("2d"),light=spill.getContext("2d");
 if(!small||!light||!("filter" in light))return;
 $("embeddedPlayerHost").before(spill);
 light.filter="blur(4px) saturate(65%)";
 let last=-Infinity;
 function paint(){
  const now=performance.now();
  if(document.hidden||document.fullscreenElement||reduced.matches||video.readyState<2||now-last<330)return;
  small.globalAlpha=last===-Infinity?1:.38;
  small.drawImage(video,0,0,16,8);
  light.clearRect(0,0,96,56);
  light.drawImage(sample,8,8,80,40);
  last=now;
 }
 video.addEventListener("timeupdate",paint);
 video.addEventListener("loadeddata",paint);
 video.addEventListener("seeked",paint);
 paint();
}
