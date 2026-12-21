import { Theater } from './theater.js';
import { efficiencyChart, seriesColors, successChart } from './charts.js';

const byId = id => document.getElementById(id);
const sleep = milliseconds => new Promise(resolve => setTimeout(resolve, milliseconds));
const families = ['sort', 'search', 'hanoi'];
const familyNames = { sort: 'Sorting', search: 'Search', hanoi: 'Tower of Hanoi' };
const query = new URLSearchParams(location.search);
const theater = new Theater();
let setup;

function option(select, value, label, disabled = false) {
  const item = document.createElement('option');
  item.value = value;
  item.textContent = label;
  item.disabled = disabled;
  select.append(item);
}

async function getJson(url) {
  const response = await fetch(url);
  if (!response.ok) {
    throw new Error(`${url}: ${response.status}`);
  }

  return response.json();
}

// views

function show(view) {
  document.querySelectorAll('.tabs button').forEach(button => button.classList.toggle('active', button.dataset.view === view));
  document.querySelectorAll('.view').forEach(section => section.classList.toggle('active', section.id === `view-${view}`));
  byId('theater').classList.toggle('hidden', view === 'results');
  if (view === 'results') {
    loadResults();
  } else if (view === 'replay' && !byId('replay-runs').rows.length) {
    loadReplayRuns();
  }
}

document.querySelectorAll('.tabs button').forEach(button => button.addEventListener('click', () => show(button.dataset.view)));

// live runs over server-sent events

const form = byId('live-form');
let liveAbort;

function fillSizes() {
  const task = setup.live.tasks.find(item => item.family === form.family.value);
  const previous = form.size.value;
  form.size.replaceChildren();
  task.sizes.forEach(size => option(form.size, size, size));
  if (task.sizes.map(String).includes(previous)) {
    form.size.value = previous;
  }
}

async function* serverEvents(response) {
  const reader = response.body.pipeThrough(new TextDecoderStream()).getReader();
  let buffer = '';
  for (;;) {
    const { value, done } = await reader.read();
    if (done) {
      return;
    }

    buffer += value.replaceAll('\r', '');
    let end;
    while ((end = buffer.indexOf('\n\n')) >= 0) {
      const block = buffer.slice(0, end);
      buffer = buffer.slice(end + 2);
      let type = 'message';
      const data = [];
      for (const line of block.split('\n')) {
        if (line.startsWith('event:')) {
          type = line.slice(6).trim();
        } else if (line.startsWith('data:')) {
          data.push(line.slice(5).replace(/^ /, ''));
        }
      }

      if (data.length) {
        yield { type, data: JSON.parse(data.join('\n')) };
      }
    }
  }
}

async function startLive(parameters) {
  stopReplay();
  liveAbort?.abort();
  const abort = new AbortController();
  liveAbort = abort;
  byId('live-start').disabled = true;
  byId('live-stop').disabled = false;
  theater.speed = 1;
  let started = 0;
  let timer;
  try {
    const response = await fetch(`/api/live?${new URLSearchParams(parameters)}`, { signal: abort.signal });
    if (!response.ok) {
      const problem = await response.json().catch(() => ({}));
      theater.failure(problem.message ?? `the server answered ${response.status}`);
      return;
    }

    for await (const event of serverEvents(response)) {
      if (event.type === 'start') {
        const model = setup.live.models.find(item => item.key === event.data.spec.modelKey);
        theater.begin(event.data, model.provider === 'scripted'
          ? 'Live run on the offline scripted model'
          : 'Live run on the Gemini API');
        started = performance.now();
        timer = setInterval(() => theater.tick(performance.now() - started), 100);
      } else if (event.type === 'end') {
        clearInterval(timer);
        theater.end(event.data);
      } else if (event.type === 'failure') {
        clearInterval(timer);
        theater.failure(event.data.message);
      } else {
        theater[event.type](event.data);
      }
    }
  } catch (error) {
    if (error.name !== 'AbortError') {
      theater.failure(`connection lost: ${error.message}`);
    } else {
      theater.failure('stopped by the user; the run was cancelled on the server');
    }
  } finally {
    clearInterval(timer);
    if (liveAbort === abort) {
      byId('live-start').disabled = false;
      byId('live-stop').disabled = true;
    }
  }
}

form.family.addEventListener('change', fillSizes);
form.addEventListener('submit', event => {
  event.preventDefault();
  startLive({ model: form.model.value, family: form.family.value, size: form.size.value, fault: form.fault.value });
});
byId('live-stop').addEventListener('click', () => liveAbort?.abort());

// replays of recorded runs

let replayRuns = [];
let replayToken = 0;
let paused = false;

function stopReplay() {
  replayToken++;
  paused = false;
  byId('replay-pause').disabled = true;
  byId('replay-pause').textContent = 'Pause';
}

async function loadReplayRuns() {
  const experiment = byId('replay-experiment').value;
  const table = byId('replay-runs');
  table.replaceChildren();
  if (!experiment) {
    table.innerHTML = '<tbody><tr><td>No experiment folder. Start the showcase with --experiments &lt;folder&gt;.</td></tr></tbody>';
    return;
  }

  replayRuns = await getJson(`/api/experiments/${encodeURIComponent(experiment)}/runs`);
  const models = byId('replay-model');
  const previous = models.value;
  models.replaceChildren();
  option(models, '', 'all models');
  [...new Set(replayRuns.map(run => run.spec.modelId))].sort().forEach(id => option(models, id, id));
  models.value = [...models.options].some(item => item.value === previous) ? previous : '';
  renderReplayRuns();
}

function renderReplayRuns() {
  const model = byId('replay-model').value;
  const family = byId('replay-family').value;
  const table = byId('replay-runs');
  table.innerHTML = '<thead><tr><th>Run</th><th>Model</th><th>Task</th><th class="num">Faults</th><th>Result</th>'
    + '<th class="num">Calls</th><th class="num">Reference</th><th class="num">Requests</th><th class="num">Tokens in</th><th>Recorded</th></tr></thead>';
  const body = document.createElement('tbody');
  for (const run of replayRuns.filter(item => (!model || item.spec.modelId === model) && (!family || item.spec.family === family))) {
    const row = document.createElement('tr');
    const result = run.success ? '<span class="tag good">solved</span>'
      : run.endReason === 'provider_error' ? '<span class="tag muted">provider error</span>'
      : `<span class="tag bad">${run.endReason.replaceAll('_', ' ')}</span>`;
    row.innerHTML = `<td></td><td></td><td></td><td class="num">${Math.round(run.spec.faultRate * 100)} %</td><td>${result}</td>`
      + `<td class="num">${run.calls}</td><td class="num">${run.referenceCalls}</td><td class="num">${run.requests}</td>`
      + `<td class="num">${run.inputTokens.toLocaleString('en-US')}</td><td>${new Date(run.startedAt).toLocaleString('en-GB')}</td>`;
    row.cells[0].textContent = run.spec.runId;
    row.cells[1].textContent = run.spec.modelId;
    row.cells[2].textContent = `${familyNames[run.spec.family]} ${run.spec.size}`;
    row.dataset.run = run.spec.runId;
    row.addEventListener('click', () => replay(run.spec.runId));
    body.append(row);
  }

  table.append(body);
}

async function replay(runId) {
  stopReplay();
  liveAbort?.abort();
  const token = replayToken;
  document.querySelectorAll('#replay-runs tbody tr').forEach(row => row.classList.toggle('selected', row.dataset.run === runId));
  const experiment = byId('replay-experiment').value;
  const { record, instance } = await getJson(`/api/experiments/${encodeURIComponent(experiment)}/runs/${encodeURIComponent(runId)}`);
  if (token !== replayToken) {
    return;
  }

  byId('replay-pause').disabled = false;
  theater.speed = Number(byId('replay-speed').value);
  theater.begin({ spec: record.spec, instance },
    `Replay of a run recorded on ${new Date(record.startedAt).toLocaleDateString('en-GB')} (experiment ${experiment})`);

  const events = [];
  for (const request of record.requestLog) {
    request.attempts.forEach((attempt, index) => {
      if (attempt.outcome !== 'ok') {
        events.push(['retry', { attempt, waitMs: request.attempts[index + 1]?.waitBeforeMs ?? 0 }]);
      }
    });
    events.push(['request', request]);
    record.callLog.filter(call => call.round === request.index - 1).forEach(call => events.push(['call', call]));
  }

  let elapsed = 0;
  for (const [type, data] of events) {
    await sleep((type === 'call' ? 650 : 300) / theater.speed);
    while (paused && token === replayToken) {
      await sleep(100);
    }

    if (token !== replayToken) {
      return;
    }

    theater.setDuration();
    if (type === 'request') {
      elapsed += data.pacingWaitMs + data.attempts.reduce((sum, attempt) => sum + attempt.durationMs + attempt.waitBeforeMs, 0);
    } else if (type === 'call') {
      elapsed += data.durationMs;
    }

    theater[type](data);
    theater.tick(elapsed);
    if (type === 'call' && String(theater.calls) === query.get('pauseAt')) {
      // a link can stop a replay at a given call, for example to show it in a document
      paused = true;
      byId('replay-pause').textContent = 'Resume';
    }
  }

  theater.end(record);
  byId('replay-pause').disabled = true;
}

byId('replay-experiment').addEventListener('change', loadReplayRuns);
byId('replay-model').addEventListener('change', renderReplayRuns);
byId('replay-family').addEventListener('change', renderReplayRuns);
byId('replay-speed').addEventListener('change', () => {
  theater.speed = Number(byId('replay-speed').value);
});
byId('replay-pause').addEventListener('click', () => {
  paused = !paused;
  byId('replay-pause').textContent = paused ? 'Resume' : 'Pause';
});

// results dashboard

async function loadResults() {
  const experiment = byId('results-experiment').value;
  const body = byId('results-body');
  body.replaceChildren();
  if (!experiment) {
    body.innerHTML = '<div class="empty">No experiment folder. Start the showcase with --experiments &lt;folder&gt;.</div>';
    return;
  }

  const summary = await getJson(`/api/experiments/${encodeURIComponent(experiment)}/summary`);
  const models = [...summary.models].sort((a, b) => a.key.localeCompare(b.key));
  const cards = document.createElement('div');
  cards.className = 'cards';
  models.forEach((model, index) => {
    const card = document.createElement('div');
    card.className = 'card';
    card.innerHTML = `<h3><i class="swatch" style="background:${seriesColors[index]}"></i><span></span></h3><dl></dl>`;
    card.querySelector('span').textContent = model.modelId;
    const valid = model.runs - model.providerErrors;
    const rows = [
      ['Runs', `${model.runs} (${model.providerErrors} provider errors)`],
      ['Solved', `${model.successes} of ${valid} valid runs`],
      ['Tool calls', model.calls.toLocaleString('en-US')],
      ['Requests / attempts', `${model.requests.toLocaleString('en-US')} / ${model.attempts.toLocaleString('en-US')}`],
      ['Tokens in / out', `${model.inputTokens.toLocaleString('en-US')} / ${model.outputTokens.toLocaleString('en-US')}`],
      ['Recorded', `${new Date(model.first).toLocaleDateString('en-GB')} to ${new Date(model.last).toLocaleDateString('en-GB')}`],
    ];
    const list = card.querySelector('dl');
    rows.forEach(([name, value]) => {
      const term = document.createElement('dt');
      term.textContent = name;
      const detail = document.createElement('dd');
      detail.textContent = value;
      list.append(term, detail);
    });
    cards.append(card);
  });
  body.append(cards);

  // one cell per task and fault rate, models side by side
  const cells = [];
  for (const group of summary.groups) {
    const key = `${group.key.family}-${group.key.size}-${group.key.faultRate}`;
    let cell = cells.find(item => item.key === key);
    if (!cell) {
      cell = {
        key,
        family: group.key.family,
        size: group.key.size,
        faultRate: group.key.faultRate,
        label: `${familyNames[group.key.family]} ${group.key.size}`,
        sublabel: group.key.faultRate > 0 ? `${Math.round(group.key.faultRate * 100)} % faults` : 'no faults',
        byModel: {},
      };
      cells.push(cell);
    }

    cell.byModel[group.key.model] = group;
  }

  cells.sort((a, b) => a.faultRate - b.faultRate || families.indexOf(a.family) - families.indexOf(b.family) || a.size - b.size);
  successChart(body, cells, models);
  efficiencyChart(body, cells, models);

  if (summary.faults.length) {
    const box = document.createElement('div');
    box.className = 'chart';
    box.innerHTML = '<h2>Completion despite injected faults</h2><p>Runs in which at least one tool call really failed on purpose, next to the same task without faults.</p>';
    const table = document.createElement('table');
    table.className = 'runs';
    table.innerHTML = '<thead><tr><th>Model</th><th>Task</th><th class="num">Fault rate</th><th class="num">Runs with faults</th>'
      + '<th class="num">Solved</th><th class="num">Without faults</th></tr></thead>';
    const tableBody = document.createElement('tbody');
    for (const row of summary.faults) {
      const line = document.createElement('tr');
      const model = models.find(item => item.key === row.model);
      line.innerHTML = `<td></td><td>${familyNames[row.family]} ${row.size}</td><td class="num">${Math.round(row.faultRate * 100)} %</td>`
        + `<td class="num">${row.runsWithFaults}</td><td class="num">${row.successes} (${Math.round(row.rate * 100)} %)</td>`
        + `<td class="num">${row.baselineRate == null ? '-' : `${Math.round(row.baselineRate * 100)} %`}</td>`;
      line.cells[0].textContent = model?.modelId ?? row.model;
      tableBody.append(line);
    }

    table.append(tableBody);
    box.append(table);
    body.append(box);
  }
}

byId('results-experiment').addEventListener('change', loadResults);

// start

async function init() {
  setup = await getJson('/api/setup');
  for (const model of setup.live.models) {
    const label = model.provider === 'scripted'
      ? `scripted model, offline${model.scenarios?.length ? ' (with invalid calls)' : ''}`
      : `${model.modelId}${model.available ? '' : ' (no API key)'}`;
    option(form.model, model.key, label, !model.available);
  }

  setup.live.tasks.forEach(task => option(form.family, task.family, familyNames[task.family]));
  setup.live.faultRates.forEach(rate => option(form.fault, rate, rate === 0 ? 'none' : `${Math.round(rate * 100)} % of calls`));
  fillSizes();

  for (const select of [byId('replay-experiment'), byId('results-experiment')]) {
    setup.experiments.forEach(name => option(select, name, name));
  }

  option(byId('replay-family'), '', 'all tasks');
  families.forEach(family => option(byId('replay-family'), family, familyNames[family]));

  // links like ?view=replay&experiment=main&run=<id> open a view directly
  for (const [name, select] of [['model', form.model], ['family', form.family], ['fault', form.fault]]) {
    if (query.has(name)) {
      select.value = query.get(name);
    }
  }

  fillSizes();
  if (query.has('size')) {
    form.size.value = query.get('size');
  }

  if (query.has('experiment')) {
    byId('replay-experiment').value = query.get('experiment');
    byId('results-experiment').value = query.get('experiment');
  }

  if (query.has('speed')) {
    byId('replay-speed').value = query.get('speed');
  }

  const view = query.get('view') ?? 'live';
  show(view);
  if (view === 'replay' && query.has('run')) {
    await loadReplayRuns();
    replay(query.get('run'));
  } else if (view === 'live' && query.get('start') === '1') {
    form.requestSubmit();
  }
}

init().catch(error => theater.failure(`the showcase could not start: ${error.message}`));
