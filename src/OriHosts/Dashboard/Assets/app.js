// The orihosts dashboard: one page, no dependencies. Everything it shows comes from /api on this machine.

const main = document.getElementById('main');
const live = document.getElementById('live');
const toast = document.getElementById('toast');
const panel = document.getElementById('panel');

let state = null;        // the latest picture from /api/events
const filters = { hosts: '', catalog: '', ports: '' };   // what is typed in each page's search
let leave = () => {};    // ends whatever the current page keeps open (a log stream)
let toastTimer = 0;
let focusFilter = false; // '/' was pressed on a page without a search: focus the catalog's once it is drawn
const busy = new Set();  // actions under way, by key, so a redraw keeps their buttons waiting
const opened = new Set(); // activity lines whose log lines are shown, by time and text, so a redraw keeps them open

// ---- icons ---------------------------------------------------------------------------------------------------

const ICONS = {
  hosts: '<rect x="3" y="4" width="18" height="7" rx="2"/><rect x="3" y="13" width="18" height="7" rx="2"/><path d="M7 7.5h.01M7 16.5h.01"/>',
  catalog: '<path d="M12 3 3 7.5l9 4.5 9-4.5z"/><path d="m3 12 9 4.5 9-4.5"/><path d="m3 16.5 9 4.5 9-4.5"/>',
  ports: '<path d="M9 2v6M15 2v6"/><path d="M6 8h12v3a6 6 0 0 1-12 0z"/><path d="M12 17v5"/>',
  doctor: '<path d="M3 12h4l3-8 4 16 3-8h4"/>',
  config: '<path d="M4 6h9M17 6h3M4 12h3M11 12h9M4 18h11M19 18h1"/><circle cx="15" cy="6" r="2"/><circle cx="9" cy="12" r="2"/><circle cx="17" cy="18" r="2"/>',
  system: '<rect x="3" y="4" width="18" height="12" rx="2"/><path d="M8 20h8M12 16v4"/>',
  light: '<circle cx="12" cy="12" r="4"/><path d="M12 2v2M12 20v2M4.9 4.9l1.4 1.4M17.7 17.7l1.4 1.4M2 12h2M20 12h2M4.9 19.1l1.4-1.4M17.7 6.3l1.4-1.4"/>',
  dark: '<path d="M20 14.5A8 8 0 0 1 9.5 4a8 8 0 1 0 10.5 10.5z"/>',
  empty: '<path d="M3 13h5l1.5 3h5l1.5-3h5"/><path d="M5.5 5h13L21 13v6H3v-6z"/>',
  search: '<circle cx="11" cy="11" r="7"/><path d="m20 20-4-4"/>',
  back: '<path d="M15 6l-6 6 6 6"/>',
  offline: '<path d="M2 8.5a15 15 0 0 1 5-3M22 8.5A15 15 0 0 0 11 4.6M5.5 12.2a10 10 0 0 1 3.3-2M18.5 12.2a10 10 0 0 0-3-1.9M9 15.8a5 5 0 0 1 6 0M12 19.5h.01M3 3l18 18"/>',
  alert: '<path d="M12 3 2 20h20z"/><path d="M12 10v4M12 17h.01"/>',
  copy: '<rect x="9" y="9" width="11" height="11" rx="2"/><path d="M5 15V5a2 2 0 0 1 2-2h8"/>',
  folder: '<path d="M3 7a2 2 0 0 1 2-2h4l2 2h8a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z"/>',
  file: '<path d="M14 3H7a2 2 0 0 0-2 2v14a2 2 0 0 0 2 2h10a2 2 0 0 0 2-2V8z"/><path d="M14 3v5h5"/>',
  options: '<path d="M4 6h9M17 6h3M4 12h3M11 12h9M4 18h11M19 18h1"/><circle cx="15" cy="6" r="2"/><circle cx="9" cy="12" r="2"/><circle cx="17" cy="18" r="2"/>',
  docs: '<path d="M4 5.5A2.5 2.5 0 0 1 6.5 3H20v15H6.5A2.5 2.5 0 0 0 4 20.5z"/><path d="M4 20.5A2.5 2.5 0 0 0 6.5 23H20v-5"/>',
  external: '<path d="M7 17 17 7M9 7h8v8"/>',
  help: '<circle cx="12" cy="12" r="9"/><path d="M9.6 9.3a2.5 2.5 0 0 1 4.8.9c0 1.7-2.4 2.2-2.4 3.6M12 17h.01"/>',
};

function icon(name) {
  const template = document.createElement('template');
  template.innerHTML = `<svg class="icon" viewBox="0 0 24 24" aria-hidden="true">${ICONS[name]}</svg>`;
  return template.content.firstChild;
}

// ---- small helpers -------------------------------------------------------------------------------------------

function h(tag, attrs, ...children) {
  const el = document.createElement(tag);
  for (const [name, value] of Object.entries(attrs ?? {})) {
    if (value === null || value === undefined || value === false) continue;
    if (name === 'class') el.className = value;
    else if (name.startsWith('on')) el.addEventListener(name.slice(2), value);
    else if (value === true) el.setAttribute(name, '');
    else el.setAttribute(name, value);
  }
  for (const child of children.flat(Infinity)) {
    if (child === null || child === undefined || child === false) continue;
    el.append(child instanceof Node ? child : String(child));
  }
  return el;
}

const dash = () => h('span', { class: 'dash', 'aria-label': 'none' }, '–');
const badge = (text, tone, title) => h('span', { class: tone ? `badge ${tone}` : 'badge', title }, text);
const upper = (text) => text ? text[0].toUpperCase() + text.slice(1) : text;

/** Text with the commands it names ('orihosts tidy', 'dotnet …') set as code, so they stand out and copy cleanly. */
function rich(text) {
  return String(text).split(/'((?:orihosts|dotnet) [^']+)'/g).map((part, i) => i % 2 ? h('code', null, part) : part);
}

const plural = (count, one, many) => `${count} ${count === 1 ? one : many}`;

/** A search box that keeps its text per page and its focus across redraws. */
function search(page, placeholder, label) {
  return h('input', {
    id: 'filter', type: 'search', placeholder: `${placeholder} (press /)`, 'aria-label': label, value: filters[page],
    title: 'Press / to search, Esc to clear',
    oninput: (event) => { filters[page] = event.target.value; render(); },
    onkeydown: (event) => { if (event.key === 'Escape') { filters[page] = ''; event.target.value = ''; render(); } },
  });
}

const matches = (wanted, ...values) => !wanted || values.some((v) => v !== null && v !== undefined && String(v).toLowerCase().includes(wanted));

function empty(iconName, title, sentence) {
  return h('div', { class: 'panel' }, h('div', { class: 'empty' }, icon(iconName), h('strong', null, title), h('span', null, typeof sentence === 'string' ? rich(sentence) : sentence)));
}

function say(message, isError = false) {
  toast.replaceChildren(
    h('span', null, rich(message)),
    h('button', { 'aria-label': 'Close', title: 'Close', onclick: () => { toast.hidden = true; } }, '×'));
  toast.className = isError ? 'toast error' : 'toast';
  toast.hidden = false;
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => { toast.hidden = true; }, isError ? 10000 : 4500);
}

/** A failure the page can explain: what happened, in words, and what to do about it. */
class Trouble extends Error {
  constructor(kind, title, message) {
    super(message);
    this.kind = kind;
    this.title = title;
  }
}

const OFFLINE = () => new Trouble('offline', "Can't reach orihosts",
  "The dashboard stopped running, so this page can't load or change anything. Run 'orihosts dashboard' again and open the link it prints.");
const SIGNED_OUT = () => new Trouble('signed-out', 'This page is signed out',
  "Each run of the dashboard has its own sign-in link, and this page holds an older one. Open the link 'orihosts dashboard' printed.");

/** fetch, with the two failures every call shares turned into words: the dashboard is gone, or this page is from an earlier run. */
async function call(path, options) {
  let response;
  try {
    response = await fetch(path, options);
  } catch {
    throw OFFLINE();
  }
  if (response.status === 401) throw SIGNED_OUT();
  return response;
}

async function get(path) {
  const response = await call(path, { headers: { Accept: 'application/json' } });
  const text = await response.text();
  let body;
  try { body = JSON.parse(text); } catch { body = { error: text || response.statusText }; }
  if (!response.ok) throw new Trouble('refused', "Couldn't load this page", body.error ?? response.statusText);
  return body;
}

async function post(path, body = {}) {
  const response = await call(path, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json', 'X-OriHosts': '1' },
    body: JSON.stringify(body),
  });
  const text = await response.text();
  let answer = {};
  try { answer = JSON.parse(text); } catch { answer = { error: text }; }
  if (!response.ok) throw new Error(answer.error ?? response.statusText);
  return answer;
}

/** Runs an action: its button waits (across redraws), the answer is said, a refusal is shown as one. */
async function act(key, work) {
  if (busy.has(key)) return;
  busy.add(key);
  render();
  try {
    const answer = await work();
    if (answer?.message) say(answer.message);
  } catch (error) {
    say(error.message, true);
  } finally {
    busy.delete(key);
    render();
  }
}

/** A button for an action; while the action runs it shows that it waits. */
function button({ key, label, tone, disabled, title, run, iconName }) {
  const waiting = key && busy.has(key);
  return h('button', {
    class: tone,
    disabled: disabled || waiting,
    'aria-busy': waiting ? 'true' : null,
    title,
    onclick: run,
  }, iconName && !waiting && icon(iconName), label);
}

/** A small question mark that explains, on hover or focus, what the control beside it does. */
function help(label, text) {
  const id = `tip-${Math.random().toString(36).slice(2)}`;
  return h('span', { class: 'help' },
    h('button', { type: 'button', class: 'help-button', 'aria-label': label, 'aria-describedby': id }, icon('help')),
    h('span', { class: 'tip', role: 'tooltip', id }, rich(text)));
}

function span(from) {
  if (!from) return '';
  let seconds = Math.max(0, Math.floor((Date.now() - new Date(from).getTime()) / 1000));
  const days = Math.floor(seconds / 86400); seconds -= days * 86400;
  const hours = Math.floor(seconds / 3600); seconds -= hours * 3600;
  const minutes = Math.floor(seconds / 60); seconds -= minutes * 60;
  if (days) return `${days}d ${hours}h`;
  if (hours) return `${hours}h ${minutes}m`;
  if (minutes) return `${minutes}m ${seconds}s`;
  return `${seconds}s`;
}

// One way to show a moment everywhere: the person's own date order, with AM and PM.
const timeFormat = new Intl.DateTimeFormat(undefined, { hour: 'numeric', minute: '2-digit', second: '2-digit', hour12: true });
const momentFormat = new Intl.DateTimeFormat(undefined, {
  year: 'numeric', month: 'short', day: 'numeric', hour: 'numeric', minute: '2-digit', second: '2-digit', hour12: true,
});
const clock = (at) => timeFormat.format(new Date(at));
const moment = (at) => momentFormat.format(new Date(at));

const TONES = { up: 'ok', running: 'ok', slow: 'warn', 'no answer': 'warn', error: 'bad', waiting: 'warn', 'build failed': 'bad' };

// A host started with no app yet (pending): what its status means, as the badge's tip.
const PENDING = {
  building: 'Started; no app runs yet. It is building.',
  'build failed': "dotnet watch couldn't build it and waits for a fix. Its log shows the errors.",
  waiting: 'The app ended. dotnet watch waits for a file to change before it starts it again.',
};

function statusOf(host) {
  const text = host.status === 'up' || host.status === 'error'
    ? `${host.health?.code ?? upper(host.status)}${host.health?.ms != null ? ` · ${host.health.ms} ms` : ''}`
    : upper(host.status);
  const shown = badge(text, TONES[host.status], host.health?.error ?? PENDING[host.status]);
  return host.lastBuildFailed ? [shown, ' ', badge('Last Change Did Not Build', 'bad', 'The app runs the code from before the change.')] : shown;
}

function isLocal(url) {
  try {
    const { protocol, hostname } = new URL(url);
    return (protocol === 'http:' || protocol === 'https:') && (hostname === 'localhost' || hostname === '127.0.0.1' || hostname === '[::1]' || hostname.endsWith('.localhost'));
  } catch {
    return false;
  }
}

function address(host) {
  if (!host.url) return host.ports?.length ? h('span', { class: 'mono' }, host.ports.join(', ')) : dash();
  const text = host.url.replace(/\/$/, '');
  // A launch profile can name any address; only one on this machine becomes a link.
  return isLocal(host.url) ? h('a', { href: host.url, target: '_blank', rel: 'noreferrer' }, text) : h('span', { class: 'mono', title: 'Not an address on this machine, so not a link' }, text);
}

function hostBadges(host) {
  const list = [
    host.protected && badge('Protected', 'guard'),
    host.exposed && badge('Exposed', 'warn', 'Listens on every network interface, not only localhost.'),
  ].filter(Boolean);
  return list.length ? h('span', { class: 'badges' }, list) : null;
}

// ---- side panel: confirmations open here, never in a pop-up ----------------------------------------------------

function ask({ title, text, verb, tone = 'primary', body = null }) {
  return new Promise((resolve) => {
    const back = document.activeElement;
    const scrim = h('div', { class: 'scrim' });
    const close = (answer) => {
      panel.hidden = true;
      panel.replaceChildren();
      scrim.remove();
      document.removeEventListener('keydown', onKey);
      back?.focus?.();
      resolve(answer);
    };
    const onKey = (event) => { if (event.key === 'Escape') close(false); };
    scrim.addEventListener('click', () => close(false));
    document.addEventListener('keydown', onKey);
    const yes = h('button', { class: tone, onclick: () => close(true) }, verb);
    panel.replaceChildren(...[
      h('h2', { id: 'panel-title' }, title),
      text && h('p', null, text),
      body,
      h('div', { class: 'actions' }, yes, h('button', { onclick: () => close(false) }, 'Cancel')),
    ].filter(Boolean));
    document.body.append(scrim);
    panel.hidden = false;
    yes.focus();
  });
}

/** For a protected host: null when the dashboard may not touch it, else whether the person confirmed. */
async function forceFor(name, isProtected, verb) {
  if (!isProtected) return false;
  if (!state?.allowForce) return null;
  const confirmed = await ask({
    title: `${verb} protected host ${name}?`,
    text: `${name} is protected: orihosts leaves it alone unless you say otherwise. ${verb} it anyway?`,
    verb,
    tone: verb === 'Stop' ? 'danger' : 'primary',
  });
  return confirmed ? true : undefined;
}

const LOCKED = 'Protected: the dashboard leaves it alone unless dashboard.allowForce is set in the user config.';

function hostActions(host, { endNow = false, main = false } = {}) {
  const locked = host.protected && !state?.allowForce;
  const run = (verb, path, tone, { now = false, title } = {}) => button({
    key: `${verb}:${host.pid}`,
    label: verb,
    tone,
    disabled: locked,
    title: locked ? LOCKED : title ?? `${verb} ${host.name}`,
    run: async () => {
      const force = await forceFor(host.name, host.protected, now ? 'Stop' : verb);
      if (force === undefined || force === null) return;
      if (now && !host.protected && !await ask({
        title: `End ${host.name} now?`,
        text: 'It is not asked to finish first: requests under way are cut off and nothing is saved on the way out. Stop asks it to finish, and ends it only if it has not after a grace period.',
        verb: 'End now',
        tone: 'danger',
      })) return;
      act(`${verb}:${host.pid}`, () => post(path, { force, now, name: host.name }));
    },
  });
  return h('div', { class: 'actions' },
    run('Restart', `/api/hosts/${host.pid}/restart`, main ? 'primary' : undefined),
    run('Stop', `/api/hosts/${host.pid}/stop`, 'danger', { title: `Ask ${host.name} to finish, then end it` }),
    endNow && run('End now', `/api/hosts/${host.pid}/stop`, 'danger-quiet', { now: true, title: `End ${host.name} at once, without asking it to finish` }));
}

function startAction(item) {
  if (item.running) return badge('Running', 'ok');
  const locked = item.protected && !state?.allowForce;
  const key = `Start:${item.project}`;
  const start = async (options = {}) => {
    const force = await forceFor(item.name, item.protected, 'Start');
    if (force === undefined || force === null) return;
    act(key, () => post('/api/hosts/start', { name: item.project, force, ...options }));
  };
  return h('div', { class: 'actions end' },
    button({ key, label: 'Start', tone: 'primary', disabled: locked, title: locked ? LOCKED : `Start ${item.name}`, run: () => start() }),
    button({
      iconName: 'options', label: h('span', { class: 'sr' }, 'Start with options'), tone: 'icon', disabled: locked || busy.has(key),
      title: locked ? LOCKED : 'Start with a launch profile, or watching for changes',
      run: async () => {
        const choice = await startOptions(item);
        if (choice) start(choice);
      },
    }));
}

/** The side panel that asks how to start: which launch profile, and whether to watch for changes. */
async function startOptions(item) {
  const name = `profile-${Math.random().toString(36).slice(2)}`;
  const radios = item.profiles.map((profile, i) => h('input', { type: 'radio', name, value: profile, checked: i === 0 }));
  const watch = h('input', { type: 'checkbox' });
  const confirmed = await ask({
    title: `Start ${item.name}`,
    verb: 'Start',
    body: h('div', { class: 'form' },
      radios.length
        ? h('fieldset', null, h('legend', null, 'Launch profile'),
          radios.map((radio) => h('label', { class: 'choice' }, radio, h('span', null, radio.value))))
        : h('p', null, 'This project has no launch profiles: it starts with its defaults.'),
      h('fieldset', null, h('legend', null, 'Changes'),
        h('label', { class: 'choice' }, watch, h('span', null, 'Watch for changes',
          h('small', null, 'Runs it with ', h('code', null, 'dotnet watch'), ', which rebuilds and restarts it as you save.'))))),
  });
  if (!confirmed) return null;
  return { profile: radios.find((r) => r.checked)?.value ?? null, watch: watch.checked };
}

function table(headings, rows) {
  return h('div', { class: 'panel' }, h('table', null,
    h('thead', null, h('tr', null, headings.map(([text, cls]) => h('th', { class: cls, scope: 'col' }, text)))),
    h('tbody', null, rows)));
}

const stat = (label, value, tone) => h('div', { class: tone ? `stat ${tone}` : 'stat' },
  h('div', { class: 'label' }, label), h('div', { class: 'value' }, value));

// ---- pages ---------------------------------------------------------------------------------------------------

function hostsPage() {
  if (!state) return [h('h1', null, 'Hosts'), h('p', { class: 'lead' }, 'Looking at this machine…')];
  const hosts = state.hosts;
  const wanted = filters.hosts.trim().toLowerCase();
  const shown = hosts.filter((x) => matches(wanted, x.name, x.pid, x.url, ...(x.ports ?? [])));
  const healthy = hosts.filter((x) => x.status === 'up' || x.status === 'running').length;
  const attention = hosts.filter((x) => TONES[x.status] === 'warn' || TONES[x.status] === 'bad').length;
  const memory = hosts.reduce((sum, x) => sum + (x.memoryMb ?? 0), 0);

  const rows = shown.map((host) => h('tr', { class: host.protected ? 'guarded' : null },
    h('td', null, h('a', { class: 'name', href: `#/host/${host.pid}` }, host.name), hostBadges(host)),
    h('td', { class: 'num mono' }, host.pid),
    h('td', null, statusOf(host)),
    h('td', null, address(host)),
    h('td', { class: 'num' }, span(host.started) || dash()),
    h('td', { class: 'num' }, `${host.memoryMb} MB`),
    h('td', { class: 'muted' }, host.kind, host.profile ? ` · ${host.profile}` : '', host.launcher === 'dotnet watch' ? ' · watch' : ''),
    h('td', { class: 'end' }, hostActions(host))));

  const repos = state.repos.map((repo) => {
    const targets = [['All Hosts', []], ...Object.keys(repo.groups).map((group) => [group, [group]])];
    const key = (verb, label) => `${verb}:${repo.file}:${label}`;
    return h('div', { class: 'repo' },
      h('div', null,
        h('div', { class: 'file' }, icon('file'), repo.file),
        repo.problems.length
          ? repo.problems.map((problem) => h('div', { class: 'problem' }, problem))
          : h('ul', { class: 'chips', 'aria-label': 'Hosts' }, repo.hosts.map((name) => h('li', null, name)))),
      repo.hosts.length > 0 && h('div', { class: 'targets' }, targets.map(([label, list]) => h('div', { class: 'target' },
        h('span', { class: 'label' }, label),
        button({
          key: key('Up', label), label: 'Up', tone: 'primary', title: `Start ${label === 'All Hosts' ? 'every host' : label} in dependency order`,
          run: () => act(key('Up', label), () => post('/api/repos/up', { file: repo.file, targets: list })),
        }),
        button({
          key: key('Down', label), label: 'Down', tone: 'danger', title: `Stop ${label === 'All Hosts' ? 'every host' : label}`,
          run: () => act(key('Down', label), () => post('/api/repos/down', { file: repo.file, targets: list })),
        }),
        button({
          key: key('Build', label), label: 'Build', tone: 'soft', title: `Build ${label === 'All Hosts' ? 'every host' : label} with dotnet build; the result shows under Activity`,
          run: () => act(key('Build', label), () => post('/api/repos/build', { file: repo.file, targets: list })),
        })))));
  });

  const activity = [...state.activity].reverse().slice(0, 12).map((line) =>
    h('li', null, h('time', { datetime: line.at, title: moment(line.at) }, clock(line.at)), activityText(line)));

  const stoppable = hosts.filter((x) => !x.protected);
  const kept = hosts.length - stoppable.length;
  const stopAll = button({
    key: 'stop-all', label: 'Stop all', tone: 'danger', disabled: stoppable.length === 0,
    title: stoppable.length ? 'Stop every running host; protected hosts are kept' : 'No host to stop',
    run: async () => {
      if (!await ask({
        title: `Stop ${plural(stoppable.length, 'host', 'hosts')}?`,
        text: `Each is asked to finish, then ended.${kept ? ` ${plural(kept, 'protected host is', 'protected hosts are')} kept.` : ''}`,
        body: h('ul', { class: 'chips' }, stoppable.map((x) => h('li', null, x.name))),
        verb: 'Stop all',
        tone: 'danger',
      })) return;
      act('stop-all', () => post('/api/hosts/stop-all', {}));
    },
  });

  return [
    h('div', { class: 'head' },
      h('div', null,
        h('h1', null, 'Hosts'),
        h('p', { class: 'lead' }, 'The .NET apps running on this machine, refreshed as they change.')),
      h('div', { class: 'actions' }, hosts.length > 0 && search('hosts', 'Filter by name, PID or port', 'Filter hosts'), stopAll)),
    h('div', { class: 'stats' },
      stat('Running', hosts.length),
      stat('Healthy', healthy, hosts.length && healthy === hosts.length ? 'ok' : null),
      stat('Need Attention', attention, attention ? 'warn' : null),
      stat('Memory', `${memory.toLocaleString()} MB`)),
    hosts.length && !shown.length
      ? empty('search', 'No matching hosts', `No running host's name, PID or port holds “${filters.hosts.trim()}”.`)
      : hosts.length
        ? table([['Name'], ['PID', 'num'], ['Health'], ['Address'], ['Uptime', 'num'], ['Memory', 'num'], ['Kind'], ['']], rows)
        : empty('empty', 'Nothing is running', ['Start a project from the ', h('a', { href: '#/catalog' }, 'catalog'), ', or a repository below.']),
    repos.length > 0 && h('h2', null, 'Repositories', h('span', { class: 'hint' }, 'with an orihosts.json')),
    repos.length > 0 && h('div', { class: 'panel' }, repos),
    activity.length > 0 && h('h2', null, 'Activity'),
    activity.length > 0 && h('div', { class: 'panel' }, h('ul', { class: 'activity' }, activity)),
  ];
}

/** An activity line; one about a host that did not start can open to the last lines of the log that says why. */
function activityText(line) {
  const text = h('span', { class: line.level }, rich(line.message));
  if (!line.lines?.length) return h('div', { class: 'what' }, text);
  const key = `${line.at}|${line.message}`;
  return h('div', { class: 'what' }, text,
    h('details', {
      open: opened.has(key),
      ontoggle: (event) => { if (event.target.open) opened.add(key); else opened.delete(key); },
    },
    h('summary', null, 'Show the log'),
    line.log && h('div', { class: 'file' }, icon('file'), line.log),
    h('pre', { class: 'log short' }, line.lines.join('\n'))));
}

function catalogPage() {
  if (!state) return [h('h1', null, 'Catalog'), h('p', { class: 'lead' }, 'Reading the catalog…')];
  const wanted = filters.catalog.trim().toLowerCase();
  const items = state.catalog.filter((item) => matches(wanted, item.name, item.project));
  const rows = items.map((item) => h('tr', null,
    h('td', null, h('a', { class: 'name', href: `#/project/${encodeURIComponent(item.project)}` }, item.name),
      (item.protected || item.key) && h('span', { class: 'badges' },
        item.protected && badge('Protected', 'guard'),
        item.key && badge('orihosts.json', null, item.repoFile))),
    h('td', { class: 'muted' }, item.framework || dash()),
    h('td', { class: 'mono' }, item.ports.length ? item.ports.join(', ') : dash()),
    h('td', null, item.profiles.length ? h('ul', { class: 'chips' }, item.profiles.map((p) => h('li', null, p))) : dash()),
    h('td', { class: 'mono wrap muted' }, item.project),
    h('td', { class: 'end' }, startAction(item))));

  return [
    h('div', { class: 'head' },
      h('div', null,
        h('h1', null, 'Catalog'),
        h('p', { class: 'lead' }, `${state.catalog.length} projects can be started`, state.scannedAt ? `, scanned ${span(state.scannedAt)} ago` : '', '.')),
      h('div', { class: 'actions' },
        search('catalog', 'Filter by name or path', 'Filter projects'),
        button({ key: 'scan', label: 'Scan again', tone: 'primary', run: () => act('scan', () => post('/api/catalog/scan')) }))),
    items.length
      ? table([['Name'], ['Framework'], ['Ports'], ['Profiles'], ['Project'], ['']], rows)
      : wanted
        ? empty('search', 'No matching projects', `No project's name or path holds “${filters.catalog.trim()}”.`)
        : empty('catalog', 'No projects yet', "Add the folders that hold your repositories with 'orihosts init --global', then scan again."),
  ];
}

function hostPage(pid) {
  const host = state?.hosts.find((candidate) => String(candidate.pid) === pid);
  const back = h('a', { class: 'back', href: '#/hosts' }, icon('back'), 'Hosts');
  if (!host) {
    return [back, h('h1', null, `PID ${pid}`),
      state ? empty('empty', 'No longer running', 'That host has stopped. Its captured output stays in its log file.') : h('p', { class: 'lead' }, 'Looking…')];
  }

  // The output keeps its element across redraws, so the stream and what was read stay; only its scroll place needs putting back.
  const log = document.getElementById('log') ?? h('pre', { id: 'log', class: 'log', tabindex: '0', 'aria-label': 'Output', 'data-name': '' });
  if (log.dataset.name !== host.name || log.dataset.source !== logSource) followLog(log, host.name, logSource);
  const top = log.scrollTop;
  const atEnd = log.scrollHeight - log.scrollTop - log.clientHeight < 40;
  requestAnimationFrame(() => { log.scrollTop = atEnd ? log.scrollHeight : top; });

  const fact = (name, value) => [h('dt', null, name), h('dd', null, value === null || value === undefined || value === '' ? dash() : value)];
  return [
    back,
    h('div', { class: 'head' },
      h('div', null, h('h1', null, host.name, ' ', hostBadges(host)), h('p', { class: 'lead' }, statusOf(host))),
      hostActions(host, { endNow: true, main: true })),
    h('div', { class: 'panel pad' }, h('dl', { class: 'facts' },
      fact('Address', address(host)),
      fact('PID', h('span', { class: 'badge' }, host.pid)),
      fact('Kind', [host.kind, host.profile ? ` · profile ${host.profile}` : '']),
      fact('Started', host.started && `${moment(host.started)} (${span(host.started)} ago)`),
      fact('Started By', host.launcherPid ? `${host.launcher} (PID ${host.launcherPid})` : host.launcher),
      fact('Resources', `${host.memoryMb} MB · ${host.threads} threads`),
      fact('Project', host.project && h('span', { class: 'mono' }, host.project)),
      fact('Runs', host.app && h('span', { class: 'mono' }, host.app)),
      fact('Command Line', host.commandLine && h('span', { class: 'mono' }, host.commandLine)))),
    h('div', { class: 'log-head' },
      h('h2', null, 'Output'),
      logSources.length > 1 && h('div', { class: 'seg', role: 'group', 'aria-label': 'Which log' },
        logSources.map((source) => h('button', {
          type: 'button', 'aria-pressed': String(source === logSource), title: SOURCES[source][1],
          onclick: () => { logSource = source; render(); },
        }, SOURCES[source][0]))),
      button({
        label: 'Copy', iconName: 'copy', title: 'Copy the output shown',
        run: () => navigator.clipboard.writeText(log.textContent).then(() => say('Output copied.'), () => say('The browser did not allow copying.', true)),
      })),
    h('div', { class: 'panel' }, log),
  ];
}

// Which of a host's logs the host page shows: what start captured, its error stream, or the app's own newest log.
const SOURCES = {
  output: ['Output', 'What the host wrote, as orihosts captured it'],
  errors: ['Errors', 'Only what the host wrote to its error stream'],
  app: ['App log', "The app's own newest log file"],
};
let logSource = 'output';
let logSources = [];

async function projectPage(arg) {
  const path = decodeURIComponent(arg ?? '');
  const back = h('a', { class: 'back', href: '#/catalog' }, icon('back'), 'Catalog');
  const project = await get(`/api/projects?project=${encodeURIComponent(path)}`);
  const item = state?.catalog.find((x) => x.project === project.project);
  const fact = (name, value) => [h('dt', null, name), h('dd', null, value === null || value === undefined || value === '' || value?.length === 0 ? dash() : value)];
  const running = project.runningPids.map((pid) => h('a', { href: `#/host/${pid}` }, `PID ${pid}`));
  const git = project.git;
  return [
    back,
    h('div', { class: 'head' },
      h('div', null,
        h('h1', null, project.name, ' ', h('span', { class: 'badges' },
          project.protected && badge('Protected', 'guard'),
          project.key && badge('orihosts.json', null, project.repoFile))),
        h('p', { class: 'lead' }, running.length ? ['Running: ', running.flatMap((link, i) => i ? [', ', link] : [link]), '.'] : 'Not running.')),
      item && h('div', { class: 'actions' }, startAction(item))),
    h('div', { class: 'panel pad' }, h('dl', { class: 'facts' },
      fact('Project', h('span', { class: 'mono' }, project.project)),
      fact('Framework', project.framework),
      fact('Repository', h('span', { class: 'mono' }, project.repo)),
      fact('Branch', git && [git.branch, ' ', git.changes ? badge(`${plural(git.changes, 'change', 'changes')} not committed`, 'warn') : badge('Clean', 'ok')]),
      fact('Last Commit', git?.last),
      fact('Ports', project.ports.length ? h('span', { class: 'mono' }, project.ports.join(', ')) : null),
      fact('orihosts.json', project.key && [h('span', { class: 'mono' }, project.repoFile), ` · host ${project.key}`]),
      fact('Databases', project.databases.length ? project.databases.map((d) => h('div', null, `${d.database} (${d.provider ?? 'unknown provider'}, tenant ${d.tenant})`)) : null))),
    h('h2', null, 'Launch Profiles'),
    project.profiles.length
      ? table([['Name'], ['Addresses'], ['Environment']], project.profiles.map((p) => h('tr', null,
        h('td', null, h('span', { class: 'name' }, p.name)),
        h('td', null, p.urls.length ? p.urls.flatMap((u, i) => [i ? ', ' : '', h('span', { class: 'mono' }, u)]) : dash()),
        h('td', { class: 'muted' }, p.environment ?? dash()))))
      : empty('options', 'No launch profiles', 'It starts with its defaults.'),
    h('h2', null, 'Logs'),
    project.logs.length
      ? table([['File'], ['Kind'], ['Written', 'num']], project.logs.map((l) => h('tr', null,
        h('td', { class: 'mono wrap' }, l.path),
        h('td', { class: 'muted' }, SOURCES[l.source]?.[0] ?? l.source),
        h('td', { class: 'num', title: moment(l.lastWrite) }, `${span(l.lastWrite)} ago`))))
      : empty('file', 'No logs yet', "Start it from here or with 'orihosts start' and its output is kept."),
  ];
}

function followLog(log, name, source = 'output') {
  leave();
  if (log.dataset.name !== name) { logSource = source = 'output'; logSources = []; }
  log.dataset.name = name;
  log.dataset.source = source;
  log.textContent = '';
  const add = (line) => {
    const atEnd = log.scrollHeight - log.scrollTop - log.clientHeight < 40;
    log.append(line + '\n');
    if (atEnd) log.scrollTop = log.scrollHeight;
  };
  let stream = null;
  get(`/api/logs?name=${encodeURIComponent(name)}&source=${source}&tail=400`).then((answer) => {
    const known = (answer.sources ?? []).filter((x) => SOURCES[x]);
    if (known.join() !== logSources.join()) { logSources = known; render(); }
    if (!answer.file) {
      log.textContent = "No captured output: this host was not started by orihosts. 'orihosts start' captures it.";
      return;
    }
    log.textContent = answer.lines.join('\n') + (answer.lines.length ? '\n' : '');
    log.scrollTop = log.scrollHeight;
    stream = new EventSource(`/api/logs/stream?name=${encodeURIComponent(name)}&source=${source}`);
    stream.addEventListener('line', (event) => add(JSON.parse(event.data)));
  }).catch((error) => { log.textContent = error.message; });
  leave = () => { stream?.close(); leave = () => {}; };
}

const SEVERITY = { Ok: ['OK', 'ok'], Warning: ['Warning', 'warn'], Problem: ['Problem', 'bad'] };

async function doctorPage() {
  const findings = await get('/api/doctor');
  const bySection = Map.groupBy ? Map.groupBy(findings, (f) => f.section) : findings.reduce((map, f) => map.set(f.section, [...(map.get(f.section) ?? []), f]), new Map());
  const count = (severity) => findings.filter((f) => f.severity === severity).length;
  const problems = count('Problem');
  const warnings = count('Warning');
  return [
    h('div', { class: 'head' },
      h('div', null, h('h1', null, 'Doctor'),
        h('p', { class: 'lead' }, problems ? 'Problems found: they are listed first in each section.' : warnings ? 'Some things to look at.' : 'All is well.',
          ' ', h('span', { class: 'when' }, `Last checked at ${clock(Date.now())}.`))),
      h('div', { class: 'actions' },
        h('span', { class: 'with-help' }, tidyButton(), help('What Tidy does', TIDY_HELP)),
        button({ label: 'Check again', tone: 'primary', title: 'Look at the hosts, ports and tools again; the catalog is scanned from the Catalog page', run: () => render() }))),
    h('div', { class: 'stats' },
      stat('Checks Passed', count('Ok'), 'ok'),
      stat('Warnings', warnings, warnings ? 'warn' : null),
      stat('Problems', problems, problems ? 'bad' : null)),
    ...[...bySection].flatMap(([section, list]) => [
      h('h2', null, section),
      h('div', { class: 'panel' }, [...list]
        .sort((a, b) => Object.keys(SEVERITY).indexOf(b.severity) - Object.keys(SEVERITY).indexOf(a.severity))
        .map((f) => h('div', { class: 'finding' },
          badge(...(SEVERITY[f.severity] ?? [f.severity])),
          h('span', { class: 'text' }, rich(f.message)),
          fixFor(f)))),
    ]),
  ];
}

const TIDY_HELP = "Shuts down the idle build servers (MSBuild nodes, the compiler server and the Razor server), which hold memory and can lock files in bin and obj, and forgets the hosts orihosts started that are gone. It refuses while a build runs. The same as 'orihosts tidy'.";

const tidyButton = () => button({
  key: 'tidy', label: 'Tidy', title: 'Shut down idle build servers and forget hosts that are gone, as orihosts tidy does',
  run: () => act('tidy', () => post('/api/tidy')),
});

/** The button that does what a finding suggests, where the dashboard can do it. */
function fixFor(finding) {
  if (finding.severity === 'Ok') return null;
  if (finding.message.includes("'orihosts tidy'")) return tidyButton();
  if (finding.message.includes("'orihosts scan'")) return button({ key: 'scan', label: 'Scan again', run: () => act('scan', () => post('/api/catalog/scan')) });
  return null;
}

let portsScope = 'dotnet';   // the ports page shows .NET's listeners unless asked for all

async function portsPage() {
  const [listeners, free] = await Promise.all([get('/api/ports'), get('/api/ports/free')]);
  const wanted = filters.ports.trim().toLowerCase();
  const dotNet = listeners.filter((l) => l.dotNet);
  const scoped = portsScope === 'dotnet' ? dotNet : listeners;
  const shown = scoped.filter((l) => matches(wanted, l.port, l.pid, l.process, l.host, l.address));
  const scopes = [['dotnet', '.NET', `${dotNet.length}`, 'Hosts, dotnet itself and other .NET apps'], ['all', 'All', `${listeners.length}`, 'Every process that listens on a TCP port']];
  const block = free[0];
  const rows = shown.map((l) => h('tr', null,
    h('td', { class: 'num mono' }, l.port),
    h('td', null, h('span', { class: 'mono' }, l.address), l.exposed && h('span', { class: 'badges' }, badge('Every Interface', 'warn'))),
    h('td', { class: 'num mono' }, l.pid),
    h('td', null, l.process),
    h('td', null, l.host ? h('a', { class: 'name', href: `#/host/${l.pid}` }, l.host) : dash())));
  return [
    h('div', { class: 'head' },
      h('div', null, h('h1', null, 'Ports'), h('p', { class: 'lead' },
        `${plural(listeners.length, 'port is', 'ports are')} listened on, ${dotNet.length} of them by .NET.`)),
      h('div', { class: 'actions' },
        listeners.length > 0 && h('div', { class: 'seg', role: 'group', 'aria-label': 'Which processes' },
          scopes.map(([scope, label, count, title]) => h('button', {
            type: 'button', 'aria-pressed': String(scope === portsScope), title,
            onclick: () => { portsScope = scope; render(); },
          }, label, h('span', { class: 'seg-count' }, count)))),
        listeners.length > 0 && search('ports', 'Filter by port, PID or process', 'Filter ports'),
        button({ label: 'Refresh', tone: 'primary', run: () => render() }))),
    block && h('div', { class: 'panel pad free' },
      h('div', null,
        h('div', { class: 'label' }, 'Next Free Ports'),
        h('div', { class: 'value mono' }, `${block.first}–${block.last}`),
        h('div', { class: 'muted' }, 'Free on this machine and claimed by no project: for a new project’s launch profile.')),
      h('div', { class: 'copyable' },
        h('code', null, `"applicationUrl": "${block.applicationUrl}"`),
        button({
          label: 'Copy', iconName: 'copy', title: 'Copy the applicationUrl line',
          run: () => navigator.clipboard.writeText(`"applicationUrl": "${block.applicationUrl}"`).then(() => say('Copied.'), () => say('The browser did not allow copying.', true)),
        }))),
    !listeners.length
      ? empty('ports', 'Nothing listens', 'No process listens on a TCP port right now.')
      : shown.length
        ? table([['Port', 'num'], ['Address'], ['PID', 'num'], ['Process'], ['Host']], rows)
        : !scoped.length
          ? empty('ports', 'No .NET process listens', ['No host, dotnet or other .NET app listens on a TCP port right now. ',
            h('a', { href: '#/ports', onclick: (event) => { event.preventDefault(); portsScope = 'all'; render(); } }, 'Show all processes'), '.'])
          : empty('search', 'No matching ports', `No port, PID or process holds “${filters.ports.trim()}”.`),
  ];
}

/** The folder a file is in, by name: a repository's, for its orihosts.json. */
const folderOf = (path) => path.split(/[\\/]/).slice(-2, -1)[0] || path;

async function configPage() {
  const config = await get('/api/config');
  const file = (f) => [
    h('h2', { class: 'path' }, f.file, f.text && !f.problems.length && badge('Valid', 'ok', 'Read without a problem, as orihosts config validate would')),
    f.problems.length > 0 && h('div', { class: 'panel' }, f.problems.map((p) => h('div', { class: 'finding' }, badge('Problem', 'bad'), h('span', { class: 'text' }, rich(p))))),
    f.text
      ? h('div', { class: 'panel' }, h('pre', { class: 'code' }, f.text))
      : f.problems.length === 0 && empty('file', 'Not written yet', "'orihosts init --global' writes it with your roots and the defaults."),
  ];
  const files = [config.user, ...config.repos];
  const id = (i) => `config-file-${i}`;
  const jump = files.length > 1 && h('label', { class: 'jump' },
    h('span', null, 'Go to'),
    h('select', {
      'aria-label': 'Go to a config file',
      onchange: (event) => {
        const target = document.getElementById(event.target.value);
        event.target.value = '';
        target?.scrollIntoView({ behavior: 'smooth', block: 'start' });
        target?.focus({ preventScroll: true });
      },
    },
    h('option', { value: '' }, 'Choose a file…'),
    files.map((f, i) => h('option', { value: id(i), title: f.file }, i === 0 ? 'User config' : folderOf(f.file)))));
  const section = (f, i) => {
    const [heading, ...rest] = file(f);
    heading.id = id(i);
    heading.tabIndex = -1;
    return [heading, ...rest];
  };
  return [
    h('div', { class: 'head' },
      h('div', null,
        h('h1', null, 'Config'),
        h('p', { class: 'lead' }, 'The settings in effect, read-only. Values that look like secrets are masked.')),
      jump && h('div', { class: 'actions' }, jump)),
    ...section({ ...config.user, text: config.user.exists || config.user.problems.length ? config.user.text : null }, 0),
    ...config.repos.flatMap((f, i) => section(f, i + 1)),
  ];
}

// ---- theme ---------------------------------------------------------------------------------------------------

const THEMES = [['system', 'Follow the System Theme'], ['light', 'Light Theme'], ['dark', 'Dark Theme']];

function drawThemes() {
  const current = document.documentElement.dataset.theme ?? 'system';
  document.getElementById('theme').replaceChildren(...THEMES.map(([name, label]) => h('button', {
    type: 'button', title: label, 'aria-label': label, 'aria-pressed': String(name === current),
    onclick: () => {
      if (name === 'system') delete document.documentElement.dataset.theme;
      else document.documentElement.dataset.theme = name;
      try {
        if (name === 'system') localStorage.removeItem('orihosts.theme');
        else localStorage.setItem('orihosts.theme', name);
      } catch { /* storage is off: the choice lasts for this page */ }
      drawThemes();
    },
  }, icon(name))));
}

// ---- routing and live updates --------------------------------------------------------------------------------

const routes = { hosts: hostsPage, catalog: catalogPage, host: hostPage, project: projectPage, doctor: doctorPage, ports: portsPage, config: configPage };
const parents = { host: 'hosts', project: 'catalog' };   // the section a detail page belongs to
const liveRoutes = new Set(['hosts', 'catalog', 'host']);   // pages drawn from the pushed state
const titles = { hosts: 'Hosts', catalog: 'Catalog', host: 'Host', project: 'Project', doctor: 'Doctor', ports: 'Ports', config: 'Config' };
let drawn = '';
let wasDown = false;   // the live updates broke off: redraw the page once they are back

function route() {
  const [, name = 'hosts', arg] = location.hash.split('/');
  return routes[name] ? [name, arg] : ['hosts', undefined];
}

async function render() {
  const [name, arg] = route();
  const key = `${name}/${arg ?? ''}`;
  if (key !== drawn && name !== 'host') leave();
  for (const link of document.querySelectorAll('#nav a')) {
    link.toggleAttribute('aria-current', false);
    if (link.getAttribute('href') === `#/${parents[name] ?? name}`) link.setAttribute('aria-current', 'page');
  }

  const hadFocus = (document.activeElement?.id === 'filter' && key === drawn) || (name === 'catalog' && focusFilter);
  if (name === 'catalog' && state) focusFilter = false;
  const scroll = window.scrollY;
  let content;
  try {
    if (key !== drawn && !liveRoutes.has(name)) main.replaceChildren(h('p', { class: 'lead' }, 'Looking…'));
    content = await routes[name](arg);
  } catch (error) {
    content = troublePage(error);
  }

  if (`${route()[0]}/${route()[1] ?? ''}` !== key) return;   // the person moved on while this was loading
  main.replaceChildren(...content.flat().filter(Boolean));
  if (hadFocus) {
    const input = document.getElementById('filter');
    input?.focus();
    input?.setSelectionRange(input.value.length, input.value.length);
  }
  if (key !== drawn) {
    drawn = key;
    window.scrollTo(0, 0);
    const detail = name === 'host'
      ? state?.hosts.find((x) => String(x.pid) === arg)?.name ?? 'Host'
      : name === 'project' ? state?.catalog.find((x) => x.project === decodeURIComponent(arg ?? ''))?.name ?? 'Project' : null;
    document.title = `${detail ?? titles[name]} · orihosts`;
  } else {
    window.scrollTo(0, scroll);
  }
}

/** What a page shows when it can't be drawn: the reason in a sentence, and a way to try again. */
function troublePage(error) {
  const known = error instanceof Trouble;
  const title = known ? error.title : 'Something went wrong';
  const sentence = known ? error.message : `The page hit an error it did not expect: ${error.message}`;
  return [
    h('h1', null, titles[route()[0]] ?? 'orihosts'),
    h('div', { class: 'panel' }, h('div', { class: 'empty trouble' },
      icon(error.kind === 'offline' ? 'offline' : 'alert'),
      h('strong', null, title),
      h('span', null, rich(sentence)),
      h('div', { class: 'actions' }, button({ label: 'Try again', tone: 'primary', run: () => render() })))),
  ];
}

function connect() {
  const events = new EventSource('/api/events');
  events.addEventListener('state', (event) => {
    state = JSON.parse(event.data);
    live.replaceChildren(h('span', { class: 'text' }, 'Live ·'), clock(state.at));
    live.className = 'live on';
    live.title = 'Updated as hosts start and stop';
    const count = document.getElementById('host-count');
    count.textContent = state.hosts.length;
    count.hidden = state.hosts.length === 0;
    if (liveRoutes.has(route()[0]) || wasDown) render();
    wasDown = false;
  });
  events.onerror = () => {
    wasDown = true;
    live.replaceChildren(h('span', { class: 'text' }, 'Not connected'));
    if (route()[0] !== 'host') get('/api/version').catch((error) => { if (error.kind === 'offline' || error.kind === 'signed-out') main.replaceChildren(...troublePage(error)); });
    live.className = 'live off';
    live.title = "Is 'orihosts dashboard' still running?";
  };
}

function decorate() {
  for (const link of document.querySelectorAll('#nav a[data-icon]')) {
    const text = [...link.childNodes].find((n) => n.nodeType === Node.TEXT_NODE);
    if (text) link.replaceChild(h('span', { class: 'text' }, text.textContent), text);
    link.prepend(icon(link.dataset.icon));
    if (link.classList.contains('external')) link.append(h('span', { class: 'ext' }, icon('external')));
  }
  document.getElementById('copyright').textContent = `© ${new Date().getFullYear()} Ori Bits LLC`;
  drawThemes();
}

document.addEventListener('keydown', (event) => {
  if (event.key !== '/' || event.ctrlKey || event.metaKey || event.altKey) return;
  if (event.target.closest?.('input, textarea, [contenteditable]')) return;
  event.preventDefault();
  const here = document.getElementById('filter');
  if (here) here.focus();
  else { focusFilter = true; location.hash = '#/catalog'; }
});

window.addEventListener('hashchange', render);
get('/api/version').then((v) => { document.getElementById('version').textContent = `orihosts ${v.version}`; }).catch(() => {});
decorate();
connect();
render();
