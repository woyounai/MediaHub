(() => {
 const themes = [
  ["midnight","午夜影院","深蓝玻璃 · 宽幅封面"],
  ["onyx","曜石极简","炭黑底色 · 横向卡片"],
  ["nebula","星云夜色","星空顶栏 · 悬浮封面"],
  ["amber","琥珀剧院","复古剧院 · 票根卡片"]
 ];
 const key="mh_theme";
 const motionKey="mh_theme_motion";
 const root=document.documentElement;
 const valid=value=>themes.some(([id])=>id===value)?value:"midnight";
 let saved=valid(localStorage.getItem(key));
 let savedMotion=localStorage.getItem(motionKey)!=="off";
 // Set the root before first paint. Only the four management pages load this script.
 root.dataset.theme=saved;
 root.dataset.motion=savedMotion?"on":"off";
 window.addEventListener("DOMContentLoaded",()=>{
  const open=document.createElement("button");
  open.id="themeSwitch";
  open.type="button";
  open.setAttribute("aria-haspopup","dialog");
  open.setAttribute("aria-label","界面主题");
  open.innerHTML='<svg viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="1.7" aria-hidden="true"><path d="M12 3a9 9 0 1 0 0 18c2.4 0 3.1-1.6 2.1-3.2-1.3-2.1-.2-3.4 2.5-3.4 3.4 0 4.4-1.7 4.4-4.1C21 6.4 16.9 3 12 3Z"/><g fill="currentColor" stroke="none"><circle cx="7" cy="12" r="1.4"/><circle cx="10" cy="7.9" r="1.4"/><circle cx="15.4" cy="8.3" r="1.4"/></g></svg><span>主题</span>';
  const header=document.querySelector("body>header");
  header.insertBefore(open,document.getElementById("languageSwitch"));
  const dialog=document.createElement("dialog");
  dialog.id="themePicker";
  dialog.setAttribute("aria-labelledby","themeTitle");
  dialog.innerHTML=`
   <form method="dialog">
    <h2 id="themeTitle">界面主题</h2>
    <p>选择主题预览效果，套用到此浏览器的媒体库和管理页面。</p>
    <div class="theme-grid">${themes.map(([id,name,description])=>`
     <label data-swatch="${id}">
      <span class="theme-scene" aria-hidden="true"><i></i><i></i><i></i></span>
      <span class="theme-label"><input type="radio" name="theme" value="${id}"><b>${name}</b></span>
      <small>${description}</small>
     </label>`).join("")}</div>
    <label class="motion-option"><span>动态背景</span>
     <input id="themeMotion" type="checkbox" role="switch">
    </label>
    <small class="motion-note">系统已开启减少动态效果，背景保持静止。</small>
    <div class="theme-actions"><button type="button" id="themeReset">恢复默认</button>
     <button type="button" value="cancel">取消</button><button class="primary" value="apply">套用</button></div>
   </form>`;
  document.body.append(dialog);
  const form=dialog.querySelector("form");
  const choices=form.elements.namedItem("theme");
  const motion=dialog.querySelector("#themeMotion");
  function preview(id,enabled){
   choices.value=id;
   root.dataset.theme=id;
   motion.checked=enabled;
   root.dataset.motion=enabled?"on":"off";
  }
  open.onclick=()=>{
   preview(saved,savedMotion);
   dialog.showModal();
   dialog.querySelector("input:checked").focus({preventScroll:true});
  };
  form.onchange=()=>preview(choices.value,motion.checked);
  dialog.querySelector("#themeReset").onclick=()=>preview("midnight",true);
  dialog.querySelector("button[value=cancel]").onclick=()=>dialog.close();
  form.onsubmit=e=>{
   if(e.submitter?.value==="apply"){
    saved=choices.value;
    savedMotion=motion.checked;
    localStorage.setItem(key,saved);
    localStorage.setItem(motionKey,savedMotion?"on":"off");
   }
  };
  dialog.onclose=()=>preview(saved,savedMotion);
  window.addEventListener("storage",e=>{
   if(e.key!==key&&e.key!==motionKey&&e.key!==null)return;
   saved=valid(localStorage.getItem(key));
   savedMotion=localStorage.getItem(motionKey)!=="off";
   if(!dialog.open)preview(saved,savedMotion);
  });
 });
})();
