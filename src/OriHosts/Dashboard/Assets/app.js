// The orihosts dashboard: one page, no dependencies. Everything it shows comes from /api on this machine.

const main = document.getElementById('main');
const live = document.getElementById('live');
const toast = document.getElementById('toast');
const panel = document.getElementById('panel');

let state = null;        // the latest picture from /api/events
let filter = '';         // what is typed in the catalog search
let leave = () => {};    // ends whatever the current page keeps open (a log stream)
let toastTimer = 0;
let focusFilter = false; // '/' was pressed on another page: focus the filter once the catalog is drawn
const busy = new Set();  // actions under way, by key, so a redraw keeps their buttons waiting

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
  copy: '<rect x="9" y="9" width="11" height="11" rx="2"/><path d="M5 15V5a2 2 0 0 1 2-2h8"/>',
  folder: '<path d="M3 7a2 2 0 0 1 2-2h4l2 2h8a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z"/>',
  file: '<path d="M14 3H7a2 2 0 0 0-2 2v14a2 2 0 0 0 2 2h10a2 2 0 0 0 2-2V8z"/><path d="M14 3v5h5"/>',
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

function empty(iconName, title, sentence) {
  return h('div', { class: 'panel' }, h('div', { class: 'empty' }, icon(iconName), h('strong', null, title), h('span', null, sentence)));
}

function say(message, isError = false) {
  toast.replaceChildren(
    h('span', null, message),
    h('button', { 'aria-label': 'Close', title: 'Close', onclick: () => { toast.hidden = true; } }, '×'));
  toast.className = isError ? 'toast error' : 'toast';
  toast.hidden = false;
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => { toast.hidden = true; }, isError ? 10000 : 4500);
}

async function get(path) {
  const response = await fetch(path, { headers: { Accept: 'application/json' } });
  if (response.status === 401) throw new Error("This page's sign-in ended. Open the link 'orihosts dashboard' printed.");
  const body = await response.json();
  if (!response.ok) throw new Error(body.error ?? response.statusText);
  return body;
}

async function post(path, body = {}) {
  const response = await fetch(path, {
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

const TONES = { up: 'ok', running: 'ok', slow: 'warn', 'no answer': 'warn', error: 'bad' };

function statusOf(host) {
  const text = host.status === 'up' || host.status === 'error'
    ? `${host.health?.code ?? upper(host.status)}${host.health?.ms != null ? ` · ${host.health.ms} ms` : ''}`
    : upper(host.status);
  return badge(text, TONES[host.status], host.health?.error);
}

function address(host) {
  if (!host.url) return host.ports?.length ? h('span', { class: 'mono' }, host.ports.join(', ')) : dash();
  return h('a', { href: host.url, target: '_blank', rel: 'noreferrer' }, host.url.replace(/\/$/, ''));
}

function hostBadges(host) {
  const list = [
    host.protected && badge('Protected', 'guard'),
    host.exposed && badge('Exposed', 'warn', 'Listens on every network interface, not only localhost.'),
  ].filter(Boolean);
  return list.length ? h('span', { class: 'badges' }, list) : null;
}

// ---- side panel: confirmations open here, never in a pop-up ----------------------------------------------------

function ask({ title, text, verb, tone = 'primary' }) {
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
    panel.replaceChildren(
      h('h2', { id: 'panel-title' }, title),
      h('p', null, text),
      h('div', { class: 'actions' }, yes, h('button', { onclick: () => close(false) }, 'Cancel')));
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

function hostActions(host) {
  const locked = host.protected && !state?.allowForce;
  const run = (verb, path, tone) => button({
    key: `${verb}:${host.pid}`,
    label: verb,
    tone,
    disabled: locked,
    title: locked ? LOCKED : `${verb} ${host.name}`,
    run: async () => {
      const force = await forceFor(host.name, host.protected, verb);
      if (force === undefined || force === null) return;
      act(`${verb}:${host.pid}`, () => post(path, { force }));
    },
  });
  return h('div', { class: 'actions' },
    run('Restart', `/api/hosts/${host.pid}/restart`),
    run('Stop', `/api/hosts/${host.pid}/stop`, 'danger'));
}

function startAction(item) {
  if (item.running) return badge('Running', 'ok');
  const locked = item.protected && !state?.allowForce;
  return button({
    key: `Start:${item.project}`,
    label: 'Start',
    tone: 'primary',
    disabled: locked,
    title: locked ? LOCKED : `Start ${item.name}`,
    run: async () => {
      const force = await forceFor(item.name, item.protected, 'Start');
      if (force === undefined || force === null) return;
      act(`Start:${item.project}`, () => post('/api/hosts/start', { name: item.project, force }));
    },
  });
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
  const healthy = hosts.filter((x) => x.status === 'up' || x.status === 'running').length;
  const attention = hosts.filter((x) => TONES[x.status] === 'warn' || TONES[x.status] === 'bad').length;
  const memory = hosts.reduce((sum, x) => sum + (x.memoryMb ?? 0), 0);

  const rows = hosts.map((host) => h('tr', null,
    h('td', null, h('a', { class: 'name', href: `#/host/${host.pid}` }, host.name), hostBadges(host)),
    h('td', null, statusOf(host)),
    h('td', null, address(host)),
    h('td', { class: 'num mono' }, host.pid),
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
        })))));
  });

  const activity = [...state.activity].reverse().slice(0, 12).map((line) =>
    h('li', null, h('time', { datetime: line.at, title: moment(line.at) }, clock(line.at)), h('span', { class: line.level }, line.message)));

  return [
    h('h1', null, 'Hosts'),
    h('p', { class: 'lead' }, 'The .NET apps running on this machine, refreshed as they change.'),
    h('div', { class: 'stats' },
      stat('Running', hosts.length),
      stat('Healthy', healthy, hosts.length && healthy === hosts.length ? 'ok' : null),
      stat('Need Attention', attention, attention ? 'warn' : null),
      stat('Memory', `${memory.toLocaleString()} MB`)),
    hosts.length
      ? table([['Name'], ['Health'], ['Address'], ['PID', 'num'], ['Uptime', 'num'], ['Memory', 'num'], ['Kind'], ['']], rows)
      : empty('empty', 'Nothing Is Running', ['Start a project from the ', h('a', { href: '#/catalog' }, 'catalog'), ', or a repository below.']),
    repos.length > 0 && h('h2', null, 'Repositories', h('span', { class: 'hint' }, 'with an orihosts.json')),
    repos.length > 0 && h('div', { class: 'panel' }, repos),
    activity.length > 0 && h('h2', null, 'Activity'),
    activity.length > 0 && h('div', { class: 'panel' }, h('ul', { class: 'activity' }, activity)),
  ];
}

function catalogPage() {
  if (!state) return [h('h1', null, 'Catalog'), h('p', { class: 'lead' }, 'Reading the catalog…')];
  const wanted = filter.trim().toLowerCase();
  const items = state.catalog.filter((item) => !wanted || item.name.toLowerCase().includes(wanted) || item.project.toLowerCase().includes(wanted));
  const rows = items.map((item) => h('tr', null,
    h('td', null, h('span', { class: 'name' }, item.name),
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
        h('input', {
          id: 'filter', type: 'search', placeholder: 'Filter by name or path (press /)', 'aria-label': 'Filter projects', value: filter,
          title: 'Press / to filter, Esc to clear',
          oninput: (event) => { filter = event.target.value; render(); },
          onkeydown: (event) => { if (event.key === 'Escape') { filter = ''; event.target.value = ''; render(); } },
        }),
        button({ key: 'scan', label: 'Scan again', run: () => act('scan', () => post('/api/catalog/scan')) }))),
    items.length
      ? table([['Name'], ['Framework'], ['Ports'], ['Profiles'], ['Project'], ['']], rows)
      : wanted
        ? empty('search', 'No Matching Projects', `No project's name or path holds “${filter.trim()}”.`)
        : empty('catalog', 'No Projects Yet', "Add the folders that hold your repositories with 'orihosts init --global', then scan again."),
  ];
}

function hostPage(pid) {
  const host = state?.hosts.find((candidate) => String(candidate.pid) === pid);
  const back = h('a', { class: 'back', href: '#/hosts' }, icon('back'), 'Hosts');
  if (!host) {
    return [back, h('h1', null, `PID ${pid}`),
      state ? empty('empty', 'No Longer Running', 'That host has stopped. Its captured output stays in its log file.') : h('p', { class: 'lead' }, 'Looking…')];
  }

  // The output keeps its element across redraws, so the stream and what was read stay; only its scroll place needs putting back.
  const log = document.getElementById('log') ?? h('pre', { id: 'log', class: 'log', tabindex: '0', 'aria-label': 'Output', 'data-name': '' });
  if (log.dataset.name !== host.name) followLog(log, host.name);
  const top = log.scrollTop;
  const atEnd = log.scrollHeight - log.scrollTop - log.clientHeight < 40;
  requestAnimationFrame(() => { log.scrollTop = atEnd ? log.scrollHeight : top; });

  const fact = (name, value) => [h('dt', null, name), h('dd', null, value === null || value === undefined || value === '' ? dash() : value)];
  return [
    back,
    h('div', { class: 'head' },
      h('div', null, h('h1', null, host.name, ' ', hostBadges(host)), h('p', { class: 'lead' }, statusOf(host))),
      hostActions(host)),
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
      button({
        label: 'Copy', iconName: 'copy', title: 'Copy the output shown',
        run: () => navigator.clipboard.writeText(log.textContent).then(() => say('Output copied.'), () => say('The browser did not allow copying.', true)),
      })),
    h('div', { class: 'panel' }, log),
  ];
}

function followLog(log, name) {
  leave();
  log.dataset.name = name;
  log.textContent = '';
  const add = (line) => {
    const atEnd = log.scrollHeight - log.scrollTop - log.clientHeight < 40;
    log.append(line + '\n');
    if (atEnd) log.scrollTop = log.scrollHeight;
  };
  let stream = null;
  get(`/api/logs?name=${encodeURIComponent(name)}&tail=400`).then((answer) => {
    if (!answer.file) {
      log.textContent = "No captured output: this host was not started by orihosts. 'orihosts start' captures it.";
      return;
    }
    log.textContent = answer.lines.join('\n') + (answer.lines.length ? '\n' : '');
    log.scrollTop = log.scrollHeight;
    stream = new EventSource(`/api/logs/stream?name=${encodeURIComponent(name)}`);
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
      button({ label: 'Check again', title: 'Look at the hosts, ports and tools again; the catalog is scanned from the Catalog page', run: () => render() })),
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
          h('span', null, f.message)))),
    ]),
  ];
}

async function portsPage() {
  const listeners = await get('/api/ports');
  const rows = listeners.map((l) => h('tr', null,
    h('td', { class: 'num mono' }, l.port),
    h('td', null, h('span', { class: 'mono' }, l.address), l.exposed && h('span', { class: 'badges' }, badge('Every Interface', 'warn'))),
    h('td', { class: 'num mono' }, l.pid),
    h('td', null, l.process),
    h('td', null, l.host ? h('a', { class: 'name', href: `#/host/${l.pid}` }, l.host) : dash())));
  return [
    h('div', { class: 'head' },
      h('div', null, h('h1', null, 'Ports'), h('p', { class: 'lead' }, `${listeners.length} ports are listened on, and by whom.`)),
      button({ label: 'Refresh', run: () => render() })),
    listeners.length ? table([['Port', 'num'], ['Address'], ['PID', 'num'], ['Process'], ['Host']], rows) : empty('ports', 'Nothing Listens', 'No process listens on a TCP port right now.'),
  ];
}

async function configPage() {
  const config = await get('/api/config');
  const file = (f) => [
    h('h2', { class: 'path' }, f.file),
    f.problems.length > 0 && h('div', { class: 'panel' }, f.problems.map((p) => h('div', { class: 'finding' }, badge('Problem', 'bad'), h('span', null, p)))),
    f.text
      ? h('div', { class: 'panel' }, h('pre', { class: 'code' }, f.text))
      : f.problems.length === 0 && empty('file', 'Not Written Yet', "'orihosts init --global' writes it with your roots and the defaults."),
  ];
  return [
    h('h1', null, 'Config'),
    h('p', { class: 'lead' }, 'The settings in effect, read-only. Values that look like secrets are masked.'),
    ...file({ ...config.user, text: config.user.exists || config.user.problems.length ? config.user.text : null }),
    ...config.repos.flatMap(file),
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

const routes = { hosts: hostsPage, catalog: catalogPage, host: hostPage, doctor: doctorPage, ports: portsPage, config: configPage };
const liveRoutes = new Set(['hosts', 'catalog', 'host']);   // pages drawn from the pushed state
const titles = { hosts: 'Hosts', catalog: 'Catalog', doctor: 'Doctor', ports: 'Ports', config: 'Config' };
let drawn = '';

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
    if (link.getAttribute('href') === `#/${name === 'host' ? 'hosts' : name}`) link.setAttribute('aria-current', 'page');
  }

  const hadFocus = document.activeElement?.id === 'filter' || (name === 'catalog' && focusFilter);
  if (name === 'catalog' && state) focusFilter = false;
  const scroll = window.scrollY;
  let content;
  try {
    if (key !== drawn && !liveRoutes.has(name)) main.replaceChildren(h('p', { class: 'lead' }, 'Looking…'));
    content = await routes[name](arg);
  } catch (error) {
    content = [h('h1', null, 'That Did Not Work'), h('p', { class: 'lead' }, error.message)];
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
    document.title = `${name === 'host' ? (state?.hosts.find((x) => String(x.pid) === arg)?.name ?? 'Host') : titles[name]} · orihosts`;
  } else {
    window.scrollTo(0, scroll);
  }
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
    if (liveRoutes.has(route()[0])) render();
  });
  events.onerror = () => {
    live.replaceChildren(h('span', { class: 'text' }, 'Not connected'));
    live.className = 'live off';
    live.title = "Is 'orihosts dashboard' still running?";
  };
}

function decorate() {
  for (const link of document.querySelectorAll('#nav a[data-icon]')) {
    const text = [...link.childNodes].find((n) => n.nodeType === Node.TEXT_NODE);
    if (text) link.replaceChild(h('span', { class: 'text' }, text.textContent), text);
    link.prepend(icon(link.dataset.icon));
  }
  document.getElementById('copyright').textContent = `© ${new Date().getFullYear()} Ori Bits LLC`;
  drawThemes();
}

document.addEventListener('keydown', (event) => {
  if (event.key !== '/' || event.ctrlKey || event.metaKey || event.altKey) return;
  if (event.target.closest?.('input, textarea, [contenteditable]')) return;
  event.preventDefault();
  if (route()[0] === 'catalog') document.getElementById('filter')?.focus();
  else { focusFilter = true; location.hash = '#/catalog'; }
});

window.addEventListener('hashchange', render);
get('/api/version').then((v) => { document.getElementById('version').textContent = `orihosts ${v.version}`; }).catch(() => {});
decorate();
connect();
render();
