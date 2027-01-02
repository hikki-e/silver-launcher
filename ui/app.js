import { HINTS } from './hints.js';

const $ = id => document.getElementById(id);
const VIEWS = ['chests', 'collectables', 'missions', 'items', 'logs', 'advanced'];
const KINDS = { low: 'Small', mid: 'Medium', high: 'Large', mailbox: 'Mailbox', sky: 'Sky chest', safe: 'Safe', other: 'Other' };
const SEALS = {
  quest: 'sealed by a Mini Enigma or quest', patrol: 'sealed until its patrol is defeated',
  lock: 'behind a lock to pick', instance: 'on a separate map outside the city'
};
const PAGE = 100;
const MAX_LINES = 2000;

let state = {};
let actionError = '';
let catalog = { items: [], types: {}, regions: {}, missions: [], gossip: {} };
let catalogVersion;
let itemsById = new Map();
let chests = [];
let shownItems = PAGE;
const leftOut = new Set();
const skippedKinds = new Set();
const fresh = new Set();
let pinned; // the chest that was clicked or focused last
const tray = new Map();
const log = { lines: [], next: 0 };

async function api(path, body) {
  let response;
  try {
    response = await fetch(`/api/${path}`, body && { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) });
  } catch { throw new Error('The launcher does not answer. Open silver-launcher.exe again.'); }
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
const skippedReasons = skipped => Object.entries(Object.groupBy(skipped, one => one.reason)).map(([reason, list]) => `${list.length} skipped: ${reason}`);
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
  renderThings();
  renderMissions();
  $('give').disabled = !tray.size || !inWorld() || Boolean($('give').dataset.busy);
  $('give').textContent = tray.size ? `Give ${plural(tray.size, 'item')}` : 'Give items';
  if (tray.size && !inWorld()) $('give-info').textContent = 'Enter the world with your character first.';
  else if ($('give-info').textContent.startsWith('Enter the world')) $('give-info').textContent = '';
  for (const button of document.querySelectorAll('#backup-list button')) button.disabled = state.phase !== 'stopped';
  $('rebuild').disabled = Boolean($('rebuild').dataset.busy) || state.phase !== 'stopped';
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
  power.disabled = !['stopped', 'running'].includes(state.phase) || Boolean($('rebuild').dataset.busy);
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
  $('chest-travel').hidden = !byId.has(pinned) || byId.get(pinned).seal === 'instance';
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
  if (!chest) return;
  pin(chest);
  if (chest.state !== 'available' || chest.seal === 'instance') return;
  leftOut[leftOut.has(chest.id) ? 'delete' : 'add'](chest.id);
  renderChests();
  $('chest-info').textContent = describe(chest);
});
$('floors').addEventListener('pointerover', event => {
  const chest = tileChest(event);
  if (chest) $('chest-info').textContent = describe(chest);
});
// The pinned chest comes back on the way to the button that goes there.
$('floors').addEventListener('pointerleave', () => {
  const chest = chests.find(chest => chest.id === pinned);
  if (chest) $('chest-info').textContent = describe(chest);
});
$('floors').addEventListener('focusin', event => {
  const chest = tileChest(event);
  if (chest) pin(chest);
});
function pin(chest) {
  if (pinned) document.querySelector(`.tile[data-id="${CSS.escape(pinned)}"]`)?.classList.remove('pinned');
  pinned = chest.id;
  document.querySelector(`.tile[data-id="${CSS.escape(pinned)}"]`)?.classList.add('pinned');
  $('chest-info').textContent = describe(chest);
  $('chest-travel').hidden = chest.seal === 'instance';
}
$('chest-travel').onclick = () => {
  const chest = chests.find(chest => chest.id === pinned);
  if (chest) travel(chest.block, chest, `${KINDS[chest.kind] ?? 'Other'}, ${district(chest.block)}`);
};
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
  return [`Collected ${plural(collected.length, 'chest')}.`, ...skippedReasons(skipped), rewards.length ? `You got ${listed(rewards)}.` : ''].filter(Boolean).join(' ');
});

// Travel

let travelEnds;
/** Arms a destination. The game only moves the player when it asks for a new position itself, which its Unstuck button does. */
async function travel(map, { x, y, z }, name) {
  const box = $('travel');
  const text = box.querySelector('p');
  clearTimeout(travelEnds);
  try {
    const { seconds } = await api('travel', { map, x, y, z });
    text.textContent = `Destination: ${name}. In the game, open the main menu and choose Unstuck within ${Math.round(seconds / 60)} minutes. Stand still until you are moved.`;
    box.classList.remove('error');
    travelEnds = setTimeout(() => { box.hidden = true; }, seconds * 1000);
  } catch (error) {
    text.textContent = error.message;
    box.classList.add('error');
  }
  box.hidden = false;
}
$('travel').querySelector('button').onclick = () => { $('travel').hidden = true; };

function travelButton(map, place, name) {
  const button = el('button', { type: 'button', className: 'go', textContent: 'Go there', ariaLabel: `Go to ${name}`, disabled: !inWorld() });
  button.onclick = () => travel(map, place, name);
  return button;
}

/** The last answer stays in this browser, so the lists can also be read while the game is off. */
function remembered(key) {
  try { return JSON.parse(localStorage.getItem(key)) ?? undefined; } catch { return undefined; }
}
async function refresh(key) {
  const answer = { ...await api(key), at: Date.now() };
  localStorage.setItem(key, JSON.stringify(answer));
  return answer;
}
const age = answer => inWorld() ? '' : answer ? `As of ${new Date(answer.at).toLocaleString()}. Enter the world to update this. ` : 'Press Start and enter the world to see your progress here. ';

/** Builds a list again only if something in it changed, so that open details and focus survive updates. */
function redraw(box, key, build) {
  if (box.dataset.key === key) return;
  box.dataset.key = key;
  box.replaceChildren(...build());
}

function group(title, note, rows) {
  return el('section', {}, el('header', {}, el('h2', { textContent: title }), el('span', { textContent: note })), el('ul', { className: 'rows cells' }, ...rows));
}

function options(select, first, entries) {
  const value = select.value;
  select.replaceChildren(el('option', { value: '', textContent: first }), ...entries.map(([value, textContent]) => el('option', { value, textContent })));
  select.value = value;
  if (select.selectedIndex < 0) select.value = '';
}

// Collectables

const THINGS = { artwork: 'Artworks', record: 'Records', writing: 'Writings', keepsake: 'Keepsakes', package: 'Lost packages', gossip: 'Streetside Gossip', gift: 'Gifts from passers-by' };
let things = remembered('collectables');
const skippedThingKinds = new Set();
const leftThings = new Set();
const thingName = thing => thing.kind === 'package' ? 'Lost package' : thing.kind === 'gossip' ? catalog.gossip[thing.id.slice(1)] ?? 'Notice' : itemName(thing.item);

/** Empty until the names are there. */
const knownThings = () => catalog.items.length ? things?.collectables ?? [] : [];

function shownThings() {
  const text = $('thing-search').value.trim().toLowerCase();
  return knownThings().filter(thing => !skippedThingKinds.has(thing.kind)
    && (!$('thing-district').value || thing.block === $('thing-district').value)
    && ($('thing-done').checked || thing.state !== 'collected')
    && (!text || `${thingName(thing)} ${district(thing.block)}`.toLowerCase().includes(text)));
}

function thingFilters() {
  const list = things?.collectables ?? [];
  $('thing-kinds').replaceChildren($('thing-kinds').querySelector('legend'), ...Object.entries(THINGS).map(([kind, title]) => {
    const box = el('input', { type: 'checkbox', checked: !skippedThingKinds.has(kind) });
    box.onchange = () => { skippedThingKinds[box.checked ? 'delete' : 'add'](kind); renderThings(); };
    return el('label', { className: 'check' }, box, title, el('span', { className: 'quiet', data: { kind } }));
  }));
  options($('thing-district'), 'All districts', [...new Set(list.map(thing => thing.block))].map(block => [block, district(block)]).sort((a, b) => a[1].localeCompare(b[1])));
}

const selectedThings = () => shownThings().filter(thing => thing.state === 'available' && !leftThings.has(thing.id));

async function collectThings(ids) {
  const { collected, skipped, rewards } = await api('collectables/collect', { ids });
  await loadThings();
  return [`Collected ${plural(collected.length, 'thing')}.`, ...skippedReasons(skipped), rewards.length ? `You got ${listed(rewards)}.` : ''].filter(Boolean).join(' ');
}

/** The checkbox of a kind follows the ones of its rows. */
function thingChoices() {
  for (const section of $('thing-list').children) {
    const boxes = [...section.querySelectorAll('li input')];
    const picked = boxes.filter(box => box.checked).length;
    const all = section.querySelector('header input');
    all.disabled = !boxes.length;
    all.checked = picked > 0 && picked === boxes.length;
    all.indeterminate = picked > 0 && picked < boxes.length;
  }
  const count = selectedThings().length;
  $('thing-collect').textContent = !inWorld() ? 'Enter the world first' : count ? `Collect ${plural(count, 'thing')}` : 'Nothing to collect';
  $('thing-collect').disabled = !inWorld() || !count || Boolean($('thing-collect').dataset.busy);
}

function thingRow(thing) {
  const name = thingName(thing);
  const status = { collected: ', collected', sealed: thing.id[0] === 'q' ? ', visit the district first' : ', part of a quest' }[thing.state] ?? '';
  const what = el('span', { className: 'what' }, name, el('small', { textContent: district(thing.block) + status }));
  const plate = el('i', { className: 'tile', data: { look: thing.state === 'sealed' ? 'sealed' : 'collected' } });
  if (thing.state === 'collected') return el('li', {}, plate, what);
  const go = travelButton(thing.block, thing, name);
  if (thing.state === 'sealed') return el('li', {}, plate, what, go);
  const box = el('input', { type: 'checkbox', checked: !leftThings.has(thing.id) });
  box.onchange = () => { leftThings[box.checked ? 'delete' : 'add'](thing.id); thingChoices(); };
  const collect = el('button', { type: 'button', textContent: 'Collect', ariaLabel: `Collect ${name}`, disabled: !inWorld() });
  collect.onclick = () => run(collect, $('thing-info'), 'Collecting.', () => collectThings([thing.id])).finally(() => { collect.disabled = !inWorld(); });
  return el('li', {}, el('label', { className: 'pick' }, box, what), go, collect);
}

function renderThings() {
  if ($('collectables').hidden) return;
  const all = knownThings();
  const shown = shownThings();
  const collected = list => `${list.filter(thing => thing.state === 'collected').length} of ${list.length}`;
  $('thing-note').textContent = age(things) + (all.length ? `${collected(all)} collected. ` : '') + (all.length && !shown.length ? 'Nothing matches. Change the filters.' : '');
  redraw($('thing-list'), JSON.stringify([inWorld(), catalogVersion, catalog.items.length, shown.map(thing => [thing.id, thing.state])]), () =>
    Object.entries(THINGS).filter(([kind]) => shown.some(thing => thing.kind === kind)).map(([kind, title]) => {
      const section = group(title, `${collected(all.filter(thing => thing.kind === kind))} collected`, shown.filter(thing => thing.kind === kind).map(thingRow));
      const every = el('input', { type: 'checkbox' });
      every.onchange = () => {
        const on = every.checked; // each click below updates this checkbox too
        for (const box of section.querySelectorAll('li input')) if (box.checked !== on) box.click();
      };
      const heading = section.querySelector('h2');
      heading.replaceWith(el('label', {}, every, heading.cloneNode(true)));
      return section;
    }));
  for (const count of $('thing-kinds').querySelectorAll('span')) count.textContent = collected(all.filter(thing => thing.kind === count.dataset.kind));
  $('thing-kinds').hidden = $('thing-bar').hidden = !all.length;
  thingChoices();
}

async function loadThings() {
  const before = things?.collectables.length;
  things = await refresh('collectables');
  if (before !== things.collectables.length || $('thing-district').options.length < 2) thingFilters();
}
for (const id of ['thing-search', 'thing-district', 'thing-done']) $(id).oninput = renderThings;
$('thing-collect').onclick = () => run($('thing-collect'), $('thing-info'), 'Collecting. This can take a moment.', () => collectThings(selectedThings().map(thing => thing.id)));

// Missions

const STATES = { available: 'Available now', active: 'In progress', locked: 'Locked', finished: 'Finished', unknown: 'Not known yet' };
const LOOKS = { available: 'selected', active: 'fresh', locked: 'sealed', finished: 'collected', unknown: 'available' };
const FIRST = ['Major Cases', 'Untold Cases', 'City Errands', 'Old Tales', 'Private Requests']; // the rest follows in the order of the game files
const HUNT = 3; // the type of the missions that the bounty board offers
const EASY_TO_MISS = 'hints';
let progress = remembered('missions');
const openMissions = new Set();

const missionKey = (type, id) => `${type}/${id}`;
const hintOf = mission => mission.rows.map(row => mission.type === 1 && HINTS.get(row)).find(Boolean);

/** The state of every mission, from the finished and running quest rows of the save. */
function missionStates() {
  if (!progress) return catalog.missions.map(mission => ({ mission, state: 'unknown' }));
  const finished = new Set(progress.finished.map(([type, id]) => missionKey(type, id)));
  const ready = new Set(progress.ready.map(([type, id]) => missionKey(type, id)));
  const active = new Map(progress.active.map(row => [missionKey(row.type, row.id), row]));
  const endings = new Set(progress.trueEndings);
  const level = state.player?.level ?? 0;
  const done = mission => mission.done[mission.any ? 'some' : 'every'](id => finished.has(missionKey(mission.type, id)));
  const byRow = new Map(catalog.missions.flatMap(mission => mission.rows.map(row => [missionKey(mission.type, row), mission])));
  return catalog.missions.map(mission => {
    const running = mission.rows.map(id => active.get(missionKey(mission.type, id))).find(Boolean);
    const begun = mission.rows.some(id => finished.has(missionKey(mission.type, id)));
    // City encounters run from the moment they appear on the map, so only their second step means that they were begun.
    const state = done(mission) ? 'finished' : running ? mission.type === 2 && running.step === 0 ? 'available' : 'active'
      : mission.rows.some(id => ready.has(missionKey(mission.type, id))) ? 'available' : begun ? 'active' : 'locked';
    const needs = state !== 'locked' ? [] : [
      ...new Set(mission.needs.filter(([type, id]) => !finished.has(missionKey(type, id))).map(([type, id]) => [byRow.get(missionKey(type, id)), id])
        // Some missions open only after one of the endings, which is the true one.
        .filter(([other]) => other && other !== mission).map(([other, id]) => other.any && other.done.includes(id) ? `get the true ending of ${other.name}` : `finish ${other.name}`)),
      ...mission.level > level ? [`reach level ${mission.level}`] : []
    ];
    return { mission, state, running, needs, otherEnding: mission.any && state === 'finished' && !mission.rows.some(id => endings.has(id)) };
  });
}

function missionRow({ mission, state, running, needs = [], otherEnding }) {
  const hint = hintOf(mission);
  const key = missionKey(mission.type, mission.id);
  const place = mission.area ?? (mission.map ? district(mission.map) : '');
  const label = mission.type !== HUNT ? STATES[state] : { available: 'On the board now', locked: 'Not on the board now' }[state] ?? STATES[state];
  const status = label + (state === 'active' && running?.steps > 1 ? `, step ${running.step + 1} of ${running.steps}` : '')
    + (otherEnding ? ', true ending still open' : '') + (needs.length ? `: ${needs.join(' and ')}` : '');
  const more = [
    mission.desc,
    hint && `How to start: ${hint.start}`,
    hint?.during && `Played during ${hint.during}.`,
    hint?.story && `Opens after the story scene "${hint.story}".`,
    state === 'locked' && !mission.known && !hint && 'The game data does not say what opens this one.'
  ].filter(Boolean).map(textContent => el('p', { textContent }));
  if (hint?.ending) more.push(el('details', {}, el('summary', { textContent: 'True ending (spoiler)' }), el('p', { textContent: hint.ending })));
  const name = el('span', { textContent: mission.name });
  const small = el('small', { textContent: [status, place].filter(Boolean).join('. ') });
  const what = more.length ? el('details', { className: 'what', open: openMissions.has(key) }, el('summary', {}, name, small), ...more) : el('div', { className: 'what' }, name, small);
  what.ontoggle = event => { if (event.target === what) openMissions[what.open ? 'add' : 'delete'](key); };
  return el('li', {}, el('i', { className: 'tile', data: { look: LOOKS[state] } }), what,
    ...mission.map && (mission.type === HUNT ? ['active'] : ['available', 'active', 'unknown']).includes(state) ? [travelButton(mission.map, mission, mission.name)] : []);
}

function renderMissions() {
  if ($('missions').hidden) return;
  const all = missionStates();
  const text = $('mission-search').value.trim().toLowerCase();
  const type = $('mission-type').value;
  const wanted = $('mission-state').value;
  let shown = all.filter(({ mission, state }) => (!type || (type === EASY_TO_MISS ? hintOf(mission) : mission.category === type))
    && (!wanted || state === 'unknown' || (wanted === 'open' ? state !== 'finished' : state === wanted))
    && (!text || `${mission.name} ${mission.area ?? ''}`.toLowerCase().includes(text)));
  if (type === EASY_TO_MISS) {
    const order = [...HINTS.keys()];
    const rank = ({ mission }) => Math.min(...mission.rows.map(row => order.indexOf(row)).filter(index => index >= 0));
    shown = shown.sort((a, b) => rank(a) - rank(b));
  }
  const finished = all.filter(({ state }) => state === 'finished').length;
  $('mission-note').textContent = age(progress) + (!all.length ? catalog.warning ?? 'Reading the missions from the game files.'
    : (progress ? `${finished} of ${all.length} finished. ` : '') + (shown.length ? '' : 'No mission matches. Change the filters.'));
  redraw($('mission-list'), JSON.stringify([inWorld(), type, catalogVersion, shown.map(row => [row.mission.type, row.mission.id, row.state, row.running?.step, row.needs, row.otherEnding])]), () => {
    if (type === EASY_TO_MISS) return shown.length ? [group('Easy to miss', 'in unlock order, from fan guides', shown.map(missionRow))] : [];
    return [...Map.groupBy(shown, row => row.mission.category)].map(([category, rows]) => {
      const own = all.filter(row => row.mission.category === category);
      return group(category, progress ? `${own.filter(row => row.state === 'finished').length} of ${own.length} finished` : plural(own.length, 'mission'), rows.map(missionRow));
    });
  });
}

function missionFilters() {
  const rank = ({ category }) => FIRST.includes(category) ? FIRST.indexOf(category) : FIRST.length;
  catalog.missions.sort((a, b) => rank(a) - rank(b));
  options($('mission-type'), 'All types', [[EASY_TO_MISS, 'Easy to miss'], ...[...new Set(catalog.missions.map(mission => mission.category))].map(name => [name, name])]);
}
for (const id of ['mission-search', 'mission-type', 'mission-state']) $(id).oninput = renderMissions;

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
  thingFilters();
  missionFilters();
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

$('rebuild').onclick = () => run($('rebuild'), $('rebuild-info'), 'Building. This can take a few minutes.', async () => {
  await api('rebuild', {});
  return 'Built. Press Start to use the new server.';
});

// Updates

let polls = 0;
let polling = false;
let opened = true; // a view was opened, so its data loads at once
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
    if (inWorld() && view === 'collectables' && (!wasInWorld || opened || polls % 5 === 0) && !$('thing-collect').dataset.busy) await loadThings();
    if (inWorld() && view === 'missions' && (!wasInWorld || opened || polls % 5 === 0)) progress = await refresh('missions');
    opened = false;
    if (view === 'logs') await loadLog();
  } catch (error) { state = { ...state, error: error.message }; }
  polls++;
  polling = false;
  render();
}

function openView() {
  opened = true;
  render();
  if (currentView() === 'advanced') loadBackups().catch(error => { $('backup-info').textContent = error.message; });
  poll();
}
window.onhashchange = () => { scrollTo(0, 0); openView(); };
openView();
setInterval(poll, 1000);
