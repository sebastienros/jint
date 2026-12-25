// Adds "Open in the playground" to the JavaScript samples inside an element with the data-playground attribute.
// Loaded by _includes/theme/head.html; the page has no link without scripts, as the playground needs them too.
import { defaultOptions, encodeState } from "./state.js";

for (const figure of document.querySelectorAll("[data-playground] figure[data-language=js]")) {
  const code = figure.querySelector("[data-code]")?.dataset.code ?? figure.querySelector("code").textContent;
  const options = { ...defaultOptions(), module: figure.closest("[data-playground]").dataset.playground === "module" };
  const link = document.createElement("a");
  link.textContent = "Open in the playground";
  link.href = new URL("../../playground/#", import.meta.url).href + await encodeState({ code: code + "\n", options });
  figure.after(link);
}
