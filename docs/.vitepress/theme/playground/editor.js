// The playground's code editor: CodeMirror 6 with JavaScript support, colored with the site's theme variables so that
// it follows the light and dark modes, and a marker on the line of the last error.
import { EditorView, Decoration, keymap } from "@codemirror/view";
import { EditorState, Prec, StateEffect, StateField } from "@codemirror/state";
import { basicSetup } from "codemirror";
import { indentWithTab } from "@codemirror/commands";
import { javascript } from "@codemirror/lang-javascript";
import { HighlightStyle, syntaxHighlighting } from "@codemirror/language";
import { tags } from "@lezer/highlight";

const highlight = HighlightStyle.define([
  { tag: [tags.keyword, tags.modifier, tags.controlKeyword, tags.operatorKeyword, tags.definitionKeyword, tags.moduleKeyword], color: "var(--pg-token-keyword)" },
  { tag: [tags.string, tags.special(tags.string), tags.regexp], color: "var(--pg-token-string)" },
  { tag: [tags.number, tags.bool, tags.null, tags.atom], color: "var(--pg-token-number)" },
  { tag: [tags.comment, tags.lineComment, tags.blockComment], color: "var(--pg-token-comment)", fontStyle: "italic" },
  { tag: [tags.function(tags.variableName), tags.function(tags.propertyName), tags.function(tags.definition(tags.variableName))], color: "var(--pg-token-function)" },
  { tag: [tags.className, tags.typeName, tags.definition(tags.className)], color: "var(--pg-token-type)" },
  { tag: [tags.propertyName, tags.definition(tags.propertyName)], color: "var(--pg-token-property)" },
  { tag: [tags.self, tags.special(tags.variableName)], color: "var(--pg-token-keyword)" },
  { tag: [tags.operator, tags.punctuation, tags.bracket], color: "var(--vp-c-text-2)" },
  { tag: tags.invalid, color: "var(--vp-c-danger-1)" }
]);

const theme = EditorView.theme({
  "&": {
    height: "100%",
    backgroundColor: "var(--vp-c-bg)",
    color: "var(--vp-c-text-1)",
    fontSize: "14px"
  },
  "&.cm-focused": { outline: "none" },
  ".cm-scroller": { fontFamily: "var(--vp-font-family-mono)", lineHeight: "1.6" },
  ".cm-content": { caretColor: "var(--vp-c-brand-1)", padding: "8px 0" },
  ".cm-cursor, .cm-dropCursor": { borderLeftColor: "var(--vp-c-brand-1)" },
  ".cm-gutters": { backgroundColor: "var(--vp-c-bg)", color: "var(--vp-c-text-3)", border: "none" },
  ".cm-activeLineGutter": { backgroundColor: "transparent", color: "var(--vp-c-text-1)" },
  ".cm-activeLine": { backgroundColor: "var(--vp-c-default-soft)" },
  "&.cm-focused > .cm-scroller > .cm-selectionLayer .cm-selectionBackground, .cm-selectionBackground, ::selection": { backgroundColor: "var(--vp-c-brand-soft) !important" },
  ".cm-matchingBracket": { backgroundColor: "var(--vp-c-brand-soft)", outline: "none" },
  ".cm-searchMatch": { backgroundColor: "var(--vp-c-warning-soft)" },
  ".cm-tooltip": { backgroundColor: "var(--vp-c-bg-elv)", border: "1px solid var(--vp-c-divider)", color: "var(--vp-c-text-1)" },
  ".cm-tooltip-autocomplete > ul > li[aria-selected]": { backgroundColor: "var(--vp-c-brand-soft)", color: "var(--vp-c-text-1)" },
  ".cm-panels": { backgroundColor: "var(--vp-c-bg-soft)", color: "var(--vp-c-text-1)" },
  ".cm-pg-error-line": { backgroundColor: "var(--vp-c-danger-soft)" },
  ".cm-foldPlaceholder": { backgroundColor: "var(--vp-c-default-soft)", border: "none", color: "var(--vp-c-text-2)" }
});

const setErrorLine = StateEffect.define();
const errorLineDecoration = Decoration.line({ class: "cm-pg-error-line" });

// The line of the last error; any edit clears it, since it may no longer point at the right line.
const errorLine = StateField.define({
  create: () => Decoration.none,
  update(value, transaction) {
    for (const effect of transaction.effects) {
      if (effect.is(setErrorLine)) {
        if (effect.value === null || effect.value > transaction.state.doc.lines) {
          return Decoration.none;
        }
        const line = transaction.state.doc.line(effect.value);
        return Decoration.set([errorLineDecoration.range(line.from)]);
      }
    }
    return transaction.docChanged ? Decoration.none : value;
  },
  provide: field => EditorView.decorations.from(field)
});

/**
 * Creates the editor in parent. onChange receives the code after each edit, onRun is called on Ctrl+Enter or
 * Cmd+Enter. Returns { getCode, setCode, markError, goToLine, destroy }.
 */
export function createEditor(parent, { code, onChange, onRun }) {
  const view = new EditorView({
    parent,
    state: EditorState.create({
      doc: code,
      extensions: [
        Prec.highest(keymap.of([{ key: "Mod-Enter", run: () => { onRun(); return true; } }])),
        basicSetup,
        keymap.of([indentWithTab]),
        javascript(),
        syntaxHighlighting(highlight),
        theme,
        errorLine,
        EditorView.contentAttributes.of({ "aria-label": "JavaScript code" }),
        EditorView.updateListener.of(update => {
          if (update.docChanged) {
            onChange(update.state.doc.toString());
          }
        })
      ]
    })
  });

  return {
    getCode: () => view.state.doc.toString(),
    setCode(value) {
      if (value !== view.state.doc.toString()) {
        view.dispatch({ changes: { from: 0, to: view.state.doc.length, insert: value } });
      }
    },
    markError(line) {
      view.dispatch({ effects: setErrorLine.of(line) });
    },
    goToLine(number) {
      if (number < 1 || number > view.state.doc.lines) {
        return;
      }
      const line = view.state.doc.line(number);
      view.dispatch({ selection: { anchor: line.from }, scrollIntoView: true });
      view.focus();
    },
    destroy: () => view.destroy()
  };
}
