// small svg charts of the results view; colors follow the model, never its rank

const ns = 'http://www.w3.org/2000/svg';
export const seriesColors = ['var(--series-1)', 'var(--series-2)'];

function node(tag, attributes, parent) {
  const item = document.createElementNS(ns, tag);
  for (const [name, value] of Object.entries(attributes)) {
    item.setAttribute(name, value);
  }

  parent?.append(item);
  return item;
}

function text(content, attributes, parent) {
  const item = node('text', attributes, parent);
  item.textContent = content;
  return item;
}

function tooltip(target, content) {
  node('title', {}, target).textContent = content;
}

const percent = value => `${Math.round(value * 100)} %`;

// bar anchored to the baseline with rounded data end
function barPath(x, y, width, height) {
  const radius = Math.min(4, width / 2, height);
  return `M${x},${y + height}V${y + radius}Q${x},${y} ${x + radius},${y}H${x + width - radius}`
    + `Q${x + width},${y} ${x + width},${y + radius}V${y + height}Z`;
}

function frame(container, title, note, models) {
  const box = document.createElement('div');
  box.className = 'chart';
  box.innerHTML = '<h2></h2><p></p><div class="legend"></div>';
  box.querySelector('h2').textContent = title;
  box.querySelector('p').textContent = note;
  const legend = box.querySelector('.legend');
  models.forEach((model, index) => {
    const item = document.createElement('span');
    item.innerHTML = `<i class="swatch" style="background:${seriesColors[index]}"></i>`;
    item.append(model.modelId);
    legend.append(item);
  });
  container.append(box);
  return box;
}

// shared axes: categories on x, a linear y scale from 0 to max
function axes(svg, layout, cells, max, ticks, format) {
  const { left, top, width, height } = layout;
  for (const tick of ticks) {
    const y = top + height - height * tick / max;
    node('line', { x1: left, x2: left + width, y1: y, y2: y, stroke: '#eceef1' }, svg);
    text(format(tick), { x: left - 8, y: y + 4, 'text-anchor': 'end' }, svg);
  }

  node('line', { x1: left, x2: left + width, y1: top + height, y2: top + height, stroke: '#9aa3af' }, svg);
  const step = width / cells.length;
  cells.forEach((cell, index) => {
    const center = left + step * (index + 0.5);
    text(cell.label, { x: center, y: top + height + 18, 'text-anchor': 'middle', class: 'value' }, svg);
    if (cell.sublabel) {
      text(cell.sublabel, { x: center, y: top + height + 33, 'text-anchor': 'middle' }, svg);
    }
  });
  return step;
}

export function successChart(container, cells, models) {
  const box = frame(container, 'Success rate per task',
    'Share of valid runs solved and checked by the environment; whiskers: 95 % Wilson interval; label: successes of valid runs. Provider errors are not valid runs.',
    models);
  const layout = { left: 52, top: 18, width: 920, height: 230 };
  const svg = node('svg', { viewBox: '0 0 990 300', role: 'img' }, box);
  const step = axes(svg, layout, cells, 1, [0, 0.25, 0.5, 0.75, 1], percent);
  const barWidth = Math.min(46, step * 0.7 / models.length);
  cells.forEach((cell, index) => {
    const groupLeft = layout.left + step * (index + 0.5) - (barWidth * models.length + 2 * (models.length - 1)) / 2;
    models.forEach((model, slot) => {
      const group = cell.byModel[model.key];
      const x = groupLeft + slot * (barWidth + 2);
      const center = x + barWidth / 2;
      const base = layout.top + layout.height;
      if (!group || group.n === 0) {
        text('no valid run', { x: center + 4, y: base - 6, 'text-anchor': 'start', transform: `rotate(-90 ${center} ${base - 6})`, 'font-size': 11 }, svg);
        return;
      }

      const height = layout.height * group.rate;
      const bar = node('path', { d: barPath(x, base - height, barWidth, Math.max(height, 0.01)), fill: seriesColors[slot] }, svg);
      const low = base - layout.height * group.wilson.low;
      const high = base - layout.height * group.wilson.high;
      node('line', { x1: center, x2: center, y1: low, y2: high, stroke: '#191919', 'stroke-width': 1.5 }, svg);
      node('line', { x1: center - 5, x2: center + 5, y1: low, y2: low, stroke: '#191919', 'stroke-width': 1.5 }, svg);
      node('line', { x1: center - 5, x2: center + 5, y1: high, y2: high, stroke: '#191919', 'stroke-width': 1.5 }, svg);
      text(`${group.successes}/${group.n}`, { x: center, y: high - 6, 'text-anchor': 'middle', class: 'value' }, svg);
      const hit = node('rect', { x, y: layout.top, width: barWidth, height: layout.height, fill: 'transparent' }, svg);
      const summary = `${model.modelId}, ${cell.label} ${cell.sublabel ?? ''}: ${group.successes} of ${group.n} valid runs solved, `
        + `95 % interval ${percent(group.wilson.low)} to ${percent(group.wilson.high)}`
        + (group.providerErrors ? `, ${group.providerErrors} provider errors` : '');
      tooltip(hit, summary);
      tooltip(bar, summary);
    });
  });
}

export function efficiencyChart(container, cells, models) {
  const box = frame(container, 'Tool calls against the reference algorithm',
    'Calls of a successful run divided by the calls of the reference algorithm on the same instance; dot: median, whiskers: lowest and highest run. 1.0 is the reference.',
    models);
  const values = cells.flatMap(cell => Object.values(cell.byModel)).map(group => group.callsEfficiency?.max ?? 0);
  const max = Math.max(2, Math.ceil(Math.max(...values) * 1.15 * 2) / 2);
  const ticks = [];
  for (let tick = 0; tick <= max + 1e-9; tick += max > 4 ? 1 : 0.5) {
    ticks.push(tick);
  }

  const layout = { left: 52, top: 18, width: 920, height: 230 };
  const svg = node('svg', { viewBox: '0 0 990 300', role: 'img' }, box);
  const step = axes(svg, layout, cells, max, ticks, tick => `${tick.toFixed(1)}x`);
  const y = value => layout.top + layout.height - layout.height * value / max;
  node('line', { x1: layout.left, x2: layout.left + layout.width, y1: y(1), y2: y(1), stroke: '#191919', 'stroke-dasharray': '5 4' }, svg);
  text('reference', { x: layout.left + 6, y: y(1) - 6, 'text-anchor': 'start', class: 'value' }, svg);
  cells.forEach((cell, index) => {
    models.forEach((model, slot) => {
      const quartiles = cell.byModel[model.key]?.callsEfficiency;
      if (!quartiles) {
        return;
      }

      const x = layout.left + step * (index + 0.5) + (slot - (models.length - 1) / 2) * 22;
      node('line', { x1: x, x2: x, y1: y(quartiles.min), y2: y(quartiles.max), stroke: seriesColors[slot], 'stroke-width': 2 }, svg);
      const dot = node('circle', { cx: x, cy: y(quartiles.median), r: 6, fill: seriesColors[slot], stroke: '#fff', 'stroke-width': 2 }, svg);
      tooltip(dot, `${model.modelId}, ${cell.label} ${cell.sublabel ?? ''}: median ${quartiles.median.toFixed(2)}x, `
        + `from ${quartiles.min.toFixed(2)}x to ${quartiles.max.toFixed(2)}x of the reference calls`);
    });
  });
}
