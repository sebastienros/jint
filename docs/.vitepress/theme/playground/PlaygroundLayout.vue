<script setup>
// The layout of playground.md (`layout: playground`): the playground is rendered in the browser only, since it
// needs workers, an editor and the URL fragment, none of which exist while VitePress pre-renders the page.
import Playground from "./Playground.vue";
</script>

<template>
  <ClientOnly>
    <Playground />
  </ClientOnly>
</template>
