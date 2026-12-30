'use strict';

const $ = id => document.getElementById(id);
const glyphs = {
  help:'M22 12a10 10 0 1 1-20 0 10 10 0 1 1 20 0 M9 9a3 3 0 1 1 4 3c-.8.4-1 .9-1 1.8M12 17h.01',
  info:'M22 12a10 10 0 1 1-20 0 10 10 0 1 1 20 0 M12 11v6M12 7h.01',
  open:'M3 19V6q0-2 2-2h5l2 3h7q2 0 2 2M4 19l2-8h17l-2 8q-.2 1-2 1H5q-2 0-2-2',
  folder:'M4 5h6l2 3h8q2 0 2 2v8q0 2-2 2H4q-2 0-2-2V7q0-2 2-2z M3 10h18',
  link:'M9 14l6-6M8 9l4-4a5 5 0 1 1 7 7l-3 3M16 15l-4 4a5 5 0 1 1-7-7l3-3',
  paste:'M8 5H5q-1 0-1 2v13q0 1 2 1h12q2 0 2-2V6q0-1-2-1h-2M9 3h6v4H9zM8 12h8M8 16h6',
  arrow:'M4 12h16m-7-7 7 7-7 7',
  save:'M4 15v4q0 1 2 1h12q2 0 2-1v-4M12 3v12m-5-5 5 5 5-5',
  sort:'M5 4v15l-3-3M10 5h11M10 11h8M10 17h5',
  list:'M3 5h2M9 5h12M3 12h2M9 12h12M3 19h2M9 19h12',
  grid:'M3 3h7v7H3zM14 3h7v7h-7zM3 14h7v7H3zM14 14h7v7h-7z',
  photos:'M8 3h13v13H8zM4 7v13h13',
  check:'M5 12l5 5 9-10',
  close:'M6 6l12 12M6 18 18 6'
};
function icon(el, name) {
  // Only locally defined paths are inserted as markup. Remote captions stay plain text.
  el.innerHTML = '<svg aria-hidden="true" viewBox="0 0 24 24" stroke="currentColor" stroke-width="1.85" fill="none" stroke-linejoin="round" stroke-linecap="round"><path d="'+glyphs[name]+'"/></svg>';
}
document.querySelectorAll('[data-icon]').forEach(el => icon(el,el.dataset.icon));
function send(action, more = {}) {
  if (window.chrome?.webview) window.chrome.webview.postMessage({action,...more});
  else toast('请从 Windows 版拾光中使用此功能。');
}

const items = new Map(), selected = new Set(), failed = new Map(), processed = new Map();
let phase = 'idle', newest = true, missing = [], total = 0, partial = false, timer;
let flat = false;
const lists = {flat:false,grouped:true};
function showListSetting() {
  $('manifest').setAttribute('aria-checked',String(lists[flat ? 'flat' : 'grouped']));
  $('manifest').title = flat ? '开启后在当前目录更新一份本次汇总清单' : '开启后在每篇作品的目录内更新清单';
}
$('manifest').onclick = () => {
  if (phase === 'saving') return;
  const key = flat ? 'flat' : 'grouped';
  lists[key] = !lists[key];
  showListSetting();
  try { localStorage.setItem('manifest.'+key,String(lists[key])); } catch (_) { /* Session only. */ }
  toast(lists[key] ? (flat ? '本次保存会更新一份汇总清单。' : '每篇作品会单独生成清单。') : '只保存图片，已有清单保持不变。');
};
function layout(value, userAction) {
  if (phase === 'saving' || (userAction && value === flat)) return;
  flat = value;
  $('flat').setAttribute('aria-pressed',String(flat));
  $('grouped').setAttribute('aria-pressed',String(!flat));
  showListSetting();
  if (!userAction) return;
  try { localStorage.setItem('saveLayout',flat ? 'flat' : 'grouped'); } catch (_) { /* Session only. */ }
  if (processed.size) {
    clearProgress();
    status('保存方式已更改，已存图片仍在原处。' + (partial ? ' 主页可能未读完。' : ''),partial);
    summary();
  }
  toast(flat ? '所有图片将直接存入所选文件夹。' : '每篇作品将单独建文件夹。');
}
try {
  for (const key of Object.keys(lists)) {
    const saved = localStorage.getItem('manifest.'+key);
    if (saved !== null) lists[key] = saved === 'true';
  }
  layout(localStorage.getItem('saveLayout') === 'flat',false);
} catch (_) { layout(false,false); }
$('flat').onclick = () => layout(true,true);
$('grouped').onclick = () => layout(false,true);
function toast(text) {
  $('toast').textContent = text;
  $('toast').hidden = false;
  clearTimeout(timer);
  timer = setTimeout(() => { $('toast').hidden = true; }, 3800);
}
function summary() {
  const busy = phase !== 'idle', scanning = phase === 'reading', saving = phase === 'saving';
  $('scan').disabled = $('url').disabled = $('paste').disabled = busy;
  $('choose').disabled = $('manifest').disabled = $('flat').disabled = $('grouped').disabled = saving;
  $('clear').disabled = busy;
  $('save').disabled = busy || !selected.size;
  $('stop').hidden = !busy;
  $('stop').textContent = saving ? '停止保存' : '结束读取';
  $('reopen').hidden = !scanning;
  $('gaps').hidden = !missing.length && !failed.size;
  $('controls').hidden = !items.size;
  $('empty').hidden = items.size > 0;
  $('count').textContent = items.size;
  $('all').textContent = selected.size === items.size ? '取消全选' : '全选';
  $('all').disabled = saving;
  $('progress').hidden = !saving;
  if (!saving) {
    let n = 0;
    selected.forEach(id => { n += items.get(id).count; });
    $('summary').textContent = '已选 ' + selected.size + ' 篇 · ' + n + ' 张图片';
  }
}
function status(text, warn = false) {
  $('message').textContent = text;
  $('status').classList.toggle('warn',warn);
  $('status').hidden = false;
}
function choose(id, want) {
  if (want) selected.add(id);
  else selected.delete(id);
  items.get(id).el.setAttribute('aria-pressed',String(want));
}
function albumCard(a) {
  const el = document.createElement('button');
  el.className = 'card';
  el.innerHTML = '<span class="check"></span><span class="preview"><span class="fallback">图片预览</span><img loading="lazy" referrerpolicy="no-referrer" alt=""><span class="badge"><i></i><span></span></span></span><span class="caption"></span><span class="meta"><span class="date"></span><span class="state"></span></span>';
  icon(el.querySelector('.check'),'check');
  icon(el.querySelector('.badge i'),'photos');
  el.querySelector('.badge span').textContent = a.count + ' 张';
  el.querySelector('.caption').textContent = a.title || '图集 ' + a.id;
  el.title = (a.title || '图集') + '\n作品 ' + a.id;
  el.querySelector('.date').textContent = a.date || '日期未知';
  const img = el.querySelector('img');
  img.onload = () => { el.querySelector('.fallback').hidden = true; };
  img.onerror = () => { img.hidden = true; el.querySelector('.fallback').textContent = '暂无预览'; };
  img.src = a.thumb;
  el.onclick = () => {
    if (phase === 'saving') return;
    choose(a.id,!selected.has(a.id));
    summary();
  };
  return el;
}
function sortCards() {
  const sorted = [...items.values()].sort((a,b) => (newest ? -1 : 1) *
    (a.date.localeCompare(b.date) || a.id.localeCompare(b.id)));
  sorted.forEach(a => $('grid').append(a.el));
}
function clearProgress() {
  failed.clear();
  processed.clear();
  for (const a of items.values()) {
    a.el.querySelector('.state').textContent = '';
    a.el.classList.remove('failed');
  }
}
function receive(m) {
  switch (m.kind) {
    case 'folder':
      if ($('path').title && $('path').title !== m.path) {
        clearProgress();
        status('保存位置已更改。再次保存时，将检查新目录中的文件。' + (partial ? ' 主页可能未读完。' : ''),partial);
        summary();
      }
      $('path').title = $('path').textContent = m.path;
      break;
    case 'notice': toast(m.text); break;
    case 'paste':
      if (!m.text) return toast('剪贴板里没有文字。');
      $('url').value = m.text.slice(0,8192);
      $('url').focus();
      break;
    case 'start':
      phase = 'reading';
      $('url').value = m.url;
      items.clear(); selected.clear(); clearProgress(); missing = []; partial = false;
      $('author').textContent = '';
      $('grid').replaceChildren();
      $('emptyTitle').textContent = '正在读取作品';
      $('emptyText').textContent = '请在抖音窗口完成登录或验证，窗口会在读到末页后关闭。';
      status('正在打开抖音主页…');
      summary();
      break;
    case 'items':
      for (const a of m.items) {
        const old = items.get(a.id);
        a.el = albumCard(a);
        if (old) old.el.replaceWith(a.el);
        else $('grid').append(a.el);
        items.set(a.id,a);
        choose(a.id,!old || selected.has(a.id));
        if (a.author) $('author').textContent = a.author;
      }
      missing = m.missing;
      status('已读到 ' + items.size + ' 篇图文，跳过 ' + m.videos + ' 条视频。');
      summary();
      break;
    case 'finish':
      phase = 'idle';
      missing = m.missing;
      partial = !m.complete;
      $('emptyTitle').textContent = partial ? '还没读到图集' : '未发现可保存的图集';
      $('emptyText').textContent = partial ? '请确认使用作者主页链接，登录后重新载入。' : '可以更换作者主页再试。';
      status((partial ? '读取已结束，可能还有未加载的作品。' : '已读到网页末页。') +
        '跳过 ' + m.videos + ' 条视频。' + (missing.length ? '另有 ' + missing.length + ' 篇图文数据不完整。' : ''), partial || missing.length);
      sortCards();
      summary();
      break;
    case 'beginSave':
      phase = 'saving';
      total = m.total;
      clearProgress();
      $('progress').max = total;
      $('progress').value = 0;
      $('summary').textContent = '0 / ' + total + ' 张';
      summary();
      status('正在检查本地文件并保存图片…');
      break;
    case 'progress': {
      const n = m.saved + m.skipped + m.failed;
      $('progress').value = n;
      $('summary').textContent = n + ' / ' + total + ' 张';
      const a = items.get(m.id);
      if (m.state === 'failed') {
        if (!failed.has(m.id)) failed.set(m.id,[]);
        failed.get(m.id).push(m.index+1);
        a.el.classList.add('failed');
        $('gaps').hidden = false;
      }
      const k = (processed.get(m.id) || 0) + 1;
      processed.set(m.id,k);
      a.el.querySelector('.state').textContent = failed.has(m.id) ? '缺 ' + failed.get(m.id).length + ' 张' :
        (k === a.count ? '已保存' : k + ' / ' + a.count);
      status('新增 ' + m.saved + ' 张，已有 ' + m.skipped + ' 张，失败 ' + m.failed + ' 张。',m.failed);
      break;
    }
    case 'done': {
      phase = 'idle';
      const left = total - m.saved - m.skipped - m.failed;
      status((m.error || (m.cancelled ? '已停止。' : '本次保存结束。')) + '新增 ' + m.saved + ' 张，已有 ' + m.skipped +
        ' 张，失败 ' + m.failed + ' 张。' + (left ? '还有 ' + left + ' 张未处理。' : '') +
        (m.failed || left ? '可再次保存补齐。' : '') + (partial ? ' 主页可能未读完。' : '') +
        (missing.length ? ' 另有 ' + missing.length + ' 篇数据不完整。' : ''), !!(partial || missing.length || m.failed || left || m.error));
      summary();
      break;
    }
  }
}
$('scanForm').onsubmit = e => {
  e.preventDefault();
  if (!$('url').value.trim()) { $('url').focus(); return toast('请先粘贴抖音作者主页链接。'); }
  if (phase === 'idle') send('scan',{value:$('url').value.trim()});
};
for (const action of ['paste','open','choose','stop']) $(action).onclick = () => send(action);
$('reopen').onclick = () => send('reader');
$('all').onclick = () => {
  const want = selected.size !== items.size;
  items.forEach(a => choose(a.id,want));
  summary();
};
$('sort').onclick = () => {
  newest = !newest;
  $('sort').querySelector('span').textContent = newest ? '最新发布' : '最早发布';
  sortCards();
};
$('mode').onclick = () => icon($('mode').firstElementChild,$('grid').classList.toggle('rows') ? 'grid' : 'list');
$('save').onclick = () => send('save',{ids:[...selected],flat,manifest:lists[flat ? 'flat' : 'grouped']});
$('help').onclick = () => $('guide').showModal();
$('about').onclick = () => $('credits').showModal();
const lines = ['别的龙收集金币，我收集光。','照片有备份，回忆才敢去冒险。','就算是莫比乌斯环，也只存一圈。','你负责按快门，我负责守住这一瞬。'];
let quote = 0;
$('portrait').onclick = () => {
  quote = (quote + 1) % lines.length;
  $('quote').textContent = '「' + lines[quote] + '」';
};
$('clear').onclick = () => {
  if (confirm('清除拾光内的抖音登录信息和缓存？下次可能需要重新登录。已保存的图片不会被删除。')) {
    $('guide').close(); send('clearLogin');
  }
};
$('gaps').onclick = () => {
  const list = $('gapList');
  list.replaceChildren();
  const line = text => {
    const p = document.createElement('p');
    p.textContent = text;
    list.append(p);
  };
  if (missing.length) {
    line('以下作品的图片信息不完整，未加入保存队列。请重新读取主页或在抖音核对作品编号。');
    missing.forEach(id => line(id));
  }
  if (failed.size) {
    line('以下图片保存失败。可再次保存所选图集，如仍失败请重新读取主页刷新图片地址。');
    failed.forEach((indexes,id) => line((items.get(id).title || id) + '　缺少第 ' + indexes.join('、') + ' 张'));
  }
  $('details').showModal();
};
document.querySelectorAll('.dismiss').forEach(el => el.onclick = () => el.closest('dialog').close());
if (window.chrome?.webview) {
  window.chrome.webview.addEventListener('message',e => receive(e.data));
  send('init');
}
