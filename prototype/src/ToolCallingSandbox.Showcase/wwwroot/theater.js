import { callArguments, createStage, referenceCalls } from './stages.js';

const byId = id => document.getElementById(id);
const errors = ['validation_error', 'binding_error', 'unknown_function', 'injected_fault', 'injected_timeout'];

const descriptions = {
  sort: instance => `Sort a hidden list of ${instance.size} numbers with compare(i, j) and swap(i, j), then call finish().`,
  search: instance => `Find the position of ${instance.target} in a hidden sorted list of ${instance.size} numbers with read(index), then call answer(index).`,
  hanoi: instance => `Move ${instance.size} disks from peg 0 to peg 2 with move(from, to), then call finish().`,
};

const titles = {
  sort: size => `Sorting ${size} hidden numbers`,
  search: size => `Searching ${size} hidden sorted numbers`,
  hanoi: size => `Tower of Hanoi with ${size} disks`,
};

export function formatCall(call) {
  const values = Object.values(callArguments(call)).join(', ');
  return `${call.name}(${values})`;
}

const number = value => Number(value ?? 0).toLocaleString('en-US');

// one run on screen: counters, the model's stage, the reference stage and the stream of calls
export class Theater {
  constructor() {
    this.stream = byId('stream');
    this.flashElement = byId('flash');
    this.speed = 1;
  }

  begin(start, source) {
    const { spec, instance } = start;
    this.instance = instance;
    this.spec = spec;
    this.requests = 0;
    this.calls = 0;
    this.errors = 0;
    this.recovered = 0;
    this.lastWasError = false;
    this.tokensIn = 0;
    this.tokensOut = 0;
    this.elapsedMs = 0;
    this.stage = createStage(byId('stage-model'), instance, false);
    this.reference = createStage(byId('stage-ref'), instance, true);
    this.referenceSteps = referenceCalls(instance);
    this.referenceIndex = 0;
    this.setDuration();
    this.stream.replaceChildren();
    byId('banner').hidden = true;

    const faults = spec.faultRate > 0 ? `, ${Math.round(spec.faultRate * 100)} % of tool calls fail on purpose` : '';
    byId('run-title').textContent = `${titles[spec.family](spec.size)} - ${spec.modelId}`;
    byId('run-subtitle').textContent = `${descriptions[spec.family]({ ...instance, size: spec.size })} ${source}${faults}.`;
    byId('ref-note').textContent = `${instance.referenceCalls} calls in total`;
    byId('stream-note').textContent = `budget ${instance.callBudget}`;
    byId('budget-ref').style.left = `${100 * instance.referenceCalls / instance.callBudget}%`;
    byId('budget-legend').textContent =
      `Bar: calls of the model out of the budget of ${instance.callBudget}. Line: ${instance.referenceCalls} calls of the reference algorithm.`;
    this.note('asking the model');
    this.render();
  }

  // shorter animations for faster replays
  setDuration() {
    if (this.stage && 'duration' in this.stage) {
      this.stage.duration = Math.max(80, 420 / this.speed);
      this.reference.duration = this.stage.duration;
    }
  }

  request(request) {
    this.requests++;
    this.tokensIn += request.inputTokens ?? 0;
    this.tokensOut += request.outputTokens ?? 0;
    const returned = request.toolCallsReturned;
    const row = this.row('request');
    row.innerHTML = `<span class="n"></span><span>request ${request.index}: ${returned === 0 ? 'answer without a tool call'
      : `${returned} call${returned === 1 ? '' : 's'}`}, ${number(request.inputTokens)} tokens in, ${(request.latencyMs / 1000).toFixed(1)} s</span>`;
    this.note(returned === 0 ? 'the model answered with text' : `the model asked for ${returned} call${returned === 1 ? '' : 's'}`);
    this.render();
  }

  retry(retry) {
    const row = this.row('info');
    const text = `attempt ${retry.attempt.number} failed (${retry.attempt.outcome}), next attempt in ${(retry.waitMs / 1000).toFixed(1)} s`;
    row.innerHTML = '<span class="n"></span><span>provider</span><span class="r"></span>';
    row.querySelector('.r').textContent = text;
    row.title = retry.attempt.error ?? '';
    this.note('the provider is busy, retrying');
    this.flash(`Provider ${retry.attempt.outcome}: retrying`, true);
  }

  call(call) {
    this.calls++;
    const failed = errors.includes(call.outcome);
    if (failed) {
      this.errors++;
    } else if (this.lastWasError && call.outcome === 'ok') {
      this.recovered++;
    }

    if (call.outcome !== 'not_executed') {
      this.lastWasError = failed;
    }

    this.stage.apply(call);
    if (this.referenceIndex < this.referenceSteps.length) {
      this.reference.apply(this.referenceSteps[this.referenceIndex++]);
      if (this.referenceIndex === this.referenceSteps.length) {
        this.reference.finish(true);
        byId('ref-note').textContent = `solved in ${this.referenceSteps.length} calls`;
      }
    }

    const row = this.row(call.outcome === 'ok' ? 'ok' : failed ? 'error' : 'info');
    row.innerHTML = '<span class="n"></span><code></code><span class="r"></span>';
    row.querySelector('.n').textContent = this.calls;
    row.querySelector('code').textContent = formatCall(call);
    row.querySelector('.r').textContent = call.outcome === 'ok' ? call.result ?? '' : `${call.outcome.replace('_', ' ')}: ${call.result ?? ''}`;
    row.title = call.result ?? '';
    if (call.outcome === 'injected_fault') {
      this.flash('Injected fault: the tool failed');
    } else if (call.outcome === 'injected_timeout') {
      this.flash('Injected fault: the tool did not answer in time');
    } else if (failed) {
      this.flash(`Invalid call: ${call.errorCategory ?? call.outcome.replace('_', ' ')}`, true);
    }

    this.note('asking the model');
    this.render();
  }

  end(record) {
    // the record is the authority for the totals
    this.requests = record.requests;
    this.calls = record.calls;
    this.errors = record.errorEvents;
    this.recovered = record.recoveredErrors;
    this.tokensIn = record.inputTokens;
    this.tokensOut = record.outputTokens;
    this.elapsedMs = record.wallTimeSeconds * 1000;
    this.stage.finish(record.success);
    this.render();
    this.note(record.endReason.replace('_', ' '));

    const ratio = record.referenceCalls > 0 ? record.calls / record.referenceCalls : 0;
    const banner = byId('banner');
    banner.hidden = false;
    banner.className = `banner ${record.success ? 'good' : 'bad'}`;
    banner.innerHTML = '<strong></strong><span></span>';
    banner.querySelector('strong').textContent = record.success ? 'Solved, checked by the environment.' : 'Not solved.';
    banner.querySelector('span').textContent = record.success
      ? `${record.calls} tool calls against ${record.referenceCalls} of the reference algorithm (${ratio.toFixed(2)}x), `
        + `${record.requests} model requests, ${record.errorEvents} errors of which ${record.recoveredErrors} recovered.`
      : `End reason: ${record.endReason.replaceAll('_', ' ')} after ${record.calls} tool calls and ${record.requests} requests.`
        + (record.error ? ` ${record.error}` : '');
  }

  failure(message) {
    const banner = byId('banner');
    banner.hidden = false;
    banner.className = 'banner bad';
    banner.textContent = message;
    this.note('stopped');
  }

  tick(milliseconds) {
    this.elapsedMs = milliseconds;
    byId('c-time').textContent = `${(this.elapsedMs / 1000).toFixed(1)} s`;
  }

  note(text) {
    byId('lane-note').textContent = text;
  }

  flash(text, warning = false) {
    const flash = this.flashElement;
    flash.textContent = text;
    flash.classList.toggle('warn', warning);
    flash.classList.add('show');
    clearTimeout(this.flashTimer);
    this.flashTimer = setTimeout(() => flash.classList.remove('show'), Math.max(500, 1100 / this.speed));
  }

  row(kind) {
    const row = document.createElement('li');
    row.className = kind;
    this.stream.append(row);
    this.stream.scrollTop = this.stream.scrollHeight;
    return row;
  }

  render() {
    byId('c-requests').textContent = number(this.requests);
    byId('c-calls').textContent = number(this.calls);
    byId('c-errors').textContent = `${this.errors} / ${this.recovered}`;
    byId('c-tokens').textContent = `${number(this.tokensIn)} / ${number(this.tokensOut)}`;
    byId('c-time').textContent = `${(this.elapsedMs / 1000).toFixed(1)} s`;
    const budget = this.instance?.callBudget ?? 1;
    byId('budget-fill').style.width = `${Math.min(100, 100 * this.calls / budget)}%`;
  }
}
