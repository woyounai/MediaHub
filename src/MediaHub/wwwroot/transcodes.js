(() => {
  const $ = id => document.getElementById(id);
  const states = {running:'处理中', queued:'排队中', canceling:'正在取消', finishing:'正在保存',
    completed:'已完成', failed:'转码失败', canceled:'已取消'};
  const active = job => ['running','finishing','canceling'].includes(job.status);
  const clock = n => [Math.floor(n/3600), Math.floor(n/60)%60, Math.floor(n)%60]
    .map(v => String(v).padStart(2,'0')).join(':');
  const date = s => new Date(s).toLocaleString();
  let tasks = [], tab = 'all', busy = false, request = 0;

  async function api(path = '') {
    const response = await fetch('/api/transcodes'+path, {
      method:path?'POST':'GET', headers:{'X-MediaHub-Key':localStorage.getItem('mh_api_key')||''},
      signal:AbortSignal.timeout(10000)
    });
    if(response.status===401) throw Error('请返回媒体库连接服务器。');
    const value = await response.json();
    if(!response.ok) throw Error(value.error || '任务操作失败。');
    return value;
  }

  function update(row, job, position) {
    const el = selector => row.querySelector(selector);
    const {status, input, seconds, duration, speed, finished, output} = job;
    const percent = status==='completed' ? 100 : duration>0 ? Math.min(99.9, seconds/duration*100) : null;
    el('h2').textContent = input.paths[0].split('\\').pop();
    el('.status-pill').textContent = states[status]+(position?' · '+position:'');
    el('.mode').textContent = input.transcode?'H.264':'直接封装';
    el('.lock').hidden = !!finished;
    el('.task-progress').hidden = status==='queued' || (!!finished && !output && !seconds);
    if(percent===null) el('progress').removeAttribute('value');
    else el('progress').value = percent;
    el('.task-progress span').textContent = percent===null?'—':percent.toFixed(1)+'%';
    el('.metrics').textContent = status==='running' ?
      clock(seconds)+(duration>0?' / '+clock(duration):'')+(speed>0?' · '+speed.toFixed(2)+'×':'')+
      (duration>seconds && speed>0?' · 预计剩余 '+clock((duration-seconds)/speed):'') : '';
    el('.error').textContent = job.error || '';
    el('time').textContent = date(job.created);
    el('.end').hidden = !finished;
    if(finished) el('.end time').textContent = date(finished);
    el('.output').hidden = !output;
    el('.output .download-user-content').textContent = output || '';
    el('details div').textContent = input.paths.join('\n');
    el('[data-action=cancel]').hidden = !['queued','running'].includes(status);
    el('[data-action=retry]').hidden = !['failed','canceled'].includes(status);
    el('[data-action=remove]').hidden = !finished;
  }

  function render(){
    const query = $('searchTasks').value.trim().toLowerCase();
    const queued = tasks.filter(j=>j.status==='queued');
    const positions = new Map(queued.map((j,i)=>[j.id,i+1]));
    const history = tasks.filter(j=>j.finished).reverse();
    const running = tasks.filter(active);
    $('counts').textContent = '进行中 '+running.length+'   ·   排队中 '+queued.length+'   ·   历史记录 '+history.length;
    const list = $('taskList');
    const rows = new Map(Array.from(list.children, row=>[row.dataset.id,row]));
    let count = 0;
    for(const job of [...running,...queued,...history]){
      if(tab!=='all' && tab!==job.status && !(tab==='active' && active(job)) && !(tab==='history' && job.finished)) continue;
      if(query && ![...job.input.paths,job.output].join(' ').toLowerCase().includes(query)) continue;
      const row = rows.get(job.id) || $('jobTemplate').content.firstElementChild.cloneNode(true);
      rows.delete(job.id);
      row.dataset.id = job.id;
      const position = positions.get(job.id);
      const signature = [job.status,job.seconds,job.speed,job.duration,position].join("|");
      if(row.signature!==signature){
        update(row,job,position);
        row.signature=signature;
      }
      if(list.children[count]!==row) list.insertBefore(row,list.children[count]||null);
      count++;
    }
    rows.forEach(row=>row.remove());
    $('empty').hidden = count!==0;
  }

  async function refresh(){
    const version = ++request;
    try{
      const data = await api();
      if(version!==request) return;
      tasks=data;
      $('connection').textContent='';
      render();
    }catch(e){
      if(version===request) $('connection').textContent=e.message==='请返回媒体库连接服务器。'?e.message:'无法刷新转码任务，正在重连…';
    }
  }

  document.querySelectorAll('[data-tab]').forEach(button=>button.onclick=()=>{
    tab=button.dataset.tab;
    document.querySelectorAll('[data-tab]').forEach(b=>b.setAttribute('aria-pressed',b===button));
    render();
  });
  $('searchTasks').oninput=render;
  $('taskList').onclick=async event=>{
    const button=event.target.closest('[data-action]');
    if(!button || busy) return;
    const action=button.dataset.action;
    if(action==='remove' && !confirm('只移除历史记录，保留所有文件？')) return;
    if(action==='cancel' && !confirm('取消此转码任务？')) return;
    busy=button.disabled=true;
    $('notice').textContent='';
    try{
      await api('/'+button.closest('article').dataset.id+'/'+action);
      if(action==='retry'){
        $('searchTasks').value='';
        document.querySelector('[data-tab=all]').click();
      }
    }catch(e){
      $('notice').textContent=e.message;
      setTimeout(()=>$('notice').textContent='',5000);
    }finally{
      await refresh();
      busy=button.disabled=false;
    }
  };
  async function poll(){
    if(!busy && !document.hidden) await refresh();
    setTimeout(poll,1000);
  }
  document.addEventListener('visibilitychange',()=>{if(!document.hidden) refresh()});
  poll();
})();
