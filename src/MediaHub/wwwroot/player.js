const standalone=document.body.classList.contains("auditorium");
document.body.insertAdjacentHTML("beforeend",`<dialog id="localPlayerModal" aria-labelledby="localPlayerTitle">
<div class="theater-heading"><div class="theater-name">
<svg viewBox="0 0 36 36" width="36" height="36" aria-hidden="true"><path d="M6 26V10l12 8 12-8v16" stroke="currentColor" stroke-width="4" stroke-linecap="round" stroke-linejoin="round" fill="none"/><path d="M14 22v10l9-5z" fill="currentColor"/></svg>
<div><div class="kicker">MIDNIGHT CINEMA</div><h2 id="localPlayerTitle"></h2></div></div>
<button id="closeTheater" aria-label="关闭"><svg width="18" height="18" viewBox="0 0 20 20" aria-hidden="true"><path d="M4 4l12 12M16 4L4 16" stroke="currentColor" stroke-width="1.7"/></svg><span>关闭</span></button></div>
<div id="embeddedPlayerHost"></div>
<div class="theater-bar">
<button id="webPlaybackToggle" type="button" class="primary" autofocus>播放</button>
<span id="theaterTime"></span><p id="localPlayerHint" role="status"></p>
<button id="theaterSettings" aria-expanded="false" aria-controls="theaterOptions"><svg width="18" height="18" viewBox="0 0 20 20" aria-hidden="true"><path d="M2 6h6m4 0h6M2 14h10m4 0h2" stroke="currentColor" stroke-width="1.6"/><g fill="none" stroke="currentColor" stroke-width="1.6"><circle cx="10" cy="6" r="2.2"/><circle cx="14" cy="14" r="2.2"/></g></svg>播放设置</button>
</div>
<section id="theaterOptions" hidden><section id="mkvOptions" hidden><label for="mkvAudio">音轨</label><select id="mkvAudio"></select><label for="mkvSubtitle">字幕</label><select id="mkvSubtitle"></select><button id="applyMkvTracks" type="button">应用轨道</button><p id="mkvStatus" role="status"></p></section><a id="localPlaylist">下载播放列表（M3U）</a><details><summary>播放器地址</summary><input id="localStreamUrl" readonly style="width:100%" aria-label="媒体串流地址"></details></section></dialog>`);
let mpegtsPlayer=null,webPlayer=null,playbackGeneration=0;
function releaseWebPlayer(){
 const host=$("embeddedPlayerHost");
 if(mpegtsPlayer){const old=mpegtsPlayer;mpegtsPlayer=null;try{old.pause()}catch{}try{old.unload()}catch{}try{old.detachMediaElement()}catch{}try{old.destroy()}catch{}}
 if(webPlayer){const old=webPlayer;webPlayer=null;try{old.dispose()}catch{}}
 for(const video of host.querySelectorAll("video")){try{video.pause();video.removeAttribute("src");video.load()}catch{}}
 host.replaceChildren();
}
const theater=$("localPlayerModal"),optionsPanel=$("theaterOptions"),settings=$("theaterSettings");
let hideTimer,playSignal,keyboardNavigation=false;
if(standalone){
 theater.classList.add("immersed");
 const stage=document.createElement("div"),host=$("embeddedPlayerHost");
 stage.className="screen-wall";host.before(stage);stage.append(host);
}
function showChrome(){
 clearTimeout(hideTimer);
 theater.classList.remove("immersed");
 if((standalone||theater.classList.contains("playing"))&&optionsPanel.hidden){
  hideTimer=setTimeout(()=>{
   if(theater.open&&optionsPanel.hidden&&(standalone?!keyboardNavigation:!theater.querySelector(":focus-visible")))
    theater.classList.add("immersed");
  },3000);
 }
}
function showOptions(open){
 optionsPanel.hidden=!open;
 settings.setAttribute("aria-expanded",String(open));
 showChrome();
}
settings.onclick=()=>showOptions(optionsPanel.hidden);
$("closeTheater").onclick=()=>theater.close();
theater.oncancel=e=>{if(!optionsPanel.hidden){e.preventDefault();showOptions(false);settings.focus()}};
theater.onclose=()=>{
 playbackGeneration++;clearInterval(playSignal);clearTimeout(hideTimer);
 theater.classList.remove("playing","immersed");showOptions(false);
 optionsPanel.querySelector("details").open=false;
 releaseWebPlayer();
 if(standalone){window.close();location.replace("/");return}
 $("localStreamUrl").value="";$("localPlaylist").removeAttribute("href");
};
theater.onfocusin=()=>{if(!standalone||keyboardNavigation)showChrome()};
theater.onpointermove=theater.onpointerdown=()=>{keyboardNavigation=false;showChrome()};
if(standalone){
 document.addEventListener("keydown",e=>{
  if(!theater.open||!theater.classList.contains("immersed"))return;
  keyboardNavigation=e.key==="Tab";
  showChrome();
  if(e.key==="Tab"){
   e.preventDefault();
   $("webPlaybackToggle").focus();
  }
 },true);
}
theater.onkeydown=e=>{
 if(e.key==="Tab")keyboardNavigation=true;
 showChrome();
 if(e.key==="Escape"&&!optionsPanel.hidden){
  e.preventDefault();showOptions(false);settings.focus();return;
 }
 if(e.key===" "&&e.target===theater){e.preventDefault();$("webPlaybackToggle").click()}
};
function theaterEvents(video){
 const time=seconds=>{
  if(!Number.isFinite(seconds))return "--:--";
  const h=Math.floor(seconds/3600);
  return (h?h+":":"")+[Math.floor(seconds/60)%60,Math.floor(seconds)%60].map(n=>String(n).padStart(2,"0")).join(":");
 };
 const update=()=>{
  const value=time(video.currentTime)+" / "+time(video.duration);
  if($("theaterTime").textContent!==value)$("theaterTime").textContent=value;
 };
 update();video.addEventListener("timeupdate",update);video.addEventListener("durationchange",update);
 const signal=()=>fetch("/api/player/active",{method:"POST",headers:{"X-MediaHub-Key":key}}).catch(()=>{});
 video.addEventListener("play",()=>{
  clearInterval(playSignal);signal();playSignal=setInterval(signal,4000);
  theater.classList.add("playing");if(!standalone||!theater.classList.contains("immersed"))showChrome();
 });
 video.addEventListener("pause",()=>{
  clearInterval(playSignal);theater.classList.remove("playing");showChrome();
 });
}
async function setupMkvTracks(item,generation,element){
 const panel=$("mkvOptions"),audio=$("mkvAudio"),sub=$("mkvSubtitle"),status=$("mkvStatus"),apply=$("applyMkvTracks");
 panel.hidden=false;audio.replaceChildren();sub.replaceChildren(new Option("关闭字幕",""));status.textContent="正在读取 MKV 轨道…";apply.disabled=true;
 let selectedAudio=null,subtitleTrack=null;
 try{
  const tracks=await api("/api/player/mkv/tracks",{method:"POST",headers:{"Content-Type":"application/json"},body:JSON.stringify({path:item.path})});
  if(generation!==playbackGeneration)return;
  const nativeAudio=element.audioTracks;
  const canSwitch=!!nativeAudio && nativeAudio.length>1;
  const audios=tracks.filter(t=>t.type==="audio");
  audios.forEach((t,i)=>{const label=[t.title,t.language,t.codec,t.channels?t.channels+" ch":"",t.default?"默认":""].filter(Boolean).join(" · ");const opt=new Option(label||"#"+t.index,String(t.index));opt.disabled=!canSwitch && i!==0;audio.add(opt)});
  audio.disabled=!canSwitch;
  for(const t of tracks.filter(t=>t.type==="subtitle")){
   const opt=new Option([t.title,t.language,t.codec].filter(Boolean).join(" · "),String(t.index));
   if(!["subrip","ass","ssa","webvtt","mov_text","text"].includes(t.codec)){opt.disabled=true;opt.textContent+=" · 图像字幕"}sub.add(opt);
  }
  const report=()=>{if(generation!==playbackGeneration)return;const n=element.audioTracks?.length||0;status.textContent=n>1?"浏览器支持音轨切换。":"浏览器无法切换内嵌音轨。文本字幕可按需加载。"};
  const refreshAudio=()=>{const list=element.audioTracks;audio.disabled=!list||list.length<2;for(let i=0;i<audio.options.length;i++)audio.options[i].disabled=(!list||list.length<2)&&i!==0;report()};
  element.addEventListener("loadedmetadata",refreshAudio);if(nativeAudio?.addEventListener)nativeAudio.addEventListener("addtrack",refreshAudio);
  audio.onchange=()=>{const list=element.audioTracks;if(!list||list.length<2)return;const index=audios.findIndex(t=>String(t.index)===audio.value);if(index<0||index>=list.length){status.textContent="浏览器音轨映射不可用。";return}for(let i=0;i<list.length;i++)list[i].enabled=i===index;status.textContent="音轨已切换。"};
  sub.onchange=()=>{apply.disabled=false};
  apply.onclick=async()=>{
   if(generation!==playbackGeneration)return;
   apply.disabled=true;
   try{
    if(subtitleTrack){subtitleTrack.remove();subtitleTrack=null}
    if(sub.value!==""){
     status.textContent="正在提取字幕…";
     const result=await api("/api/player/mkv/prepare",{method:"POST",headers:{"Content-Type":"application/json"},body:JSON.stringify({path:item.path,subtitle:Number(sub.value)})});
     if(generation!==playbackGeneration)return;
     subtitleTrack=document.createElement("track");subtitleTrack.kind="subtitles";subtitleTrack.label="MKV 字幕";subtitleTrack.srclang="und";subtitleTrack.src=result.subtitle;subtitleTrack.default=true;element.append(subtitleTrack);subtitleTrack.track.mode="showing";
    }
    status.textContent="字幕设置已应用。";
   }catch(e){status.textContent=e.message}finally{apply.disabled=false}
  };
  refreshAudio();apply.disabled=false;
 }catch(e){status.textContent=e.message}
}
async function openLocalPlayer(item){
 if(!standalone && !matchMedia("(max-width:760px), (pointer:coarse), (hover:none)").matches){
  window.open("/player.html?id="+encodeURIComponent(item.id),"_blank","noopener");
  return;
 }
 const generation=++playbackGeneration;$("mkvOptions").hidden=true;$("webPlaybackToggle").disabled=false;
 try{
  const media=await api("/api/player/prepare-with-subtitle",{method:"POST",headers:{"Content-Type":"application/json"},body:JSON.stringify({paths:[item.path]})});
  if(generation!==playbackGeneration)return;
  releaseWebPlayer();
  const element=document.createElement("video");element.id="embeddedPlayer";element.className="video-js";element.controls=true;element.playsInline=true;element.preload="metadata";element.style.cssText="display:block;width:100%;height:100%;object-fit:contain;background:#000";
  if(media.subtitle){const track=document.createElement("track");track.kind="subtitles";track.srclang="zh";track.label=media.subtitleName;track.src=media.subtitle;track.default=true;element.append(track)}
  $("embeddedPlayerHost").append(element); const toggle=$("webPlaybackToggle");toggle.textContent="播放";element.addEventListener("play",()=>toggle.textContent="暂停");element.addEventListener("pause",()=>toggle.textContent="播放");toggle.onclick=()=>{if(element.paused){const p=element.play();if(p&&p.catch)p.catch(e=>$("localPlayerHint").textContent=e.message)}else element.pause()};
  $("localPlayerTitle").textContent=item.name;$("localStreamUrl").value=media.video;$("localPlaylist").href=media.playlist;$("localPlayerTitle").title=item.name;
  theaterEvents(element);theater.showModal();
  $("localPlayerHint").textContent=media.subtitle?"已匹配字幕："+media.subtitleName:"未找到同名字幕。";
  if(item.path.toLowerCase().endsWith(".mkv")){ element.src=media.video; element.load(); await setupMkvTracks(item,generation,element); } else if(media.isTransportStream){
   if(!window.mpegts||!mpegts.isSupported())throw new Error("当前浏览器不支持 MPEG-TS 媒体源扩展。");
   const ts=mpegts.createPlayer({type:"mpegts",isLive:false,url:media.video},{enableWorker:true,enableStashBuffer:true});mpegtsPlayer=ts;
   ts.on(mpegts.Events.ERROR,(type,detail)=>{if(generation===playbackGeneration)$("localPlayerHint").textContent="MPEG-TS 播放错误："+type+" "+detail});
   ts.attachMediaElement(element);ts.load();const play=ts.play();if(play&&play.catch)play.catch(()=>{});
  }else if(window.videojs){webPlayer=videojs(element,{controls:true,fluid:false,fill:true,preload:"metadata"});webPlayer.src({src:media.video,type:media.mime})}
  else{element.src=media.video;element.load()}
 }catch(e){if(generation===playbackGeneration){if(theater.open){showChrome();$("localPlayerHint").textContent=e.message}else toast(e.message)}}
}