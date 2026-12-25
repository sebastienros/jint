// The value formatter of the playground. It is evaluated as a script inside BOTH engines - Jint and the browser's - before
// the user's code runs, so console lines and results are printed by the same code on either side and the Compare tab
// shows differences between the engines, not between two printers. The completion value of this script is the
// formatter, which the host keeps; nothing is added to the global object.
//
// The output follows Node's util.inspect closely enough to be familiar. Two rules matter more than fidelity:
// - It runs no script-visible getter and no toString of the user's: properties are read through their descriptors,
//   and brands are tested with the built-ins captured below, before the user's code can replace them. The one
//   exception is an error's name and message, read as Node reads them.
// - It prints nothing that differs between engines for reasons unrelated to the language: an error is its name and
//   message without a stack, a promise is not inspected for its state.
(function () {
  "use strict";

  const call = Function.prototype.call.bind(Function.prototype.call);
  const uncurry = fn => (self, ...args) => call(fn, self, ...args);
  const getter = (proto, key) => uncurry(Object.getOwnPropertyDescriptor(proto, key).get);

  const getProto = Object.getPrototypeOf;
  const getDescriptor = Object.getOwnPropertyDescriptor;
  const ownKeys = Reflect.ownKeys;
  const isArray = Array.isArray;
  const objectToString = uncurry(Object.prototype.toString);
  const functionToString = uncurry(Function.prototype.toString);
  const symbolToString = uncurry(Symbol.prototype.toString);
  const dateGetTime = uncurry(Date.prototype.getTime);
  const dateToISOString = uncurry(Date.prototype.toISOString);
  const regExpSource = getter(RegExp.prototype, "source");
  const regExpFlags = getter(RegExp.prototype, "flags");
  const mapSize = getter(Map.prototype, "size");
  const mapEntries = uncurry(Map.prototype.entries);
  const setSize = getter(Set.prototype, "size");
  const setValues = uncurry(Set.prototype.values);
  const arrayBufferByteLength = getter(ArrayBuffer.prototype, "byteLength");
  const typedArrayProto = getProto(Uint8Array.prototype);
  const typedArrayTag = getter(typedArrayProto, Symbol.toStringTag);
  const typedArrayLength = getter(typedArrayProto, "length");
  const numberValueOf = uncurry(Number.prototype.valueOf);
  const stringValueOf = uncurry(String.prototype.valueOf);
  const booleanValueOf = uncurry(Boolean.prototype.valueOf);
  const bigintValueOf = uncurry(BigInt.prototype.valueOf);
  const iteratorNext = it => call(getProto(it).next, it);
  const stringify = JSON.stringify;
  const isIdentifier = uncurry(RegExp.prototype.test).bind(null, /^[A-Za-z_$][\w$]*$/);
  const replace = uncurry(String.prototype.replace);
  const StringCtor = String;
  const NumberCtor = Number;
  const parseIntFn = parseInt;
  const parseFloatFn = parseFloat;
  const ObjectIs = Object.is;
  const MathMax = Math.max;
  const ErrorProto = Error.prototype;

  const MAX_DEPTH = 2;
  const MAX_ITEMS = 100;
  const MAX_STRING = 10000;
  const LINE_WIDTH = 72;

  function tries(fn, value) {
    try {
      fn(value);
      return true;
    } catch {
      return false;
    }
  }

  function quote(text) {
    if (text.length > MAX_STRING) {
      text = text.slice(0, MAX_STRING) + "... " + (text.length - MAX_STRING) + " more characters";
    }
    const escaped = replace(text, /[\\'\n\r\t\u0000-\u001f\u2028\u2029]/g, c => {
      switch (c) {
        case "\\": return "\\\\";
        case "'": return "\\'";
        case "\n": return "\\n";
        case "\r": return "\\r";
        case "\t": return "\\t";
        default: return "\\u" + ("0000" + c.charCodeAt(0).toString(16)).slice(-4);
      }
    });
    return "'" + escaped + "'";
  }

  function formatNumber(n) {
    return ObjectIs(n, -0) ? "-0" : StringCtor(n);
  }

  function formatKey(key) {
    if (typeof key === "symbol") {
      return "[" + symbolToString(key) + "]";
    }
    return isIdentifier(key) ? key : quote(key);
  }

  // The value of a property read from its descriptor on the object or on its prototype chain, never through a getter.
  function dataValue(object, key) {
    for (let o = object; o !== null; o = getProto(o)) {
      const descriptor = getDescriptor(o, key);
      if (descriptor) {
        return "value" in descriptor ? descriptor.value : undefined;
      }
    }
    return undefined;
  }

  function constructorName(object) {
    const proto = getProto(object);
    if (proto === null) {
      return null;
    }
    const ctor = dataValue(proto, "constructor");
    const name = typeof ctor === "function" ? dataValue(ctor, "name") : undefined;
    return typeof name === "string" && name ? name : "Object";
  }

  function functionKind(fn) {
    let source = "";
    try {
      source = functionToString(fn);
    } catch {
      // A revoked proxy or a host function without source.
    }
    if (/^class[\s{]/.test(source)) {
      return "class";
    }
    const tag = objectToString(fn);
    if (tag === "[object AsyncFunction]") return "AsyncFunction";
    if (tag === "[object GeneratorFunction]") return "GeneratorFunction";
    if (tag === "[object AsyncGeneratorFunction]") return "AsyncGeneratorFunction";
    return "Function";
  }

  function formatFunction(fn) {
    const name = dataValue(fn, "name");
    const kind = functionKind(fn);
    if (kind === "class") {
      const base = getProto(fn);
      const baseName = typeof base === "function" ? dataValue(base, "name") : "";
      return "[class " + (name || "(anonymous)") + (baseName ? " extends " + baseName : "") + "]";
    }
    return "[" + kind + (name ? ": " + name : " (anonymous)") + "]";
  }

  // The name and the message of an error are read as Node reads them, through their getters if they have one (a
  // DOMException's are accessors on its prototype); a getter that throws reads as no value.
  function errorProperty(error, key) {
    try {
      return error[key];
    } catch {
      return undefined;
    }
  }

  function errorName(error) {
    const name = errorProperty(error, "name");
    return typeof name === "string" ? name : "Error";
  }

  function isError(value) {
    for (let o = value; o !== null; o = getProto(o)) {
      if (o === ErrorProto) {
        return true;
      }
    }
    return objectToString(value) === "[object Error]";
  }

  function fits(prefix, entries, open, close) {
    return (prefix + open + " " + entries.join(", ") + " " + close).length <= LINE_WIDTH && !entries.some(e => e.includes("\n"));
  }

  function wrap(prefix, entries, open, close, indent, grouped) {
    if (entries.length === 0) {
      return prefix + open + close;
    }
    if (!grouped && fits(prefix, entries, open, close)) {
      return prefix + open + " " + entries.join(", ") + " " + close;
    }
    const pad = "\n" + "  ".repeat(indent + 1);
    return prefix + open + pad + entries.join("," + pad) + "\n" + "  ".repeat(indent) + close;
  }

  // The items of a long array of short values, in columns, as Node's groupArrayElements lays them out: numbers are
  // aligned to the right, anything else to the left. count is how many of the entries are items (the rest, such as
  // "... more items", are kept as they are). Returns null when the items do not lend themselves to columns.
  function columns(entries, count, numeric, indent) {
    if (count <= 6) {
      return null;
    }
    const separator = 2;
    let total = 0;
    let longest = 0;
    for (let i = 0; i < count; i++) {
      total += entries[i].length + separator;
      longest = MathMax(longest, entries[i].length);
    }
    const actualMax = longest + separator;
    const breakLength = 80 - indent * 2;
    if (actualMax * 3 >= breakLength || (total / actualMax <= 5 && longest > 6)) {
      return null;
    }
    const averageBias = Math.sqrt(actualMax - total / entries.length);
    const biasedMax = MathMax(actualMax - 3 - averageBias, 1);
    const columnCount = Math.min(
      Math.round(Math.sqrt(2.5 * biasedMax * count) / biasedMax),
      Math.floor(breakLength / actualMax),
      12,
      15);
    if (columnCount <= 1) {
      return null;
    }
    const widths = [];
    for (let c = 0; c < columnCount; c++) {
      let width = 0;
      for (let j = c; j < count; j += columnCount) {
        width = MathMax(width, entries[j].length);
      }
      widths.push(width + separator);
    }
    const rows = [];
    for (let i = 0; i < count; i += columnCount) {
      const end = Math.min(i + columnCount, count);
      let row = "";
      let j = i;
      for (; j < end - 1; j++) {
        const cell = entries[j] + ", ";
        row += numeric ? cell.padStart(widths[j - i]) : cell.padEnd(widths[j - i]);
      }
      row += numeric ? entries[j].padStart(widths[j - i] - separator) : entries[j];
      rows.push(row);
    }
    return [...rows, ...entries.slice(count)];
  }

  // The own enumerable properties of an object, as "key: value" entries, skipping the index keys of array-likes.
  function propertyEntries(object, seen, depth, skipIndices) {
    const entries = [];
    for (const key of ownKeys(object)) {
      if (skipIndices && typeof key === "string" && /^(0|[1-9]\d*)$/.test(key)) {
        continue;
      }
      const descriptor = getDescriptor(object, key);
      if (!descriptor || !descriptor.enumerable) {
        continue;
      }
      let text;
      if ("value" in descriptor) {
        text = format(descriptor.value, seen, depth + 1, true);
      } else {
        text = descriptor.get ? (descriptor.set ? "[Getter/Setter]" : "[Getter]") : "[Setter]";
      }
      entries.push(formatKey(key) + ": " + text);
    }
    return entries;
  }

  function more(count) {
    return "... " + count + " more item" + (count > 1 ? "s" : "");
  }

  function formatObject(object, seen, depth) {
    if (typeof object === "function") {
      const base = formatFunction(object);
      if (depth > MAX_DEPTH) {
        return base;
      }
      seen.push(object);
      const entries = propertyEntries(object, seen, depth, false);
      seen.pop();
      return entries.length ? wrap(base + " ", entries, "{", "}", depth) : base;
    }

    if (tries(dateGetTime, object)) {
      const time = dateGetTime(object);
      return time === time ? dateToISOString(object) : "Invalid Date";
    }
    if (tries(regExpSource, object) && object !== RegExp.prototype) {
      return "/" + regExpSource(object) + "/" + regExpFlags(object);
    }
    if (isError(object)) {
      const message = errorProperty(object, "message");
      const head = errorName(object) + (message === undefined || message === "" ? "" : ": " + StringCtor(message));
      if (depth > MAX_DEPTH) {
        return "[" + head + "]";
      }
      seen.push(object);
      const entries = propertyEntries(object, seen, depth, false).filter(e => !/^(message|stack|name): /.test(e));
      seen.pop();
      return entries.length ? wrap(head + " ", entries, "{", "}", depth) : head;
    }
    if (tries(numberValueOf, object)) return "[Number: " + formatNumber(numberValueOf(object)) + "]";
    if (tries(stringValueOf, object)) return "[String: " + quote(stringValueOf(object)) + "]";
    if (tries(booleanValueOf, object)) return "[Boolean: " + booleanValueOf(object) + "]";
    if (tries(bigintValueOf, object)) return "[BigInt: " + bigintValueOf(object) + "n]";

    const name = constructorName(object);
    const tag = objectToString(object);

    if (tag === "[object Promise]") return (name === "Promise" ? "" : name + " ") + "Promise {}";
    if (tag === "[object WeakMap]" || tag === "[object WeakSet]") return tag.slice(8, -1) + " { <items unknown> }";
    if (tag === "[object Symbol]") return "[Symbol: " + symbolToString(object) + "]";

    if (depth > MAX_DEPTH) {
      if (isArray(object)) return "[Array]";
      return "[" + (name ?? "Object: null prototype") + "]";
    }

    seen.push(object);
    try {
      if (isArray(object)) {
        const length = object.length;
        const entries = [];
        let holes = 0;
        const flush = () => {
          if (holes) {
            entries.push("<" + holes + " empty item" + (holes > 1 ? "s" : "") + ">");
            holes = 0;
          }
        };
        const shown = length > MAX_ITEMS ? MAX_ITEMS : length;
        for (let i = 0; i < shown; i++) {
          const descriptor = getDescriptor(object, StringCtor(i));
          if (!descriptor) {
            holes++;
            continue;
          }
          flush();
          entries.push("value" in descriptor ? format(descriptor.value, seen, depth + 1, true) : "[Getter]");
        }
        flush();
        const items = entries.length;
        if (length > shown) entries.push(more(length - shown));
        entries.push(...propertyEntries(object, seen, depth, true));
        const prefix = name === "Array" ? "" : (name ?? "[Array: null prototype]") + "(" + length + ") ";
        const numeric = items > 0 && entries.slice(0, items).every(e => /^-?[\d.]+(e[+-]?\d+)?n?$|^NaN$|^-?Infinity$/.test(e));
        const grouped = entries.length === items || length > shown ? columns(entries, items, numeric, depth) : null;
        return grouped && !fits(prefix, entries, "[", "]") ? wrap(prefix, grouped, "[", "]", depth, true) : wrap(prefix, entries, "[", "]", depth);
      }

      const typedName = typedArrayTag(object);
      if (typedName !== undefined) {
        const length = typedArrayLength(object);
        const entries = [];
        const shown = length > MAX_ITEMS ? MAX_ITEMS : length;
        for (let i = 0; i < shown; i++) {
          const value = object[i];
          entries.push(typeof value === "bigint" ? value + "n" : formatNumber(value));
        }
        if (length > shown) entries.push(more(length - shown));
        const prefix = typedName + "(" + length + ") ";
        const grouped = columns(entries, shown, true, depth);
        return grouped && !fits(prefix, entries, "[", "]") ? wrap(prefix, grouped, "[", "]", depth, true) : wrap(prefix, entries, "[", "]", depth);
      }

      if (tries(arrayBufferByteLength, object)) {
        return (tag === "[object SharedArrayBuffer]" ? "SharedArrayBuffer" : "ArrayBuffer") + " { byteLength: " + arrayBufferByteLength(object) + " }";
      }

      if (tries(mapSize, object)) {
        const entries = [];
        const iterator = mapEntries(object);
        let count = 0;
        for (let step = iteratorNext(iterator); !step.done; step = iteratorNext(iterator)) {
          if (count++ === MAX_ITEMS) {
            entries.push(more(mapSize(object) - MAX_ITEMS));
            break;
          }
          entries.push(format(step.value[0], seen, depth + 1, true) + " => " + format(step.value[1], seen, depth + 1, true));
        }
        entries.push(...propertyEntries(object, seen, depth, false));
        return wrap((name ?? "Map") + "(" + mapSize(object) + ") ", entries, "{", "}", depth);
      }

      if (tries(setSize, object)) {
        const entries = [];
        const iterator = setValues(object);
        let count = 0;
        for (let step = iteratorNext(iterator); !step.done; step = iteratorNext(iterator)) {
          if (count++ === MAX_ITEMS) {
            entries.push(more(setSize(object) - MAX_ITEMS));
            break;
          }
          entries.push(format(step.value, seen, depth + 1, true));
        }
        entries.push(...propertyEntries(object, seen, depth, false));
        return wrap((name ?? "Set") + "(" + setSize(object) + ") ", entries, "{", "}", depth);
      }

      const entries = propertyEntries(object, seen, depth, false);
      let prefix;
      if (name === null) {
        prefix = tag === "[object Module]" ? "[Module: null prototype] " : "[Object: null prototype] ";
      } else if (name === "Object") {
        const toStringTag = dataValue(object, Symbol.toStringTag);
        prefix = typeof toStringTag === "string" && toStringTag ? "Object [" + toStringTag + "] " : "";
      } else {
        prefix = name + " ";
      }
      return wrap(prefix, entries, "{", "}", depth);
    } finally {
      seen.pop();
    }
  }

  // nested: strings are quoted inside containers and as results, printed raw as console arguments.
  function format(value, seen, depth, nested) {
    switch (typeof value) {
      case "undefined": return "undefined";
      case "boolean": return value ? "true" : "false";
      case "number": return formatNumber(value);
      case "bigint": return value + "n";
      case "string": return nested ? quote(value) : value;
      case "symbol": return symbolToString(value);
    }
    if (value === null) {
      return "null";
    }
    if (seen.includes(value)) {
      return "[Circular]";
    }
    try {
      return formatObject(value, seen, depth);
    } catch (e) {
      return "[object: inspection failed]";
    }
  }

  function inspect(value) {
    return format(value, [], 0, true);
  }

  function toNumberText(value, integer) {
    if (typeof value === "bigint") return value + "n";
    if (typeof value === "symbol") return "NaN";
    if (typeof value === "object" && value !== null) return "NaN";
    return formatNumber(integer ? parseIntFn(value) : NumberCtor(value));
  }

  // The arguments of console.log and friends: the first one, when it is a string, may hold format specifiers
  // (https://console.spec.whatwg.org/#formatter); the rest are joined with spaces.
  function formatArgs(args) {
    args = [...args];
    const parts = [];
    let index = 0;
    if (typeof args[0] === "string" && args.length > 1 && args[0].includes("%")) {
      index = 1;
      parts.push(replace(args[0], /%[sdifoOjc%]/g, spec => {
        if (spec === "%%") return "%";
        if (index >= args.length) return spec;
        const value = args[index++];
        switch (spec) {
          case "%s": return typeof value === "string" ? value : typeof value === "object" && value !== null ? format(value, [], MAX_DEPTH, true) : format(value, [], 0, false);
          case "%d":
          case "%i": return toNumberText(value, true);
          case "%f": return typeof value === "symbol" ? "NaN" : formatNumber(parseFloatFn(value));
          case "%j": try { return stringify(value); } catch { return "[Circular]"; }
          case "%c": return "";
          default: return inspect(value);
        }
      }));
    }
    for (; index < args.length; index++) {
      parts.push(format(args[index], [], 0, false));
    }
    return parts.join(" ");
  }

  // console.table, as Node prints it.
  function formatTable(data, columns) {
    if (typeof data !== "object" || data === null) {
      return formatArgs([data]);
    }
    const rows = [];
    const header = [];
    const addColumn = key => {
      if (!header.includes(key)) header.push(key);
    };
    let hasValues = false;
    const keys = isArray(data) ? [...data.keys()].map(StringCtor) : ownKeys(data).filter(k => typeof k === "string");
    for (const key of keys) {
      const descriptor = getDescriptor(data, key);
      if (!descriptor || !("value" in descriptor)) continue;
      const row = descriptor.value;
      const cells = new Map();
      if (typeof row === "object" && row !== null) {
        for (const column of ownKeys(row)) {
          if (typeof column !== "string") continue;
          const cell = getDescriptor(row, column);
          if (!cell || !cell.enumerable) continue;
          addColumn(column);
          cells.set(column, "value" in cell ? format(cell.value, [], MAX_DEPTH, true) : "[Getter]");
        }
      } else {
        hasValues = true;
        cells.set("\u0000Values", format(row, [], MAX_DEPTH, true));
      }
      rows.push([key, cells]);
    }
    let shown = isArray(columns) ? columns.map(StringCtor) : header;
    if (hasValues) shown = [...shown, "\u0000Values"];
    const titles = ["(index)", ...shown.map(c => c === "\u0000Values" ? "Values" : c)];
    const lines = rows.map(([key, cells]) => [key, ...shown.map(c => cells.get(c) ?? "")]);
    const widths = titles.map((t, i) => MathMax(t.length, ...lines.map(l => l[i].length)) + 2);
    const rule = (l, m, r) => l + widths.map(w => "─".repeat(w)).join(m) + r;
    const line = cells => "│" + cells.map((c, i) => " " + c + " ".repeat(widths[i] - c.length - 1)).join("│") + "│";
    return [
      rule("┌", "┬", "┐"),
      line(titles),
      rule("├", "┼", "┤"),
      ...lines.map(line),
      rule("└", "┴", "┘")
    ].join("\n");
  }

  // An uncaught error, as the console prints it: an Error object is its name and message.
  function formatError(value) {
    return format(value, [], 0, typeof value !== "string");
  }

  return { inspect, formatArgs, formatTable, formatError };
})()
