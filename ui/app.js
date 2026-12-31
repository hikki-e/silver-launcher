const $ = id => document.getElementById(id);
const VIEWS = ['chests', 'items', 'logs', 'advanced'];
const KINDS = { low: 'Small', mid: 'Medium', high: 'Large', mailbox: 'Mailbox', sky: 'Sky chest', safe: 'Safe', other: 'Other' };
const SEALS = {
  quest: 'sealed by a Mini Enigma or quest', patrol: 'sealed until its patrol is defeated',
  lock: 'behind a lock to pick', instance: 'on a separate map outside the city'
};
const PAGE = 100;
const MAX_LINES = 2000;

let state = {};
let actionError = '';
let catalog = { items: [], types: {}, regions: {} };
let catalogVersion;
let itemsById = new Map();
let chests = [];
let shownItems = PAGE;
const leftOut = new Set();
const skippedKinds = new Set();
const fresh = new Set();
const tray = new Map();
const log = { lines: [], next: 0 };

async function api(path, body) {
  let response;
  try {
    response = await fetch(`/api/${path}`, body && { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) });
  } catch { throw new Error('The launcher does not answer. Run "silver-launcher ui" again.'); }
  const answer = await response.json().catch(() => ({}));
  if (!response.ok) throw new Error(answer.error ?? `The launcher answered with error ${response.status}.`);
  return answer;
}

function el(tag, props = {}, ...children) {
  const { data, ...rest } = props;
  const node = Object.assign(document.createElement(tag), rest);
  Object.assign(node.dataset, data);
  node.append(...children);
  return node;
}

const plural = (count, word) => `${count.toLocaleString('en')} ${word}${count === 1 ? '' : 's'}`;
const itemName = id => itemsById.get(id)?.name ?? `Item ${id}`;
const listed = grants => grants.map(grant => `${grant.count.toLocaleString('en')} × ${itemName(grant.id)}`).join(', ');
const district = block => catalog.regions[block] ?? `Map ${block}`;
const inWorld = () => Boolean(state.player?.inWorld);
const currentView = () => VIEWS.find(name => location.hash === `#/${name}`) ?? 'chests';

/** Runs an action once at a time and shows its result or its error next to the button. */
async function run(button, info, busyText, action) {
  if (button.dataset.busy) return;
  button.dataset.busy = '1';
  button.disabled = true;
  info.classList.remove('bad');
  info.textContent = busyText;
  try { info.textContent = await action() ?? ''; }
  catch (error) { info.classList.add('bad'); info.textContent = error.message; }
  delete button.dataset.busy;
  render();
}

/** The first click asks, the second one within five seconds confirms. */
function confirmed(button, question) {
  if (button.classList.contains('armed')) { disarm(button); return true; }
  button.dataset.label = button.textContent;
  button.textContent = question;
  button.classList.add('armed');
  setTimeout(disarm, 5000, button);
  return false;
}

function disarm(button) {
  if (!button.classList.contains('armed')) return;
  button.classList.remove('armed');
  button.textContent = button.dataset.label;
}

function render() {
  const view = currentView();
  for (const name of VIEWS) $(name).hidden = name !== view;
  for (const link of document.querySelectorAll('nav a'))
    link.ariaCurrent = link.hash === `#/${view}` ? 'page' : null;
  renderStatus();
  renderChests();
  $('give').disabled = !tray.size || !inWorld() || Boolean($('give').dataset.busy);
  $('give').textContent = tray.size ? `Give ${plural(tray.size, 'item')}` : 'Give items';
  if (tray.size && !inWorld()) $('give-info').textContent = 'Enter the world with your character first.';
  else if ($('give-info').textContent.startsWith('Enter the world')) $('give-info').textContent = '';
  for (const button of document.querySelectorAll('#backup-list button')) button.disabled = state.phase !== 'stopped';
  renderReset();
}

// Status

function renderStatus() {
  const parts = [...state.servers ?? [], { name: 'Game', running: state.client }].map(({ name, running }) => [name, running, running ? 'running' : 'off']);
  parts.push(['Player', inWorld(), inWorld() ? state.player.name || 'in the world' : 'not in the world']);
  $('servers').replaceChildren(...parts.map(([name, on, text]) =>
    el('li', { className: on ? 'on' : '' }, el('span', { textContent: name }), el('span', { textContent: text }))));
  if ($('message').textContent !== (state.message ?? '')) $('message').textContent = state.message ?? '';

  const problem = [actionError, state.error].filter(Boolean).join('\n');
  $('error').hidden = !problem;
  if ($('error').textContent !== problem) $('error').textContent = problem;

  const power = $('power');
  const label = { stopped: 'Start', starting: 'Starting', running: 'Stop', stopping: 'Stopping' }[state.phase] ?? 'Start';
  if (state.phase !== 'running') disarm(power);
  if (!power.classList.contains('armed')) power.textContent = label;
  power.className = state.phase === 'running' ? power.className.replace('primary', '') : 'primary';
  power.disabled = !['stopped', 'running'].includes(state.phase);
}

async function power() {
  if (state.phase === 'running' && !confirmed($('power'), 'Close the game?')) return;
  actionError = '';
  $('power').disabled = true;
  try { await (state.phase === 'running' ? api('stop', {}) : api('start', { log: $('log-client').checked })); }
  catch (error) { actionError = error.message; }
  await poll();
  render();
}
$('power').onclick = power;
$('chests-empty').querySelector('button').onclick = power;

// Chests

const isSelected = chest => chest.state === 'available' && chest.seal !== 'instance' && !skippedKinds.has(chest.kind) && !leftOut.has(chest.id);

const isSealed = chest => chest.state === 'sealed' || (chest.seal === 'instance' && chest.state !== 'collected');

function look(chest) {
  if (fresh.has(chest.id)) return 'fresh';
  if (chest.state === 'collected') return 'collected';
  if (isSealed(chest)) return 'sealed';
  return isSelected(chest) ? 'selected' : 'available';
}

function describe(chest) {
  const status = chest.state === 'collected' ? 'collected'
    : isSealed(chest) ? SEALS[chest.seal] ?? 'sealed'
    : isSelected(chest) ? 'will be collected' : 'left out';
  return `${KINDS[chest.kind] ?? 'Other'}, ${district(chest.block)}: ${status}. Position ${chest.x}, ${chest.y}, ${chest.z}. Id ${chest.id}`;
}

/** Rebuilds the floors only when the list of chests changes, so that focus and transitions survive updates. */
function buildFloors() {
  const groups = Map.groupBy(chests, chest => chest.seal === 'instance' ? 'Separate maps' : district(chest.block));
  const names = [...groups.keys()].sort((a, b) => (a === 'Separate maps') - (b === 'Separate maps') || a.localeCompare(b));
  $('floors').replaceChildren(...names.map(name => {
    const ids = new Set(groups.get(name).map(chest => chest.id));
    const box = el('input', { type: 'checkbox' });
    box.onchange = () => {
      for (const chest of chests) if (ids.has(chest.id) && chest.state === 'available') leftOut[box.checked ? 'delete' : 'add'](chest.id);
      renderChests();
    };
    const tiles = el('div', { className: 'tiles', role: 'group', ariaLabel: `Chests in ${name}` },
      ...groups.get(name).map((chest, index) => el('button', { type: 'button', className: 'tile', tabIndex: index ? -1 : 0, data: { id: chest.id, kind: chest.kind } })));
    const floor = el('section', { className: 'floor', data: { name } },
      el('header', {}, el('label', {}, box, el('h2', { textContent: name })), el('span')), tiles);
    floor.onpointerleave = () => {
      if (![...ids].some(id => fresh.has(id))) return;
      for (const id of ids) fresh.delete(id);
      renderChests();
    };
    return floor;
  }));

  const kinds = Object.keys(KINDS).filter(kind => chests.some(chest => chest.kind === kind));
  $('kinds').replaceChildren($('kinds').querySelector('legend'), ...kinds.map(kind => {
    const box = el('input', { type: 'checkbox', checked: !skippedKinds.has(kind) });
    box.onchange = () => { skippedKinds[box.checked ? 'delete' : 'add'](kind); renderChests(); };
    return el('label', { className: 'check' }, box, ['low', 'other'].includes(kind) ? '' : el('i', { className: 'mark', data: { kind } }), KINDS[kind]);
  }));
  $('reset-district').replaceChildren(el('option', { value: '', textContent: 'All districts' }),
    ...[...new Set(chests.map(chest => chest.block))].sort((a, b) => district(a).localeCompare(district(b)))
      .map(block => el('option', { value: block, textContent: district(block) })));
}

function renderChests() {
  const ready = chests.length > 0 && inWorld();
  for (const id of ['floors', 'legend', 'collect-bar', 'kinds', 'sealed-why']) $(id).hidden = !ready;
  $('chests-empty').hidden = ready;
  $('chests-empty').querySelector('button').hidden = state.phase !== 'stopped';
  $('chests-empty').querySelector('p').textContent = inWorld() ? 'Reading the chests of your character.'
    : state.phase === 'running' ? 'Enter the world with your character. The chests appear here as soon as you are in.'
    : state.phase === 'starting' ? 'The game is starting. Enter the world with your character to see the chests.'
    : state.phase === 'stopping' ? 'The game is stopping.'
    : 'Press Start, then enter the world with your character. The chests of every district appear here.';
  if (!ready) return;
  const sealed = chests.filter(isSealed);
  const reasons = Object.keys(SEALS).map(seal => [sealed.filter(chest => chest.seal === seal).length, SEALS[seal]]).filter(([count]) => count);
  $('sealed-why').textContent = sealed.length ? `${plural(sealed.length, 'chest')} will not be touched: ${reasons.map(([count, why]) => `${count} ${why}`).join(', ')}.` : '';

  const byId = new Map(chests.map(chest => [chest.id, chest]));
  for (const floor of $('floors').children) {
    const own = [];
    for (const tile of floor.querySelectorAll('.tile')) {
      const chest = byId.get(tile.dataset.id);
      own.push(chest);
      tile.dataset.look = look(chest);
      tile.ariaLabel = describe(chest);
      const selectable = chest.state === 'available' && chest.seal !== 'instance' && !skippedKinds.has(chest.kind);
      if (selectable) tile.ariaPressed = String(isSelected(chest));
      else tile.removeAttribute('aria-pressed');
    }
    const open = own.filter(chest => chest.state === 'available' && chest.seal !== 'instance' && !skippedKinds.has(chest.kind));
    const selected = open.filter(isSelected).length;
    const box = floor.querySelector('input');
    box.disabled = !open.length;
    box.checked = selected > 0 && selected === open.length;
    box.indeterminate = selected > 0 && selected < open.length;
    floor.querySelector('header span').textContent = `${own.filter(chest => chest.state === 'collected').length} of ${own.length} collected${own.some(isSealed) ? `, ${own.filter(isSealed).length} sealed` : ''}`;
  }
  if (!$('chest-info').textContent) $('chest-info').textContent = 'Point at a tile to see the chest. Click it to leave it out.';
  const count = chests.filter(isSelected).length;
  $('collect').textContent = count ? `Collect ${plural(count, 'chest')}` : 'Nothing to collect';
  $('collect').disabled = !count || Boolean($('collect').dataset.busy);
}

async function loadChests() {
  const previous = chests;
  chests = (await api('chests')).chests;
  if (previous.length !== chests.length || previous.some((chest, index) => chest.id !== chests[index].id)) buildFloors();
}

const tileChest = event => {
  const id = event.target.closest?.('.tile')?.dataset.id;
  return id && chests.find(chest => chest.id === id);
};
$('floors').addEventListener('click', event => {
  const chest = tileChest(event);
  if (!chest || chest.state !== 'available' || chest.seal === 'instance') return;
  leftOut[leftOut.has(chest.id) ? 'delete' : 'add'](chest.id);
  renderChests();
  $('chest-info').textContent = describe(chest);
});
for (const type of ['pointerover', 'focusin']) $('floors').addEventListener(type, event => {
  const chest = tileChest(event);
  if (chest) $('chest-info').textContent = describe(chest);
});
$('floors').addEventListener('keydown', event => {
  const step = { ArrowRight: 1, ArrowDown: 1, ArrowLeft: -1, ArrowUp: -1 }[event.key];
  if (!step || !event.target.matches('.tile')) return;
  const tiles = [...event.target.parentElement.children];
  const next = tiles[tiles.indexOf(event.target) + step];
  if (!next) return;
  event.preventDefault();
  event.target.tabIndex = -1;
  next.tabIndex = 0;
  next.focus();
});

$('collect').onclick = () => run($('collect'), $('chest-result'), 'Collecting. This can take a moment.', async () => {
  const { collected, skipped, rewards } = await api('chests/collect', { ids: chests.filter(isSelected).map(chest => chest.id) });
  collected.forEach((id, index) => {
    fresh.add(id);
    document.querySelector(`.tile[data-id="${CSS.escape(id)}"]`)?.style.setProperty('--wait', `${Math.min(index * 3, 600)}ms`);
  });
  await loadChests();
  setTimeout(() => { for (const tile of document.querySelectorAll('.tile')) tile.style.removeProperty('--wait'); }, 1000);
  const reasons = Object.entries(Object.groupBy(skipped, chest => chest.reason)).map(([reason, list]) => `${list.length} skipped: ${reason}`);
  return [`Collected ${plural(collected.length, 'chest')}.`, ...reasons, rewards.length ? `You got ${listed(rewards)}.` : ''].filter(Boolean).join(' ');
});

// Items

function matchingItems() {
  const text = $('item-search').value.trim().toLowerCase();
  const type = $('item-type').value;
  return catalog.items.filter(item => (item.name || catalog.warning || $('item-unnamed').checked || (text && String(item.id) === text))
    && (!type || String(item.type) === type)
    && (!text || item.name?.toLowerCase().includes(text) || String(item.id).startsWith(text)));
}

function renderItems() {
  const found = matchingItems();
  $('item-count').textContent = (catalog.warning ? `${catalog.warning} ` : '') + (found.length ? plural(found.length, 'item')
    : catalog.items.length ? 'No item matches. Try a shorter part of the name, or another type.' : 'Reading the item names from the game files.');
  $('item-list').replaceChildren(...found.slice(0, shownItems).map(item => {
    const add = el('button', { type: 'button', textContent: 'Add', ariaLabel: `Add ${itemName(item.id)}` });
    add.onclick = () => { tray.set(item.id, tray.get(item.id) ?? 1); renderTray(); };
    return el('li', { title: item.desc ?? '' }, add, el('span', { className: 'what' }, itemName(item.id),
      el('small', { textContent: `${catalog.types[item.type] ?? 'Other'}, rarity ${item.rare}, id ${item.id}` })));
  }));
  $('item-more').hidden = found.length <= shownItems;
}

function renderTray() {
  $('tray-empty').hidden = tray.size > 0;
  $('tray-list').replaceChildren(...[...tray].map(([id, count]) => {
    const amount = el('input', { type: 'number', min: 1, max: itemsById.get(id)?.limit || 99999999, value: count, required: true, ariaLabel: `Amount of ${itemName(id)}` });
    amount.oninput = () => tray.set(id, amount.valueAsNumber);
    const remove = el('button', { type: 'button', textContent: 'Remove', ariaLabel: `Remove ${itemName(id)}` });
    remove.onclick = () => { tray.delete(id); renderTray(); };
    return el('li', {}, el('span', { className: 'what', textContent: itemName(id) }), amount, remove);
  }));
  render();
}

const refilter = () => { shownItems = PAGE; renderItems(); };
$('item-search').oninput = refilter;
$('item-type').onchange = refilter;
$('item-unnamed').onchange = refilter;
$('item-more').onclick = () => { shownItems += PAGE; renderItems(); };
$('tray').onsubmit = event => {
  event.preventDefault();
  run($('give'), $('give-info'), 'Sending.', async () => {
    const { granted, mailed } = await api('items', { items: [...tray].map(([id, count]) => ({ id, count })) });
    tray.clear();
    renderTray();
    return [granted.length ? `You got ${listed(granted)}.` : '', mailed.length ? `Your bag is full, so look in your mail for ${listed(mailed)}.` : ''].filter(Boolean).join(' ');
  });
};

async function loadCatalog() {
  catalog = await api('catalog');
  itemsById = new Map(catalog.items.map(item => [item.id, item]));
  const used = [...new Set(catalog.items.map(item => item.type))];
  // Several types can share one name in the game, so the id keeps them apart.
  const label = type => {
    const name = catalog.types[type] ?? 'Other';
    return used.filter(other => (catalog.types[other] ?? 'Other') === name).length > 1 ? `${name} (${type})` : name;
  };
  $('item-type').replaceChildren(el('option', { value: '', textContent: 'All types' }),
    ...used.map(type => el('option', { value: type, textContent: label(type) })).sort((a, b) => a.textContent.localeCompare(b.textContent)));
  renderItems();
  renderTray();
  if (chests.length) buildFloors();
}

// Logs

const isWarning = level => /^(WRN|WARN)/i.test(level ?? '');
const isError = level => /^(ERR|FTL|CRT|CRI|FAIL|FATAL)/i.test(level ?? '');

function logRow(line) {
  return el('div', { className: isError(line.level) ? 'fail' : isWarning(line.level) ? 'warn' : '' },
    el('span', { textContent: line.time ?? '' }), el('span', { textContent: line.level ?? '' }), el('b', { textContent: line.text }));
}

function logMatches(line) {
  const text = $('log-search').value.trim().toLowerCase();
  return (!text || line.text.toLowerCase().includes(text)) && (!$('log-errors').checked || isWarning(line.level) || isError(line.level));
}

function showLog(added) {
  const box = $('log-lines');
  if (added) box.append(...added.filter(logMatches).map(logRow));
  else box.replaceChildren(...log.lines.filter(logMatches).map(logRow));
  while (box.childElementCount > MAX_LINES) box.firstChild.remove();
  $('log-empty').textContent = box.childElementCount ? '' : log.lines.length ? 'No line matches the filter.' : 'This log is empty. ' + ($('log-source').value === 'client' ? 'Turn on "Record the client log" before you press Start.' : 'It fills up when the server runs.');
  if ($('log-follow').checked) box.scrollTop = box.scrollHeight;
}

async function loadLog() {
  const source = $('log-source').value;
  const answer = await api(`logs?source=${source}&after=${log.next}`);
  if (source !== $('log-source').value) return;
  // A new run starts the file again.
  const restarted = answer.next < log.next;
  if (restarted) log.lines = [];
  log.next = answer.next;
  log.lines = log.lines.concat(answer.lines).slice(-MAX_LINES);
  if (restarted || !log.lines.length) showLog();
  else if (answer.lines.length) showLog(answer.lines);
}

$('log-source').onchange = () => { log.lines = []; log.next = 0; showLog(); poll(); };
$('log-search').oninput = () => showLog();
$('log-errors').onchange = () => showLog();
$('log-follow').onchange = () => showLog([]);
$('log-lines').onscroll = ({ target }) => { $('log-follow').checked = target.scrollHeight - target.scrollTop - target.clientHeight < 8; };

// Advanced

async function loadBackups() {
  const { backups } = await api('backups');
  $('backup-list').replaceChildren(...backups.map(backup => {
    const restore = el('button', { type: 'button', textContent: 'Restore', disabled: state.phase !== 'stopped' });
    restore.onclick = () => confirmed(restore, 'Replace the current save?') && run(restore, $('backup-info'), 'Restoring.', async () => {
      await api('backups/restore', { name: backup.name });
      await loadBackups();
      return 'Restored. The save you had before is the newest backup in the list.';
    });
    return el('li', {}, el('span', { className: 'what' }, new Date(backup.created).toLocaleString(),
      el('small', { textContent: `${(backup.bytes / 1048576).toFixed(1)} MB` })), restore);
  }));
}

$('backup').onclick = () => run($('backup'), $('backup-info'), 'Creating the backup.', async () => {
  await api('backups', {});
  await loadBackups();
  $('backup').disabled = false;
  return 'Backup created.';
});

const resettable = () => chests.filter(chest => chest.state === 'collected' && (!$('reset-district').value || chest.block === $('reset-district').value));

function renderReset() {
  if ($('reset').dataset.busy) return;
  $('backup').disabled = Boolean($('backup').dataset.busy) || ['starting', 'stopping'].includes(state.phase);
  $('reset-district').disabled = !inWorld();
  const count = inWorld() ? resettable().length : 0;
  $('reset').disabled = !count;
  if ($('reset').classList.contains('armed')) return;
  $('reset').textContent = !inWorld() ? 'Enter the world first' : count ? `Reset ${plural(count, 'chest')}` : 'No collected chests';
}

$('reset-district').onchange = () => { disarm($('reset')); renderReset(); };
$('reset').onclick = () => confirmed($('reset'), 'Close them again?') && run($('reset'), $('reset-info'), 'Resetting.', async () => {
  const { reset } = await api('chests/reset', { ids: resettable().map(chest => chest.id) });
  for (const id of reset) fresh.delete(id);
  await loadChests();
  return `${plural(reset.length, 'chest')} closed again.`;
});

// Updates

let polls = 0;
let polling = false;
async function poll() {
  if (polling) return;
  polling = true;
  try {
    const wasInWorld = inWorld();
    state = await api('state');
    if (catalogVersion !== state.contentVersion || (!catalog.items.length && polls % 10 === 0)) {
      catalogVersion = state.contentVersion;
      await loadCatalog();
    }
    const view = currentView();
    // Chests opened in the game show up here within a few seconds.
    if (inWorld() && (!wasInWorld || !chests.length || (view === 'chests' && polls % 5 === 0)) && !$('collect').dataset.busy) await loadChests();
    if (view === 'logs') await loadLog();
  } catch (error) { state = { ...state, error: error.message }; }
  polls++;
  polling = false;
  render();
}

function openView() {
  render();
  if (currentView() === 'advanced') loadBackups().catch(error => { $('backup-info').textContent = error.message; });
  poll();
}
window.onhashchange = () => { scrollTo(0, 0); openView(); };
openView();
setInterval(poll, 1000);
