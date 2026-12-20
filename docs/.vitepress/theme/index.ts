import { h } from "vue";
import { useRoute } from "vitepress";
import DefaultTheme from "vitepress/theme";
import Jint5PreviewBanner from "./Jint5PreviewBanner.vue";
import PlaygroundLayout from "./playground/PlaygroundLayout.vue";
import "./custom.css";

const previewSectionPrefixes = [
  "guide/web-apis",
  "packages/jint-htmlparser",
  "packages/jint-devtools",
  "packages/jint-browser",
  "packages/jint-browser-tool",
  "packages/jint-browser-mcp"
];

const previewReferencePages = new Set([
  "reference/web-api-features.md",
  "reference/browser-compatibility.md",
  "reference/devtools-domains.md"
]);

function isJint5PreviewPage(relativePath: string): boolean {
  return previewReferencePages.has(relativePath)
    || previewSectionPrefixes.some(prefix =>
      relativePath === `${prefix}.md` || relativePath.startsWith(`${prefix}/`));
}

export default {
  extends: DefaultTheme,
  enhanceApp({ app }) {
    // `layout: playground` in playground.md: the default theme renders a page whose layout is not one of its own
    // with the globally registered component of that name.
    app.component("playground", PlaygroundLayout);
  },
  Layout: () => {
    const route = useRoute();

    return h(DefaultTheme.Layout, null, {
      "doc-before": () => isJint5PreviewPage(route.data.relativePath)
        ? h(Jint5PreviewBanner)
        : null
    });
  }
};
