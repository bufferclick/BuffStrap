// Renders the alpha tester credits from site/data/testers.json, which CI writes
// from Discord. The list is checked every second, always against a unique URL so
// no cache can serve an old copy, and it is only redrawn when it really changed.
(() => {
  const section = document.querySelector('[data-testers]');
  const list = document.querySelector('[data-tester-list]');
  if (!section || !list) return;

  const refresh = 1000;
  let lastSeen = '';

  function render(testers) {
    list.replaceChildren();

    for (const tester of testers) {
      const item = document.createElement('li');
      item.className = 'tester';

      if (tester.avatar) {
        const image = document.createElement('img');
        image.src = tester.avatar;
        image.alt = '';
        image.loading = 'lazy';
        image.width = 28;
        image.height = 28;
        item.append(image);
      }

      const name = document.createElement(tester.url ? 'a' : 'span');
      name.textContent = tester.name || 'Tester';

      if (tester.url) {
        name.href = tester.url;
        name.target = '_blank';
        name.rel = 'noopener noreferrer';
        name.className = 'tester-name';
      }

      item.append(name);
      list.append(item);
    }

    section.hidden = testers.length === 0;
  }

  function load() {
    fetch('site/data/testers.json?t=' + Date.now(), { cache: 'no-store' })
      .then((response) => (response.ok ? response.json() : null))
      .then((data) => {
        const testers = Array.isArray(data?.testers) ? data.testers : [];
        const signature = JSON.stringify(testers);

        // A second on second poll should not rebuild the list for nothing.
        if (signature === lastSeen) return;

        lastSeen = signature;
        render(testers);
      })
      .catch(() => { /* Keep whatever is already shown. */ })
      .finally(() => setTimeout(load, refresh));
  }

  load();
})();
