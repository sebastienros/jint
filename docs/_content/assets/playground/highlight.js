// A small JavaScript tokenizer for the colors of the playground's editor. It never fails: code that is not valid
// JavaScript still gets tokens. Pure functions, without a DOM.

const KEYWORDS = new Set(("break case catch class const continue debugger default delete do else export extends finally for "
  + "function if import in instanceof let new return super switch this throw try typeof var void while with yield await").split(" "));
const ATOMS = new Set(["true", "false", "null", "undefined", "NaN", "Infinity"]);
// Words that are keywords in some places only, with what has to follow them there.
const CONTEXTUAL = {
  async: /\s+[\w$[*#]|\s*\(/y,
  get: /\s+[\w$[#"']/y,
  set: /\s+[\w$[#"']/y,
  static: /\s*[\w$[#*{]/y,
  of: /\s+[\w$[({"'`]/y,
  as: /\s+[\w$]/y,
  from: /\s*["']/y
};
const VALUE_WORDS = new Set(["this", "super"]);

const SPACE = /\s+/y;
const COMMENT = /\/\/[^\n]*|\/\*[^]*?(?:\*\/|$)/y;
const STRING = /"(?:[^"\\\n]|\\[^])*"?|'(?:[^'\\\n]|\\[^])*'?/y;
const NUMBER = /0[xXbBoO][\da-fA-F_]+n?|(?:\d[\d_]*\.?[\d_]*|\.\d[\d_]*)(?:[eE][+-]?\d[\d_]*)?n?/y;
const NAME = /#?[\p{ID_Start}$_][\p{ID_Continue}$\u200c\u200d]*/uy;
const REGEXP = /\/(?![*/])(?:[^\\/[\n]|\\[^\n]|\[(?:[^\]\\\n]|\\[^\n])*\])+\/[a-z]*/y;
const TEMPLATE = /(?:[^`\\$]|\\[^]|\$(?!\{))*(`|\$\{|$)/y;
const CALL = /\s*(?:\?\.)?\(/y;
const KEY = /\s*:/y;

function matchAt(regexp, code, index) {
  regexp.lastIndex = index;
  return regexp.exec(code);
}

/**
 * The tokens of the code, in order: { type, start, end }. type is keyword, string, number, comment, function, type,
 * property or bracket; white space, operators and other names have no token.
 */
export function tokenize(code) {
  const tokens = [];
  const templates = []; // for each open `${`, the number of braces open inside it
  let i = 0;
  let previous = ""; // the last token that is not a comment: a word, a punctuator, or "0" for a literal
  let regexpAllowed = true;

  const add = (type, end) => {
    tokens.push({ type, start: i, end });
    i = end;
  };
  const template = start => {
    const match = matchAt(TEMPLATE, code, start);
    const open = match[1] === "${";
    add("string", match.index + match[0].length);
    if (open) templates.push(0);
    previous = open ? "{" : "0";
    regexpAllowed = open;
  };

  while (i < code.length) {
    const space = matchAt(SPACE, code, i);
    if (space) {
      i += space[0].length;
      continue;
    }
    let match = matchAt(COMMENT, code, i);
    if (match) {
      add("comment", i + match[0].length);
      continue;
    }
    if ((match = matchAt(STRING, code, i)) || (regexpAllowed && (match = matchAt(REGEXP, code, i)))) {
      const isKey = (previous === "{" || previous === ",") && matchAt(KEY, code, i + match[0].length);
      add(isKey ? "property" : "string", i + match[0].length);
      previous = "0";
      regexpAllowed = false;
      continue;
    }
    if (code[i] === "`") {
      template(i + 1);
      continue;
    }
    if ((match = matchAt(NUMBER, code, i))) {
      add("number", i + match[0].length);
      previous = "0";
      regexpAllowed = false;
      continue;
    }
    if ((match = matchAt(NAME, code, i))) {
      const word = match[0];
      const end = i + word.length;
      const member = previous === "." || previous === "?.";
      const key = (previous === "{" || previous === ",") && matchAt(KEY, code, end);
      regexpAllowed = false;
      if (!member && !key && (KEYWORDS.has(word) || (Object.hasOwn(CONTEXTUAL, word) && matchAt(CONTEXTUAL[word], code, end)))) {
        add("keyword", end);
        regexpAllowed = !VALUE_WORDS.has(word);
      } else if (!member && !key && ATOMS.has(word)) {
        add("number", end);
      } else if (previous === "class" || previous === "extends" || previous === "new") {
        add("type", end);
      } else if (matchAt(CALL, code, end)) {
        add("function", end);
      } else if (member || key || word[0] === "#") {
        add("property", end);
      } else {
        i = end;
      }
      previous = word;
      continue;
    }

    const c = code[i];
    if (c === "}" && templates.at(-1) === 0) {
      templates.pop();
      template(i + 1);
      continue;
    }
    if ("()[]{}".includes(c)) {
      if (templates.length > 0) {
        if (c === "{") templates[templates.length - 1]++;
        if (c === "}") templates[templates.length - 1]--;
      }
      add("bracket", i + 1);
      previous = c;
      // A "/" after "}" is taken for a regular expression, since a block ends more often than an object there.
      regexpAllowed = c !== ")" && c !== "]";
      continue;
    }
    previous = code.startsWith("?.", i) ? "?." : c;
    i += previous.length;
    regexpAllowed = c !== "." && previous !== "?.";
  }
  return tokens;
}

/** The offsets of the bracket before or after an offset and of its counterpart, or null. */
export function matchBracket(code, tokens, offset) {
  const brackets = tokens.filter(token => token.type === "bracket");
  const at = brackets.findIndex(token => token.start === offset - 1 || token.start === offset);
  if (at < 0) {
    return null;
  }
  const step = "([{".includes(code[brackets[at].start]) ? 1 : -1;
  let depth = 0;
  for (let k = at; k >= 0 && k < brackets.length; k += step) {
    const opens = "([{".includes(code[brackets[k].start]) ? 1 : -1;
    depth += opens * step;
    if (depth === 0) {
      const pair = code[brackets[at].start] + code[brackets[k].start];
      return ["()", "[]", "{}", ")(", "][", "}{"].includes(pair) ? [brackets[at].start, brackets[k].start] : null;
    }
  }
  return null;
}
