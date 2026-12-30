(checkOnly => {
  // Stay on the selected profile. Do not touch login prompts, tabs or other controls.
  if (!/^\/user\/[^/]+\/?$/.test(location.pathname)) return 'outside';
  const visible = el => el && el.getBoundingClientRect().width > 0 && el.getBoundingClientRect().height > 0;
  const findVisible = selector => [...document.querySelectorAll(selector)].find(visible);
  if (findVisible('#captcha_container, #captcha-verify-container, iframe[src*="captcha"], [id*="verify-bar"], #douyin_login_comp_flat_panel')) return 'verify';
  if (checkOnly) return 'ready';
  // Prefer the nested scroll surface. A combined selector matching both
  // parent and child would return the parent first in document order.
  const list = findVisible('[data-e2e="user-post-list"] [data-e2e="scroll-list"]') ||
    findVisible('[data-e2e="user-post-list-item"]') || findVisible('[data-e2e="user-post-list"]');
  const link = document.querySelector('a[href*="/note/"], a[href*="/video/"]');
  let root = list || link;
  const scrollable = el => el && el.scrollHeight > el.clientHeight + 10 &&
    /(auto|scroll|overlay)/.test(getComputedStyle(el).overflowY);
  while (root && !scrollable(root)) root = root.parentElement;
  if (!root) {
    const candidates = [...document.querySelectorAll('main, #douyin-right-container, div[class*="scroll"], #root > div > div')];
    root = candidates.filter(el => visible(el) && scrollable(el) && el.clientWidth > innerWidth * .5)
      .sort((a,b) => b.scrollHeight - a.scrollHeight)[0] || document.scrollingElement;
  }
  if (!root) return 'wait';
  const before = root.scrollTop;
  root.scrollTop = root.scrollHeight;
  return root.scrollTop === before ? 'wait' : 'moved';
})
