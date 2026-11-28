// Renders the alpha tester credits from site/data/testers.json, which CI writes
// from Discord. Nothing is fetched when the file is missing, so the section stays
// hidden until the list exists.
(() => {
  const section = document.querySelector('[data-testers]');
  const list = document.querySelector('[data-tester-list]');
  if (!section || !list) return;

  fetch('site/data/testers.json', { cache: 'no-cache' })
    .then((response) => (response.ok ? response.json() : null))
    .then((data) => {
      const testers = Array.isArray(data?.testers) ? data.testers : [];
      if (testers.length === 0) return;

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

      section.hidden = false;
    })
    .catch(() => { /* No list yet, nothing to show. */ });
})();
