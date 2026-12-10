// The landing hero's live board (task 050): one tab per standout feature, each acted out on the same sprint board.
// The page holds every word; this file only moves cards and shows or hides parts. Without it the captions read as a
// plain list and the board stays still. Kept tiny and dependency-free, like beta.js.
(() => {
  const root = document.querySelector('[data-pitch]');
  if (!root) return;
  const $ = (s) => root.querySelector(s);
  const tabs = [...root.querySelectorAll('[role="tab"]')];
  const caps = [...root.querySelectorAll('[data-cap]')];
  const cols = [...root.querySelectorAll('[data-col]')];
  const cards = [...root.querySelectorAll('[data-card]')];
  const card = (key) => cards.find((c) => c.dataset.card === key);
  const parts = ['[data-voice]', '[data-agent]', '[data-eu]', '[data-pop="voice"]', '[data-pop="agent"]'].map($);
  const still = matchMedia('(prefers-reduced-motion: reduce)').matches;
  const ROTATE = 7000;

  let current = 0;
  let auto = !still;
  const why = new Set(); // pause reasons: pointer, focus, view
  let gen = 0; // bumped by reset(), so frames from an older demo do nothing
  let left = ROTATE;
  let started = 0;
  let rotate;
  let steps = [];
  const at = (ms, f) => steps.push(setTimeout(f, ms));

  const who = (c, initial) => {
    const w = c.querySelector('.pb-who');
    w.textContent = initial;
    w.classList.toggle('set', !!initial);
  };
  const move = (c, col) => {
    cols[col].firstElementChild.after(c);
    c.dataset.col = col;
    c.classList.remove('flash');
    void c.offsetWidth;
    c.classList.add('flash');
  };
  // Measured here, in the visitor's browser: from the click to the next painted frame.
  const timed = (c, col) => {
    const t0 = performance.now();
    const g = gen;
    move(c, col);
    requestAnimationFrame(() =>
      requestAnimationFrame(() => {
        if (g !== gen) return;
        const lat = $('[data-lat]');
        lat.textContent = root.dataset.latency.replace('{ms}', Math.max(1, Math.round(performance.now() - t0)));
        lat.classList.add('on');
      }),
    );
  };

  const reset = () => {
    steps.forEach(clearTimeout);
    steps = [];
    gen++;
    $('[data-lat]').classList.remove('on');
    for (const c of cards) {
      cols[c.dataset.start].append(c);
      c.dataset.col = c.dataset.start;
      c.classList.remove('flash', 'agent');
      who(c, c.dataset.who);
    }
    parts.forEach((p) => p.classList.remove('on'));
    $('[data-said-out]').textContent = '';
  };

  // The card keys match the board in the i18n copy (pitch.cards).
  const demos = [
    () => {
      const said = root.dataset.said;
      const out = $('[data-said-out]');
      at(300, () => $('[data-voice]').classList.add('on'));
      if (still) at(400, () => (out.textContent = `“${said}”`));
      else for (let i = 1; i <= said.length; i++) at(600 + i * 28, () => (out.textContent = `“${said.slice(0, i)}”`));
      const done = (still ? 400 : 600 + said.length * 28) + 500;
      at(done, () => {
        move(card('KUP-218'), 1);
        who(card('KUP-218'), 'M');
      });
      at(done + 300, () => $('[data-pop="voice"]').classList.add('on'));
    },
    () => {
      at(400, () => $('[data-agent]').classList.add('on'));
      at(1400, () => card('KUP-139').classList.add('agent'));
      at(2300, () => {
        move(card('KUP-139'), 2);
        card('KUP-139').classList.add('agent');
      });
      at(2600, () => $('[data-pop="agent"]').classList.add('on'));
    },
    () => at(1200, () => timed(card('KUP-140'), 1)),
    () => at(300, () => $('[data-eu]').classList.add('on')),
  ];

  const arm = () => {
    clearTimeout(rotate);
    if (!auto || why.size) return;
    started = performance.now();
    rotate = setTimeout(() => show((current + 1) % tabs.length), left);
  };
  // Captions are announced only once the visitor has taken over, not on every rotation.
  const stop = () => {
    auto = false;
    $('#pb-panel').setAttribute('aria-live', 'polite');
    clearTimeout(rotate);
    root.querySelectorAll('.pb-run').forEach((r) => r.classList.remove('on'));
  };

  function show(n) {
    current = n;
    reset();
    tabs.forEach((t, k) => {
      t.setAttribute('aria-selected', String(k === n));
      t.tabIndex = k === n ? 0 : -1;
      const run = t.querySelector('.pb-run');
      run.classList.remove('on');
      void run.offsetWidth;
      if (k === n && auto) run.classList.add('on');
    });
    caps.forEach((c, k) => (c.hidden = k !== n));
    $('#pb-panel').setAttribute('aria-labelledby', tabs[n].id);
    demos[n]();
    left = ROTATE;
    arm();
  }

  // Rotation waits while the visitor points at, focuses or scrolls away from the hero; it resumes once none applies.
  const pause = (reason) => {
    if (!auto) return;
    if (!why.size) {
      clearTimeout(rotate);
      left -= performance.now() - started;
      root.classList.add('pb-paused');
    }
    why.add(reason);
  };
  const resume = (reason) => {
    if (!auto || !why.delete(reason) || why.size) return;
    root.classList.remove('pb-paused');
    arm();
  };
  root.addEventListener('mouseenter', () => pause('pointer'));
  root.addEventListener('mouseleave', () => resume('pointer'));
  root.addEventListener('focusin', () => pause('focus'));
  root.addEventListener('focusout', (e) => root.contains(e.relatedTarget) || resume('focus'));
  new IntersectionObserver(([e]) => (e.isIntersecting ? resume('view') : pause('view'))).observe(root);

  tabs.forEach((t, k) => {
    t.addEventListener('click', () => {
      stop();
      show(k);
    });
    t.addEventListener('keydown', (e) => {
      const to = { ArrowRight: k + 1, ArrowLeft: k - 1, Home: 0, End: tabs.length - 1 }[e.key];
      if (to === undefined) return;
      e.preventDefault();
      stop();
      const n = (to + tabs.length) % tabs.length;
      show(n);
      tabs[n].focus();
    });
  });
  for (const c of cards)
    c.addEventListener('click', () => {
      stop();
      steps.forEach(clearTimeout);
      timed(c, (Number(c.dataset.col) + 1) % cols.length);
    });

  root.classList.add('pb-js');
  $('#pb-panel').setAttribute('role', 'tabpanel');
  $('.pb-tabs').hidden = false;
  show(0);
})();
