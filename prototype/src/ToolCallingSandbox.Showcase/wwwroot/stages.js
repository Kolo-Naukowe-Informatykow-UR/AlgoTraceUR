// visual stages of the hidden state; a stage applies executed tool calls the way the environment does

export function createStage(element, instance, compact) {
  element.replaceChildren();
  switch (instance.family) {
    case 'sort': return new SortStage(element, instance, compact);
    case 'search': return new SearchStage(element, instance, compact);
    case 'hanoi': return new HanoiStage(element, instance, compact);
    default: throw new Error(`unknown family ${instance.family}`);
  }
}

// arguments of a call as an object, numbers parsed
export function callArguments(call) {
  try {
    return JSON.parse(call.arguments || '{}') ?? {};
  } catch {
    return {};
  }
}

const position = value => (typeof value === 'number' || typeof value === 'string') && /^-?\d+$/.test(String(value))
  ? Number(value) : NaN;

function element(tag, className, parent) {
  const item = document.createElement(tag);
  item.className = className;
  parent.append(item);
  return item;
}

class SortStage {
  constructor(root, instance, compact) {
    this.items = [...instance.items];
    this.bars = new Map();
    const count = this.items.length;
    const max = Math.max(...this.items);
    for (const value of this.items) {
      const bar = element('div', 'bar', root);
      bar.style.height = `${14 + 86 * value / max}%`;
      bar.style.width = `calc(${100 / count}% - ${compact ? 4 : 8}px)`;
      element('span', '', bar).textContent = value;
      this.bars.set(value, bar);
    }

    this.gap = compact ? 2 : 4;
    this.layout();
  }

  layout() {
    const count = this.items.length;
    this.items.forEach((value, index) => {
      this.bars.get(value).style.left = `calc(${100 * index / count}% + ${this.gap}px)`;
    });
  }

  valid(index) {
    return Number.isInteger(index) && index >= 0 && index < this.items.length;
  }

  apply(call) {
    for (const bar of this.bars.values()) {
      bar.classList.remove('cmp', 'swap', 'bad');
    }

    const args = callArguments(call);
    const i = position(args.i);
    const j = position(args.j);
    const touched = [i, j].filter(index => this.valid(index)).map(index => this.bars.get(this.items[index]));
    if (call.outcome !== 'ok') {
      touched.forEach(bar => bar.classList.add('bad'));
      return;
    }

    if (call.name === 'compare') {
      touched.forEach(bar => bar.classList.add('cmp'));
    } else if (call.name === 'swap' && call.stateChanged && touched.length === 2) {
      [this.items[i], this.items[j]] = [this.items[j], this.items[i]];
      this.layout();
      touched.forEach(bar => bar.classList.add('swap'));
    }
  }

  finish(success) {
    this.items.forEach((value, index) => {
      const bar = this.bars.get(value);
      bar.classList.remove('cmp', 'swap', 'bad');
      setTimeout(() => bar.classList.add(success ? 'done' : 'wrong'), index * 70);
    });
  }
}

class SearchStage {
  constructor(root, instance, compact) {
    this.values = instance.values;
    this.reads = 0;
    this.compact = compact;
    const count = this.values.length;
    const max = Math.max(...this.values);
    const gap = count > 40 ? 1 : compact ? 2 : 4;
    this.bars = this.values.map((value, index) => {
      const bar = element('div', 'bar', root);
      bar.style.height = `${8 + 82 * value / max}%`;
      bar.style.width = `calc(${100 / count}% - ${gap}px)`;
      bar.style.left = `calc(${100 * index / count}% + ${gap / 2}px)`;
      bar.title = `a[${index}] = ${value}`;
      if (count <= 31 && !compact) {
        element('span', '', bar).textContent = value;
      }

      return bar;
    });
    const line = element('div', 'target-line', root);
    line.style.bottom = `${8 + 82 * instance.target / max}%`;
    element('span', '', line).textContent = `target ${instance.target}`;
  }

  apply(call) {
    const index = position(callArguments(call).index);
    const bar = Number.isInteger(index) && index >= 0 && index < this.bars.length ? this.bars[index] : null;
    this.bars.forEach(item => item.classList.remove('now', 'bad'));
    if (!bar) {
      return;
    }

    if (call.outcome !== 'ok') {
      bar.classList.add('bad');
      return;
    }

    if (call.name === 'read') {
      bar.classList.add('read', 'now');
      this.reads++;
      if (!this.compact && this.bars.length <= 31) {
        element('span', 'order', bar).textContent = this.reads;
      }
    } else if (call.name === 'answer' && call.stateChanged) {
      bar.classList.add('answer');
      this.answer = bar;
    }
  }

  finish(success) {
    if (this.answer && !success) {
      this.answer.classList.replace('answer', 'wrong');
    }
  }
}

class HanoiStage {
  constructor(root, instance, compact) {
    this.root = root;
    this.count = instance.disks;
    this.pegs = [[], [], []];
    this.duration = 420;
    this.diskHeight = compact ? 12 : Math.min(36, 220 / this.count);
    element('div', 'peg-base', root);
    for (let peg = 0; peg < 3; peg++) {
      const rod = element('div', 'peg', root);
      rod.style.left = `${this.center(peg)}%`;
      rod.style.height = `${this.diskHeight * (this.count + 1.5)}px`;
      if (!compact) {
        const label = element('div', 'peg-label', root);
        label.style.left = `${this.center(peg)}%`;
        label.textContent = `peg ${peg}`;
      }
    }

    this.rods = [...root.querySelectorAll('.peg')];
    this.disks = new Map();
    for (let disk = this.count; disk >= 1; disk--) {
      const item = element('div', 'disk', root);
      item.style.width = `${8 + 22 * disk / this.count}%`;
      item.style.height = `${this.diskHeight - 2}px`;
      if (!compact) {
        item.textContent = disk;
      }

      this.disks.set(disk, item);
      this.pegs[0].push(disk);
      this.place(disk, 0, this.pegs[0].length - 1);
    }
  }

  center(peg) {
    return 100 * (2 * peg + 1) / 6;
  }

  bottom(level) {
    return 8 + level * this.diskHeight;
  }

  place(disk, peg, level) {
    const item = this.disks.get(disk);
    item.style.left = `${this.center(peg)}%`;
    item.style.bottom = `${this.bottom(level)}px`;
  }

  apply(call) {
    this.rods.forEach(rod => rod.classList.remove('bad'));
    const args = callArguments(call);
    const from = position(args.from);
    const to = position(args.to);
    if (call.outcome !== 'ok') {
      [from, to].filter(peg => peg >= 0 && peg <= 2).forEach(peg => this.rods[peg].classList.add('bad'));
      return;
    }

    if (call.name !== 'move' || !call.stateChanged) {
      return;
    }

    const disk = this.pegs[from].pop();
    this.pegs[to].push(disk);
    const item = this.disks.get(disk);
    const top = `${this.bottom(this.count + 1)}px`;
    const start = { left: `${this.center(from)}%`, bottom: `${this.bottom(this.pegs[from].length)}px` };
    const end = { left: `${this.center(to)}%`, bottom: `${this.bottom(this.pegs[to].length - 1)}px` };
    this.place(disk, to, this.pegs[to].length - 1);
    this.disks.forEach(other => other.classList.remove('moved'));
    item.classList.add('moved');
    item.animate([start, { left: start.left, bottom: top }, { left: end.left, bottom: top }, end],
      { duration: this.duration, easing: 'ease-in-out' });
  }

  finish(success) {
    this.disks.forEach((item, disk) => {
      item.classList.remove('moved');
      setTimeout(() => item.classList.add(success ? 'done' : 'wrong'), (this.count - disk) * 90);
    });
  }
}

// the call sequence of the reference algorithm of the sandbox, final tool included
export function referenceCalls(instance) {
  const calls = [];
  const add = (name, args, stateChanged) =>
    calls.push({ name, arguments: JSON.stringify(args), outcome: 'ok', stateChanged });
  if (instance.family === 'sort') {
    // insertion sort on neighbours
    const items = [...instance.items];
    for (let i = 1; i < items.length; i++) {
      for (let j = i; j > 0; j--) {
        add('compare', { i: j - 1, j }, false);
        if (items[j - 1] < items[j]) {
          break;
        }

        add('swap', { i: j - 1, j }, true);
        [items[j - 1], items[j]] = [items[j], items[j - 1]];
      }
    }

    add('finish', {}, true);
  } else if (instance.family === 'search') {
    // binary search
    let low = 0;
    let high = instance.values.length - 1;
    let found = 0;
    while (low <= high) {
      const middle = Math.floor((low + high) / 2);
      add('read', { index: middle }, false);
      found = middle;
      if (instance.values[middle] === instance.target) {
        break;
      }

      if (instance.values[middle] < instance.target) {
        low = middle + 1;
      } else {
        high = middle - 1;
      }
    }

    add('answer', { index: found }, true);
  } else {
    const solve = (disks, from, to, via) => {
      if (disks === 0) {
        return;
      }

      solve(disks - 1, from, via, to);
      add('move', { from, to }, true);
      solve(disks - 1, via, to, from);
    };
    solve(instance.disks, 0, 2, 1);
    add('finish', {}, true);
  }

  return calls;
}
