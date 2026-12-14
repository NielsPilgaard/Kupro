// The Features page's demos (task 053). The page holds every word and reads complete without this file, which only moves
// cards, switches what is shown and fills the number templates in data attributes. Same-origin, no dependencies.
(() => {
  const root = document.querySelector('[data-features]');
  if (!root) return;
  const one = (s, el = root) => el.querySelector(s);
  const all = (s, el = root) => [...el.querySelectorAll(s)];
  const press = (buttons, on) => buttons.forEach((b) => b.setAttribute('aria-pressed', String(b === on)));

  // Hints and controls that do nothing without JavaScript.
  all('[data-js]').forEach((el) => (el.hidden = false));
  // Buttons that hold sample text: readable from the start, pressable from here.
  all('button:disabled').forEach((button) => (button.disabled = false));

  // Track: a click moves a task one column on (Done wraps to Backlog), and the epic follows.
  const cols = all('[data-col]');
  const leaves = all('[data-leaf]');
  all('[data-task]').forEach((task) =>
    task.addEventListener('click', () => {
      const next = (cols.indexOf(task.parentElement) + 1) % cols.length;
      cols[next].append(task);
      task.focus(); // moving the node drops focus
      leaves[task.dataset.task].dataset.state = next;
      const done = all('[data-task]', cols[cols.length - 1]).length;
      const percent = `${Math.round((done / leaves.length) * 100)}%`;
      one('[data-percent]').textContent = percent;
      one('[data-meter]').style.width = percent;
    }),
  );

  // Plan: more or fewer people, and each month says what it needs or how many are missing.
  const plan = one('[data-plan]');
  const output = one('[data-people]');
  const number = new Intl.NumberFormat(document.documentElement.lang, { maximumFractionDigits: 1 });
  const fill = (text, n) => text.replace('{n}', number.format(n));
  all('[data-step]').forEach((button) =>
    button.addEventListener('click', () => {
      const people = Math.min(6, Math.max(1, Number(output.dataset.people) + Number(button.dataset.step)));
      output.dataset.people = people;
      output.textContent = people === 1 ? plan.dataset.one : fill(plan.dataset.many, people);
      one('[data-gantt]').style.setProperty('--have', people);
      all('[data-month]').forEach((month) => {
        const need = Number(month.dataset.month);
        month.classList.toggle('over', need > people);
        one('span', month).textContent = need > people ? fill(plan.dataset.short, need - people) : fill(plan.dataset.need, need);
      });
    }),
  );

  // Talk: pick a sentence, or the language it is said in.
  const groups = all('[data-lang]');
  groups.forEach((group) => {
    const says = all('[data-say]', group);
    says.forEach((say) =>
      say.addEventListener('click', () => {
        press(says, say);
        all('[data-got]', group).forEach((got) => (got.hidden = got.dataset.got !== say.dataset.say));
      }),
    );
  });
  const speaks = all('[data-speak]');
  speaks.forEach((button) =>
    button.addEventListener('click', () => {
      press(speaks, button);
      groups.forEach((group) => (group.hidden = group.dataset.lang !== button.dataset.speak));
    }),
  );

  // Agents: each door adds its line to the top of the log.
  const log = one('[data-log]');
  const lines = Object.fromEntries(all('[data-by]', log).map((li) => [li.dataset.by, li.cloneNode(true)]));
  const doors = all('[data-door]');
  doors.forEach((door) =>
    door.addEventListener('click', () => {
      press(doors, door);
      const line = lines[door.dataset.door].cloneNode(true);
      line.classList.add('new');
      log.prepend(line);
      while (log.children.length > 3) log.lastElementChild.remove();
    }),
  );

  // One team: dim the cards without the label.
  const filters = all('[data-filter]');
  filters.forEach((button) =>
    button.addEventListener('click', () => {
      press(filters, button);
      const label = button.dataset.filter;
      all('[data-labels]').forEach((card) => card.classList.toggle('off', !!label && !card.dataset.labels.split(' ').includes(label)));
    }),
  );
})();
