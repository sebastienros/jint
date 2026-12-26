// The code editor of the playground: CodeMirror with JavaScript support, in the colors of the site. The bundle step in
// douze.yml turns this file and the packages of package-lock.json into assets/playground/editor.js.
/*! CodeMirror, Lezer, style-mod, crelt, w3c-keyname and find-cluster-break: Copyright (C) Marijn Haverbeke and others, MIT license, https://codemirror.net */
import { Decoration, EditorView, keymap } from "@codemirror/view";
import { EditorState, Prec, StateEffect, StateField } from "@codemirror/state";
import { basicSetup } from "codemirror";
import { indentWithTab } from "@codemirror/commands";
import { javascript } from "@codemirror/lang-javascript";
import { HighlightStyle, syntaxHighlighting } from "@codemirror/language";
import { tags } from "@lezer/highlight";

// A tag also stands for the more specific ones, such as keyword for controlKeyword.
const highlight = HighlightStyle.define([
  { tag: tags.keyword, color: "light-dark(#cf222e, #ff7b72)" },
  { tag: [tags.string, tags.regexp], color: "light-dark(#0a3069, #a5d6ff)" },
  { tag: [tags.number, tags.bool, tags.null, tags.atom, tags.propertyName], color: "light-dark(#0550ae, #79c0ff)" },
  { tag: tags.comment, color: "light-dark(#59636e, #8b949e)", fontStyle: "italic" },
  { tag: [tags.function(tags.variableName), tags.function(tags.propertyName)], color: "light-dark(#8250df, #d2a8ff)" },
  { tag: [tags.className, tags.typeName], color: "light-dark(#953800, #ffa657)" }
]);

const tint = (color, percent) => `color-mix(in srgb, var(${color}) ${percent}%, transparent)`;

const theme = EditorView.theme({
  "&": { height: "100%", backgroundColor: "var(--background)", color: "var(--text)" },
  "&.cm-focused": { outline: "none" },
  ".cm-scroller": { fontFamily: "inherit", lineHeight: "inherit" },
  ".cm-content": { padding: ".5rem 0" },
  ".cm-cursor, .cm-dropCursor": { borderLeftColor: "var(--text)" },
  ".cm-gutters": { border: "none", backgroundColor: "var(--background)", color: "var(--muted)" },
  ".cm-activeLineGutter": { backgroundColor: "transparent", color: "var(--text)" },
  ".cm-activeLine, .cm-foldPlaceholder": { backgroundColor: tint("--text", 5) },
  ".cm-foldPlaceholder": { border: "none", color: "inherit" },
  ".cm-pg-error-line": { backgroundColor: "var(--pg-danger-soft)" },
  ".cm-selectionBackground, &.cm-focused > .cm-scroller > .cm-selectionLayer .cm-selectionBackground": { background: tint("--accent", 30) },
  "&.cm-focused .cm-matchingBracket, .cm-searchMatch.cm-searchMatch-selected": { backgroundColor: tint("--accent", 40) },
  ".cm-selectionMatch, .cm-searchMatch, .cm-snippetField": { backgroundColor: tint("--accent", 18) },
  // The list of completions and the search
  ".cm-tooltip": { border: "1px solid var(--control)", backgroundColor: "var(--background)", color: "inherit" },
  ".cm-tooltip.cm-tooltip-autocomplete > ul": { fontFamily: "inherit" },
  ".cm-tooltip-autocomplete > ul > li[aria-selected]": { background: tint("--accent", 30), color: "inherit" },
  ".cm-panels": { backgroundColor: "var(--surface)", color: "inherit", fontFamily: "var(--font)" },
  ".cm-panels-bottom": { borderTop: "1px solid var(--border)" },
  ".cm-textfield, .cm-button, .cm-button:active": { border: "1px solid var(--control)", borderRadius: "6px", background: "var(--background)", color: "inherit", font: "inherit" },
  // Forced colors remove backgrounds.
  "@media (forced-colors: active)": {
    ".cm-pg-error-line, .cm-tooltip-autocomplete > ul > li[aria-selected]": { outline: "1px solid Highlight", outlineOffset: "-1px" }
  }
});

const setErrorLine = StateEffect.define();

// The line of the last error. An edit clears it, because the error may be on another line then, or gone.
const errorLine = StateField.define({
  create: () => Decoration.none,
  update(value, { state, effects, docChanged }) {
    const effect = effects.find(effect => effect.is(setErrorLine));
    if (!effect) {
      return docChanged ? Decoration.none : value;
    }
    return effect.value >= 1 && effect.value <= state.doc.lines
      ? Decoration.set(Decoration.line({ class: "cm-pg-error-line" }).range(state.doc.line(effect.value).from))
      : Decoration.none;
  },
  provide: field => EditorView.decorations.from(field)
});

/** Creates the editor in parent. onChange is called after each edit, onRun on Ctrl+Enter or Cmd+Enter. */
export function createEditor(parent, { code, onChange, onRun }) {
  const createState = doc => EditorState.create({
    doc,
    extensions: [
      Prec.highest(keymap.of([{ key: "Mod-Enter", run: () => { onRun(); return true; } }])),
      basicSetup,
      keymap.of([indentWithTab]),
      javascript(),
      syntaxHighlighting(highlight),
      theme,
      errorLine,
      EditorView.contentAttributes.of({ "aria-label": "JavaScript code", "aria-describedby": "pg-hint" }),
      EditorView.updateListener.of(update => {
        if (update.docChanged) {
          onChange();
        }
      })
    ]
  });
  const view = new EditorView({ parent, state: createState(code) });

  return {
    getCode: () => view.state.doc.toString(),
    /** Replaces the code. With undoable, Ctrl+Z brings the last one back. */
    setCode(value, { undoable = false } = {}) {
      if (undoable) {
        view.dispatch({ changes: { from: 0, to: view.state.doc.length, insert: value }, selection: { anchor: 0 }, scrollIntoView: true });
      } else {
        view.setState(createState(value));
      }
    },
    /** Marks the line of an error, or none with null. */
    markError(line) {
      view.dispatch({ effects: setErrorLine.of(line) });
    },
    goToLine(line) {
      if (line >= 1 && line <= view.state.doc.lines) {
        view.dispatch({ selection: { anchor: view.state.doc.line(line).from }, scrollIntoView: true });
        view.focus();
      }
    }
  };
}
