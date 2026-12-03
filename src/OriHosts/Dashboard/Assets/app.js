// The orihosts dashboard: one page, no dependencies. Everything it shows comes from /api on this machine.

const main = document.getElementById('main');
const live = document.getElementById('live');
const toast = document.getElementById('toast');

let state = null;        // the latest picture from /api/events
let filter = '';         // what is typed in the catalog search
let leave = () => {};    // ends whatever the current page keeps open (a log stream)
let toastTimer = 0;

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

function say(message, isError = false) {
  toast.textContent = message;
  toast.className = isError ? 'toast error' : 'toast';
  toast.hidden = false;
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => { toast.hidden = true; }, isError ? 9000 : 4000);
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

/** Runs an action from a button: the button waits, the answer is said, a refusal is shown as one. */
async function act(button, work) {
  button.disabled = true;
  try {
    const answer = await work();
    if (answer?.message) say(answer.message);
  } catch (error) {
    say(error.message, true);
  } finally {
    button.disabled = false;
  }
}

function span(from) {
  if (!from) return '';
  let seconds = Math.max(0, Math.floor((Date.now() - new Date(from).getTime()) / 1000));
  const days = Math.floor(seconds / 86400); seconds -= days * 86400;
  const hours = Math.floor(seconds / 3600); seconds -= hours * 3600;
  const minutes = Math.floor(seconds / 60); seconds -= minutes * 60;
  if (days) return `${days}d ${hours}h`;
  if (hours) return `${hours}h ${minutes}m`;
  if (minutes) return `${minutes}m`;
  return `${seconds}s`;
}

const clock = (at) => new Date(at).toLocaleTimeString([], { hour12: false });

function statusOf(host) {
  const text = host.status === 'up' || host.status === 'error'
    ? `${host.health?.code ?? host.status}${host.health?.ms != null ? ` · ${host.health.ms} ms` : ''}`
    : host.status;
  return h('span', { class: `status ${host.status.replace(' ', '-')}`, title: host.health?.error }, text);
}

function address(host) {
  if (!host.url) return host.ports?.length ? host.ports.join(', ') : h('span', { class: 'muted' }, '–');
  return h('a', { href: host.url, target: '_blank', rel: 'noreferrer' }, host.url.replace(/\/$/, ''));
}

/** For a protected host: null when the dashboard may not touch it, else whether the person confirmed. */
function forceFor(name, isProtected, verb) {
  if (!isProtected) return false;
  if (!state?.allowForce) return null;
  return window.confirm(`${name} is protected. ${verb} it anyway?`) ? true : undefined;
}

function hostActions(host) {
  const locked = host.protected && !state?.allowForce;
  const title = locked ? 'Protected: the dashboard leaves it alone unless dashboard.allowForce is set in the user config.' : null;
  const run = (verb, path, label) => h('button', {
    class: verb === 'Stop' ? 'danger' : null,
    disabled: locked,
    title,
    onclick: (event) => {
      const force = forceFor(host.name, host.protected, verb);
      if (force === undefined || force === null) return;
      act(event.currentTarget, () => post(path, { force }));
    },
  }, label ?? verb);
  return h('div', { class: 'actions' },
    run('Restart', `/api/hosts/${host.pid}/restart`),
    run('Stop', `/api/hosts/${host.pid}/stop`));
}

function startButton(item) {
  const locked = item.protected && !state?.allowForce;
  return h('button', {
    class: item.running ? null : 'primary',
    disabled: locked || item.running,
    title: locked ? 'Protected: the dashboard leaves it alone unless dashboard.allowForce is set in the user config.' : null,
    onclick: (event) => {
      const force = forceFor(item.name, item.protected, 'Start');
      if (force === undefined || force === null) return;
      act(event.currentTarget, () => post('/api/hosts/start', { name: item.project, force }));
    },
  }, item.running ? 'Running' : 'Start');
}

function table(headings, rows, empty) {
  if (rows.length === 0) return h('div', { class: 'panel' }, h('div', { class: 'empty' }, empty));
  return h('div', { class: 'panel' }, h('table', null,
    h('thead', null, h('tr', null, headings.map(([text, cls]) => h('th', { class: cls, scope: 'col' }, text)))),
    h('tbody', null, rows)));
}

// ---- pages ---------------------------------------------------------------------------------------------------

function hostsPage() {
  if (!state) return [h('p', { class: 'lead' }, 'Looking at this machine…')];
  const hosts = state.hosts;
  const rows = hosts.map((host) => h('tr', null,
    h('td', null, h('a', { href: `#/host/${host.pid}` }, host.name), ' ',
      host.protected && h('span', { class: 'tag protected' }, 'protected'), ' ',
      host.exposed && h('span', { class: 'tag exposed', title: 'Listens on every network interface, not only localhost.' }, 'exposed')),
    h('td', null, statusOf(host)),
    h('td', null, address(host)),
    h('td', { class: 'num mono' }, host.pid),
    h('td', { class: 'num' }, span(host.started)),
    h('td', { class: 'num' }, `${host.memoryMb} MB`),
    h('td', { class: 'muted' }, host.kind, host.profile ? ` · ${host.profile}` : '', host.launcher === 'dotnet watch' ? ' · watch' : ''),
    h('td', { class: 'end' }, hostActions(host))));

  const repos = state.repos.map((repo) => {
    const targets = [['Everything', []], ...Object.keys(repo.groups).map((group) => [group, [group]])];
    return h('div', { class: 'repo' },
      h('div', null,
        h('div', { class: 'mono' }, repo.file),
        repo.problems.length
          ? repo.problems.map((problem) => h('div', { class: 'problem' }, problem))
          : h('div', { class: 'muted' }, repo.hosts.join(' · '))),
      repo.hosts.length > 0 && h('div', { class: 'actions' }, targets.map(([label, list]) => [
        h('button', { class: 'primary', onclick: (e) => act(e.currentTarget, () => post('/api/repos/up', { file: repo.file, targets: list })) }, `Up: ${label.toLowerCase()}`),
        h('button', { class: 'danger', onclick: (e) => act(e.currentTarget, () => post('/api/repos/down', { file: repo.file, targets: list })) }, `Down: ${label.toLowerCase()}`),
      ])));
  });

  const activity = [...state.activity].reverse().slice(0, 12).map((line) =>
    h('li', null, h('time', null, clock(line.at)), h('span', { class: line.level }, line.message)));

  return [
    h('h1', null, 'Hosts'),
    h('p', { class: 'lead' }, hosts.length === 1 ? '1 host is running.' : `${hosts.length} hosts are running.`),
    table([['Name'], ['Health'], ['Address'], ['PID', 'num'], ['Up', 'num'], ['Memory', 'num'], ['Kind'], ['']], rows,
      ['Nothing is running. Start a project from the ', h('a', { href: '#/catalog' }, 'catalog'), '.']),
    repos.length > 0 && h('h2', null, 'Repositories'),
    repos.length > 0 && h('div', { class: 'panel' }, repos),
    activity.length > 0 && h('h2', null, 'Activity'),
    activity.length > 0 && h('div', { class: 'panel' }, h('ul', { class: 'activity' }, activity)),
  ];
}

function catalogPage() {
  if (!state) return [h('p', { class: 'lead' }, 'Reading the catalog…')];
  const wanted = filter.trim().toLowerCase();
  const items = state.catalog.filter((item) => !wanted || item.name.toLowerCase().includes(wanted) || item.project.toLowerCase().includes(wanted));
  const rows = items.map((item) => h('tr', null,
    h('td', null, item.name, ' ', item.protected && h('span', { class: 'tag protected' }, 'protected'), ' ', item.key && h('span', { class: 'tag', title: item.repoFile }, 'orihosts.json')),
    h('td', { class: 'muted' }, item.framework),
    h('td', { class: 'mono' }, item.ports.join(', ')),
    h('td', { class: 'muted' }, item.profiles.join(', ')),
    h('td', { class: 'mono wrap muted' }, item.project),
    h('td', { class: 'end' }, startButton(item))));

  return [
    h('div', { class: 'head' },
      h('div', null,
        h('h1', null, 'Catalog'),
        h('p', { class: 'lead' }, `${state.catalog.length} projects can be started`, state.scannedAt ? ` · scanned ${span(state.scannedAt)} ago` : '', '.')),
      h('div', { class: 'actions' },
        h('input', {
          id: 'filter', type: 'search', placeholder: 'Filter by name or path', 'aria-label': 'Filter projects', value: filter,
          oninput: (event) => { filter = event.target.value; render(); },
        }),
        h('button', { onclick: (e) => act(e.currentTarget, () => post('/api/catalog/scan')) }, 'Scan again'))),
    table([['Name'], ['Framework'], ['Ports'], ['Profiles'], ['Project'], ['']], rows, wanted ? 'No project matches.' : "No project yet. Add roots with 'orihosts init --global', then scan."),
  ];
}

function hostPage(pid) {
  const host = state?.hosts.find((candidate) => String(candidate.pid) === pid);
  if (!host) {
    return [h('h1', null, `pid ${pid}`), h('p', { class: 'lead' }, state ? 'That host is no longer running. ' : 'Looking…', h('a', { href: '#/hosts' }, 'Back to hosts'))];
  }

  // The output keeps its element across redraws, so the stream and what was read stay; only its scroll place needs putting back.
  const log = document.getElementById('log') ?? h('pre', { id: 'log', class: 'log', tabindex: '0', 'aria-label': 'Output', 'data-name': '' });
  if (log.dataset.name !== host.name) followLog(log, host.name);
  const top = log.scrollTop;
  const atEnd = log.scrollHeight - log.scrollTop - log.clientHeight < 40;
  requestAnimationFrame(() => { log.scrollTop = atEnd ? log.scrollHeight : top; });

  const fact = (name, value) => value !== null && value !== undefined && value !== '' && [h('dt', null, name), h('dd', null, value)];
  return [
    h('div', { class: 'head' },
      h('div', null, h('h1', null, host.name), h('p', { class: 'lead' }, statusOf(host))),
      hostActions(host)),
    h('div', { class: 'panel pad' }, h('dl', { class: 'facts' },
      fact('Address', address(host)),
      fact('PID', h('span', { class: 'mono' }, host.pid)),
      fact('Kind', [host.kind, host.profile ? ` · profile ${host.profile}` : '', host.protected ? ' · protected' : '']),
      fact('Started', host.started && `${new Date(host.started).toLocaleString()} (${span(host.started)} ago)`),
      fact('Started by', host.launcherPid ? `${host.launcher} (pid ${host.launcherPid})` : host.launcher),
      fact('Resources', `${host.memoryMb} MB · ${host.threads} threads`),
      fact('Project', host.project && h('span', { class: 'mono' }, host.project)),
      fact('Runs', h('span', { class: 'mono' }, host.app)),
      fact('Command line', host.commandLine && h('span', { class: 'mono' }, host.commandLine)))),
    h('h2', null, 'Output'),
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

async function doctorPage() {
  const findings = await get('/api/doctor');
  const bySection = Map.groupBy ? Map.groupBy(findings, (f) => f.section) : findings.reduce((map, f) => map.set(f.section, [...(map.get(f.section) ?? []), f]), new Map());
  const worst = findings.some((f) => f.severity === 'Problem') ? 'Problems found.' : findings.some((f) => f.severity === 'Warning') ? 'Some things to look at.' : 'All is well.';
  return [
    h('div', { class: 'head' },
      h('div', null, h('h1', null, 'Doctor'), h('p', { class: 'lead' }, worst)),
      h('button', { onclick: () => render() }, 'Check again')),
    ...[...bySection].flatMap(([section, list]) => [
      h('h2', null, section),
      h('div', { class: 'panel' }, list.map((f) => h('div', { class: 'finding' },
        h('span', { class: `sev ${f.severity.toLowerCase()}` }, f.severity === 'Ok' ? 'ok' : f.severity.toLowerCase()),
        h('span', null, f.message)))),
    ]),
  ];
}

async function portsPage() {
  const listeners = await get('/api/ports');
  const rows = listeners.map((l) => h('tr', null,
    h('td', { class: 'num mono' }, l.port),
    h('td', { class: 'mono' }, l.address, ' ', l.exposed && h('span', { class: 'tag exposed' }, 'every interface')),
    h('td', { class: 'num mono' }, l.pid),
    h('td', null, l.process),
    h('td', null, l.host ? h('a', { href: `#/host/${l.pid}` }, l.host) : h('span', { class: 'muted' }, '–'))));
  return [
    h('div', { class: 'head' },
      h('div', null, h('h1', null, 'Ports'), h('p', { class: 'lead' }, `${listeners.length} ports are listened on.`)),
      h('button', { onclick: () => render() }, 'Look again')),
    table([['Port', 'num'], ['Address'], ['PID', 'num'], ['Process'], ['Host']], rows, 'Nothing listens.'),
  ];
}

async function configPage() {
  const config = await get('/api/config');
  const file = (f) => [
    h('h2', { class: 'path' }, f.file),
    f.problems.length > 0 && h('div', { class: 'panel' }, f.problems.map((p) => h('div', { class: 'finding' }, h('span', { class: 'sev problem' }, 'problem'), h('span', null, p)))),
    f.text
      ? h('div', { class: 'panel' }, h('pre', { class: 'code' }, f.text))
      : f.problems.length === 0 && h('div', { class: 'panel' }, h('div', { class: 'empty' }, "Not written yet: 'orihosts init --global' writes it.")),
  ];
  return [
    h('h1', null, 'Config'),
    h('p', { class: 'lead' }, 'The settings in effect, read-only. Values that look like secrets are masked.'),
    ...file({ ...config.user, text: config.user.exists || config.user.problems.length ? config.user.text : null }),
    ...config.repos.flatMap(file),
  ];
}

// ---- routing and live updates --------------------------------------------------------------------------------

const routes = { hosts: hostsPage, catalog: catalogPage, host: hostPage, doctor: doctorPage, ports: portsPage, config: configPage };
const liveRoutes = new Set(['hosts', 'catalog', 'host']);   // pages drawn from the pushed state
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

  const hadFocus = document.activeElement?.id === 'filter';
  let content;
  try {
    if (key !== drawn && !liveRoutes.has(name)) main.replaceChildren(h('p', { class: 'lead' }, 'Looking…'));
    content = await routes[name](arg);
  } catch (error) {
    content = [h('h1', null, 'That did not work'), h('p', { class: 'lead' }, error.message)];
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
    document.title = `${name === 'host' ? (state?.hosts.find((x) => String(x.pid) === arg)?.name ?? 'host') : name} · orihosts`;
  }
}

function connect() {
  const events = new EventSource('/api/events');
  events.addEventListener('state', (event) => {
    state = JSON.parse(event.data);
    live.textContent = `live · ${clock(state.at)}`;
    live.className = 'live on';
    if (liveRoutes.has(route()[0])) render();
  });
  events.onerror = () => {
    live.textContent = "not connected: is 'orihosts dashboard' still running?";
    live.className = 'live off';
  };
}

window.addEventListener('hashchange', render);
get('/api/version').then((v) => { document.getElementById('version').textContent = `orihosts ${v.version}`; }).catch(() => {});
connect();
render();
