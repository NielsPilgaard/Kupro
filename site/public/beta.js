// The beta page's waitlist form (task 040): posts to the API and shows the next step. The page holds every word;
// this file only switches between its [data-step] blocks. Kept tiny and dependency-free: the rest of the site has no JS.
(() => {
  const root = document.querySelector('[data-beta]');
  if (!root) return;
  const api = root.dataset.api.replace(/\/$/, '') + '/api/v1/waitlist';
  const language = root.dataset.language;
  const consentText = root.dataset.consent;
  const steps = [...root.querySelectorAll('[data-step]')];
  const show = (...names) => {
    steps.forEach((s) => (s.hidden = !names.includes(s.dataset.step)));
    root.querySelector(`[data-step="${names[0]}"] [tabindex="-1"]`)?.focus();
  };
  const post = (path, body) =>
    fetch(api + path, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) });

  const params = new URLSearchParams(location.search);
  const confirm = params.get('confirm');
  const remove = params.get('remove');
  // Tokens leave the address bar at once, so they don't stay in history or get shared by accident.
  if (confirm || remove) history.replaceState(null, '', location.pathname);

  let email = '';
  const form = root.querySelector('#beta-form');
  const error = root.querySelector('#beta-err');
  const fail = (key) => {
    error.textContent = error.dataset[key];
    error.hidden = false;
  };
  form.addEventListener('submit', async (e) => {
    e.preventDefault();
    error.hidden = true;
    const value = form.elements.email.value.trim();
    if (!/^\S+@\S+\.\S+$/.test(value)) return fail('email');
    if (!form.elements.consent.checked) return fail('consent');
    const button = form.querySelector('button');
    button.disabled = true;
    try {
      const response = await post('', { email: value, language, consent: true, consentText, website: form.elements.website.value });
      if (response.status === 429) return fail('busy');
      if (!response.ok) return fail('failed');
      email = value;
      root.querySelectorAll('[data-email]').forEach((el) => (el.textContent = value));
      show('ask');
    } catch {
      fail('failed');
    } finally {
      button.disabled = false;
    }
  });

  // The answers go in a second request for the same address: an unconfirmed entry takes them (task 040).
  const ask = root.querySelector('#beta-ask');
  ask.addEventListener('submit', async (e) => {
    e.preventDefault();
    const pick = (name) => ask.querySelector(`input[name="${name}"]:checked`)?.value;
    const why = ask.elements.switchReason.value.trim();
    try {
      await post('', {
        email, language, consent: true, consentText,
        teamSize: pick('teamSize'), currentTool: pick('currentTool'), aiAgents: pick('aiAgents'),
        switchReason: why || undefined,
      });
    } finally {
      show('done', 'next');
    }
  });
  root.querySelector('#beta-skip').addEventListener('click', () => show('done', 'next'));

  if (confirm) {
    show('confirming');
    post('/confirm', { token: confirm })
      .then((r) => (r.ok ? show('confirmed', 'next') : show('confirm-failed', 'form', 'next')))
      .catch(() => show('confirm-failed', 'form', 'next'));
  } else if (remove) {
    // A button, not an automatic request: mail scanners open links, and a removal can't be undone.
    show('remove');
    root.querySelector('#beta-remove').addEventListener('click', () =>
      post('/remove', { token: remove })
        .then((r) => show(r.ok ? 'removed' : 'remove-failed'))
        .catch(() => show('remove-failed')),
    );
  } else {
    show('form', 'next');
  }
})();
