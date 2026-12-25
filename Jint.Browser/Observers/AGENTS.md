# The observers

Governs `Observers/`: `MutationObserver`, `IntersectionObserver` and `ResizeObserver`.

- `MutationObserver` delivers at a microtask checkpoint, `IntersectionObserver` and `ResizeObserver` as tasks, so that
  promises run first and `WaitForIdleAsync` sees them. Do not change a lane: pages depend on the order.
- `takeRecords()` empties the queue and leaves the delivery scheduled, because the delivery also cleans up.
- `IntersectionObserver` reports each target once, as fully visible. Otherwise lazy lists would stay empty.
- `ResizeObserver` compares sizes at the end of a turn. It uses no mutation observer: a style sheet or the viewport can
  change a size without one. A change made by a callback waits for the next task.
