// The Compare tab: the output of each engine as lines of text, aligned so that a line one engine printed and the
// other did not shows as a gap rather than shifting every following line. Pure functions, tested by
// docs/scripts/playground-state.test.mjs.

const MAX_ALIGNED = 2000;

/** A run's console lines and outcome as text lines, or null while the run has not finished. */
export function outputLines(run) {
  if (!run || !run.result || run.status === "running") {
    return null;
  }
  const lines = run.lines.map(line => "  ".repeat(line.depth) + line.text);
  const result = run.result;
  if (result.status === "ok") {
    lines.push("⇒ " + result.value);
  } else if (result.status === "error") {
    lines.push("Uncaught " + result.error);
  } else {
    lines.push("[" + result.status + "]");
  }
  return lines;
}

// The longest common subsequence of a and b, as aligned rows: equal lines side by side, and between them the lines
// only one side has, paired up so that a changed line shows next to its counterpart.
function align(a, b) {
  const n = a.length;
  const m = b.length;
  const table = new Uint32Array((n + 1) * (m + 1));
  const at = (i, j) => i * (m + 1) + j;
  for (let i = n - 1; i >= 0; i--) {
    for (let j = m - 1; j >= 0; j--) {
      table[at(i, j)] = a[i] === b[j] ? table[at(i + 1, j + 1)] + 1 : Math.max(table[at(i + 1, j)], table[at(i, j + 1)]);
    }
  }

  const rows = [];
  let removed = [];
  let added = [];
  const flush = () => {
    for (let k = 0; k < Math.max(removed.length, added.length); k++) {
      rows.push({ left: removed[k] ?? null, right: added[k] ?? null, diff: true });
    }
    removed = [];
    added = [];
  };
  let i = 0;
  let j = 0;
  while (i < n && j < m) {
    if (a[i] === b[j]) {
      flush();
      rows.push({ left: a[i], right: b[j], diff: false });
      i++;
      j++;
    } else if (table[at(i + 1, j)] >= table[at(i, j + 1)]) {
      removed.push(a[i++]);
    } else {
      added.push(b[j++]);
    }
  }
  while (i < n) removed.push(a[i++]);
  while (j < m) added.push(b[j++]);
  flush();
  return rows;
}

// Line by line, for outputs too long to align.
function zip(a, b) {
  const rows = [];
  for (let k = 0; k < Math.max(a.length, b.length); k++) {
    const left = a[k] ?? null;
    const right = b[k] ?? null;
    rows.push({ left, right, diff: left !== right });
  }
  return rows;
}

/** { ready, same, differences, rows: [{ left, right, diff }] }; ready is false until both outputs are known. */
export function compareOutputs(left, right) {
  if (!left || !right) {
    return { ready: false, same: false, differences: 0, rows: [] };
  }
  const rows = left.length <= MAX_ALIGNED && right.length <= MAX_ALIGNED ? align(left, right) : zip(left, right);
  const differences = rows.filter(row => row.diff).length;
  return { ready: true, same: differences === 0, differences, rows };
}
