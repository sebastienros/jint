# Agent instructions: property descriptors and lazy values

Which lazy mechanism fits which object is in [`Jint/Native/Object/AGENTS.md`](../../Native/Object/AGENTS.md).

- **A value that is computed once: `PropertyDescriptor.CreateLazy`.** After the first read or write it is an ordinary descriptor again
  and returns to the caches.
- **A value that differs on each read: override `CustomValue` with `PropertyFlag.CustomJsValue`.** Reads stay cached by descriptor;
  writes and global identifiers do not. Overriding `Get` on the object instead costs every read lane.
- **A lazy descriptor inside Jint keeps its state in `_flags` and `_value` and implements `IFieldBackedLazyDescriptor`**, or
  `RestoreGlobalSnapshot` cannot put it back to its lazy state.
