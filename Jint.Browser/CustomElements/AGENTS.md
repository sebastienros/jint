# Custom elements

Governs `CustomElements/`: the registry, the constructors and the reactions.

- The registry belongs to one engine, so definitions end with the document.
- **Watch nothing before the first `define`.** Until then no reaction is possible, and every page would pay for each
  change. `CustomElementMutationWatchTests` holds this.
- Reactions run after the complete native operation and before the mutator returns to script (`DomFailures.GuardMutation`).
  Each drain takes the current queue and leaves a new one for nested calls.
- An undefined element with a valid custom name is an `HTMLElement`, not an `HTMLUnknownElement`.
- A clone keeps the element's `is` value, which can differ from its `is` attribute.
- `super()` returns the element that is being upgraded. A second call for the same element is refused.
