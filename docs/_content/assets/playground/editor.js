// The playground's code editor: a <textarea>, so that the caret, the selection, undo, touch keyboards and screen
// readers are the browser's own, over a <pre> that shows the same text in colors. The <pre> gives both their size and
// the element around them scrolls, so the two never have to be kept at the same scroll position.
import { matchBracket, tokenize } from "./highlight.js";

const INDENT = "  ";
const PAIRS = { "(": ")", "[": "]", "{": "}", "\"": "\"", "'": "'", "`": "`" };
const CLOSERS = new Set(Object.values(PAIRS));

/**
 * Creates the editor in parent. onChange receives the code after each edit, onRun is called on Ctrl+Enter or
 * Cmd+Enter. Returns { getCode, setCode, markError, goToLine, destroy }.
 */
export function createEditor(parent, { code, onChange, onRun }) {
  const gutter = element("div", "pge-gutter");
  const layer = element("pre", "pge-layer");
  gutter.ariaHidden = layer.ariaHidden = "true";
  const input = element("textarea", "pge-input");
  Object.assign(input, { spellcheck: false, autocomplete: "off", autocapitalize: "off", wrap: "off", ariaLabel: "JavaScript code" });
  input.setAttribute("autocorrect", "off");
  const help = element("p", "sr-only");
  help.id = "pge-help";
  help.textContent = "Tab indents. To leave the editor with the keyboard, press Escape, then Tab.";
  input.setAttribute("aria-describedby", help.id);
  const body = element("div", "pge-body");
  body.append(layer, input);
  parent.classList.add("pge");
  parent.append(gutter, body, help);

  const events = new AbortController();
  const on = (target, type, listener) => target.addEventListener(type, listener, { signal: events.signal });
  let tokens = [];
  let shown = []; // the HTML of each line of the layer
  let errorLine = null;
  let tabLeaves = false;
  let applying = false;

  function render() {
    const text = input.value;
    tokens = tokenize(text);
    const lines = toLines(text, tokens);
    // Only the lines that changed: skip the equal ones at both ends.
    let start = 0;
    while (start < lines.length && start < shown.length && lines[start] === shown[start]) start++;
    let end = 0;
    while (end < lines.length - start && end < shown.length - start && lines.at(-1 - end) === shown.at(-1 - end)) end++;
    const next = layer.children[shown.length - end] ?? null;
    for (let k = start; k < shown.length - end; k++) layer.children[start].remove();
    const template = document.createElement("template");
    template.innerHTML = lines.slice(start, lines.length - end).map(line => `<div>${line}\n</div>`).join("");
    layer.insertBefore(template.content, next);
    if (lines.length !== shown.length) {
      gutter.textContent = lines.map((_, k) => k + 1).join("\n");
    }
    shown = lines;
  }

  function changed() {
    errorLine = null;
    render();
    showCaret();
    onChange(input.value);
  }

  // The line of the caret, the line of the last error and the brackets next to the caret.
  function showCaret() {
    const { value, selectionStart: from, selectionEnd: to } = input;
    const active = document.activeElement === input && from === to ? lineOf(value, from) : null;
    layer.querySelector(".pge-active")?.classList.remove("pge-active");
    layer.querySelector(".pge-error")?.classList.remove("pge-error");
    layer.children[active - 1]?.classList.add("pge-active");
    layer.children[errorLine - 1]?.classList.add("pge-error");
    if (globalThis.CSS?.highlights) {
      const pair = active === null ? null : matchBracket(value, tokens, from);
      pair ? CSS.highlights.set("pge-bracket", new Highlight(...pair.map(rangeAt))) : CSS.highlights.delete("pge-bracket");
    }
  }

  function rangeAt(offset) {
    const line = lineOf(input.value, offset);
    let rest = offset - startOfLine(input.value, offset);
    const walker = document.createTreeWalker(layer.children[line - 1], NodeFilter.SHOW_TEXT);
    let node = walker.nextNode();
    for (; node.length <= rest; node = walker.nextNode()) rest -= node.length;
    const range = new Range();
    range.setStart(node, rest);
    range.setEnd(node, rest + 1);
    return range;
  }

  // Replaces a part of the text as if it was typed, which keeps the browser's undo: there is no other way to.
  function edit(from, to, text, selectFrom = from + text.length, selectTo = selectFrom) {
    applying = true;
    input.setSelectionRange(from, to);
    const done = text === "" && from !== to ? document.execCommand("delete") : document.execCommand("insertText", false, text);
    applying = false;
    if (!done) {
      input.setRangeText(text, from, to);
      changed();
    }
    input.setSelectionRange(selectFrom, selectTo);
  }

  // Replaces the lines of the selection by what change makes of them, and keeps them selected.
  function editLines(change) {
    const { value, selectionStart: from, selectionEnd: to } = input;
    const start = startOfLine(value, from);
    const last = to > from && value[to - 1] === "\n" ? to - 1 : to;
    const end = (value.indexOf("\n", last) + 1 || value.length + 1) - 1;
    const before = value.slice(start, end);
    const after = change(before.split("\n")).join("\n");
    if (after !== before) {
      const first = after.indexOf("\n") < 0 ? after.length : after.indexOf("\n");
      const delta = first - (before.indexOf("\n") < 0 ? before.length : before.indexOf("\n"));
      const caret = Math.max(start, from + delta);
      edit(start, end, after, from === to ? caret : start, from === to ? caret : start + after.length);
    }
  }

  function toggleComment(lines) {
    const filled = lines.filter(line => line.trim());
    const commented = filled.length > 0 && filled.every(line => /^\s*\/\//.test(line));
    const indent = Math.min(...filled.map(line => line.search(/\S/)));
    return lines.map(line => !line.trim() ? line : commented ? line.replace(/\/\/ ?/, "") : line.slice(0, indent) + "// " + line.slice(indent));
  }

  on(input, "keydown", event => {
    const mod = event.ctrlKey || event.metaKey;
    if (event.key === "Enter" && mod) {
      event.preventDefault();
      onRun();
    } else if (event.key === "/" && mod) {
      event.preventDefault();
      editLines(toggleComment);
    } else if (event.key === "Tab" && !mod && !event.altKey && !tabLeaves) {
      event.preventDefault();
      const { value, selectionStart: from, selectionEnd: to } = input;
      if (event.shiftKey) {
        editLines(lines => lines.map(line => line.replace(/^(?:\t| {1,2})/, "")));
      } else if (from === to) {
        edit(from, to, INDENT.slice((from - startOfLine(value, from)) % INDENT.length));
      } else {
        editLines(lines => lines.map(line => line && INDENT + line));
      }
    }
    if (!["Shift", "Tab"].includes(event.key)) {
      tabLeaves = event.key === "Escape";
    }
  });

  // beforeinput and not keydown: it also comes from touch keyboards, which do not say which key was pressed.
  on(input, "beforeinput", event => {
    if (applying || event.isComposing) {
      return;
    }
    const { value, selectionStart: from, selectionEnd: to } = input;
    const before = value[from - 1] ?? "";
    const after = value[to] ?? "";
    const typed = event.data;
    const handle = (...change) => {
      event.preventDefault();
      edit(...change);
    };

    if (event.inputType === "insertLineBreak") {
      const line = value.slice(startOfLine(value, from), from);
      const indent = line.match(/^[ \t]*/)[0];
      const opens = /[([{]\s*$/.test(line);
      const closes = opens && PAIRS[line.trimEnd().at(-1)] === after;
      const text = "\n" + indent + (opens ? INDENT : "");
      handle(from, to, text + (closes ? "\n" + indent : ""), from + text.length);
    } else if (event.inputType === "deleteContentBackward" && from === to && PAIRS[before] && PAIRS[before] === after) {
      handle(from - 1, to + 1, "");
    } else if (event.inputType === "insertText" && typed?.length === 1) {
      const quote = PAIRS[typed] === typed;
      const line = value.slice(startOfLine(value, from), from);
      if (PAIRS[typed] && from !== to) {
        handle(from, to, typed + value.slice(from, to) + PAIRS[typed], from + 1, to + 1);
      } else if (CLOSERS.has(typed) && after === typed && before !== "\\") {
        event.preventDefault();
        input.setSelectionRange(from + 1, from + 1);
      } else if (PAIRS[typed] && /^[\s)\]},;:]?$/.test(after) && !(quote && /[\w$\\"'`]/.test(before)) && !inText(from)) {
        handle(from, to, typed + PAIRS[typed], from + 1);
      } else if (!quote && CLOSERS.has(typed) && from === to && line !== "" && !line.trim()) {
        handle(from - Math.min(INDENT.length, line.length), to, typed);
      }
    }
  });

  // Whether an offset is inside a string or a comment, where brackets and quotes come alone.
  function inText(offset) {
    return tokens.some(token => (token.type === "string" || token.type === "comment") && token.start < offset
      && (offset < token.end || (offset === token.end && input.value.startsWith("//", token.start))));
  }

  on(input, "input", changed);
  on(input, "blur", () => { tabLeaves = false; showCaret(); });
  on(document, "selectionchange", showCaret);
  // A click next to the text, under the last line for instance, goes to the editor.
  on(parent, "pointerdown", event => {
    if (event.target === gutter || event.target === parent) {
      event.preventDefault();
      input.focus();
    }
  });

  input.value = code;
  render();

  return {
    getCode: () => input.value,
    /** Replaces the code. With undoable, Ctrl+Z brings the last one back, which needs the focus for an instant. */
    setCode(value, { undoable = false } = {}) {
      if (value === input.value) {
        return;
      }
      if (undoable) {
        const focused = document.activeElement;
        input.focus({ preventScroll: true });
        edit(0, input.value.length, value, 0);
        focused === document.body ? input.blur() : focused.focus({ preventScroll: true });
      } else {
        input.value = value;
        changed();
      }
      parent.scrollTo(0, 0);
    },
    markError(line) {
      errorLine = line;
      showCaret();
    },
    goToLine(number) {
      const lines = input.value.split("\n");
      if (number < 1 || number > lines.length) {
        return;
      }
      const offset = lines.slice(0, number - 1).reduce((sum, line) => sum + line.length + 1, 0);
      input.focus({ preventScroll: true });
      input.setSelectionRange(offset, offset);
      layer.children[number - 1].scrollIntoView({ block: "nearest" });
    },
    destroy() {
      events.abort();
      parent.replaceChildren();
    }
  };
}

function element(name, className) {
  const result = document.createElement(name);
  result.className = className;
  return result;
}

const startOfLine = (text, offset) => text.lastIndexOf("\n", offset - 1) + 1;

function lineOf(text, offset) {
  let line = 1;
  for (let i = text.indexOf("\n"); i >= 0 && i < offset; i = text.indexOf("\n", i + 1)) line++;
  return line;
}

const escapeHtml = text => text.replace(/[&<>]/g, c => c === "&" ? "&amp;" : c === "<" ? "&lt;" : "&gt;");

// The HTML of each line. A token of several lines, a comment or a template, is closed and opened again at each end.
function toLines(text, tokens) {
  let html = "";
  let last = 0;
  for (const { type, start, end } of tokens) {
    if (type === "bracket") continue;
    html += escapeHtml(text.slice(last, start));
    html += escapeHtml(text.slice(start, end)).split("\n").map(part => `<span class="pge-${type}">${part}</span>`).join("\n");
    last = end;
  }
  return (html + escapeHtml(text.slice(last))).split("\n");
}
