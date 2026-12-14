// The landing hero's to-do list (task 053): ticks itself off once as people talk, then stays done. The page holds every
// word and renders the finished list, so it reads right without this file and with reduced motion. No dependencies.
(() => {
  const root = document.querySelector('[data-chores]');
  if (!root || matchMedia('(prefers-reduced-motion: reduce)').matches) return;
  const items = [...root.querySelectorAll('li')];
  const heard = root.querySelector('[data-heard]');
  const finished = heard.textContent;
  const STEP = 1700;
  const VISIBLE = 0.4;

  const tick = (i) => {
    if (i === items.length) {
      heard.textContent = finished;
      root.classList.remove('playing');
      return;
    }
    heard.textContent = items[i].dataset.said;
    items[i].classList.add('done');
    setTimeout(() => tick(i + 1), STEP);
  };

  root.classList.add('playing');
  items.forEach((li) => li.classList.remove('done'));
  heard.textContent = '…';
  // On a phone the list starts below the text: wait until it can be seen. The first callback comes at any ratio, so check it.
  const seen = new IntersectionObserver(
    ([entry]) => {
      if (entry.intersectionRatio < VISIBLE) return;
      seen.disconnect();
      setTimeout(() => tick(0), 800);
    },
    { threshold: VISIBLE },
  );
  seen.observe(root);
})();
