# Events, activation, focus and input

Governs `Events/`: the events a page can hear, activation, focus, the mouse, touch, the keyboard and editing.

## Which point raises which event

Script hears only Jint events, sent through the engine's dispatcher at the points below. Native state (checked, selected,
attributes) is changed by the algorithm that also fires the events, not by a raw write.

| Point | Fires | Where |
| --- | --- | --- |
| the parse ends | `readystatechange`, `DOMContentLoaded` (document), `load` (window) | `Runtime/Parsing/ParserDriver` |
| a click's activation | `input` and `change` (checkbox, radio, `<option>`), `submit`, `reset`, `toggle`, a forwarded `click` | `ActivationBehaviors` |
| a form submits or resets | `invalid` at each failing control, `submit` and `reset` (both cancelable) | `FormSubmission` |
| focus moves | `blur`, `focusout`, `focus`, `focusin`, and `change` for a control the user edited | `FocusController` |
| a key edits text | `keydown`, `keypress`, `beforeinput` (cancelable), `input`, `keyup` | `InputDispatcher`, `TextEditing`, `ContentEditing` |
| a popover shows or hides | `beforetoggle` (cancelable when showing), then a queued `toggle` | `Dom/BrowserPopovers` |
| a dialog opens or closes | `beforetoggle` (cancelable when opening), then a queued `toggle`; a queued `close` | `Dom/BrowserDialogState` |
| the selection moves | a queued `selectionchange` | `SelectionChange` |
| the mouse drags a draggable element | `dragstart`, `drag`, `dragenter`, `dragover`, `dragleave`, `drop`, `dragend` | `InputDispatcher.Drag` |
| a client drives a touch | `touchstart`, `touchmove`, `touchend`, `touchcancel`, and the mouse events of a tap | `InputDispatcher.Touch` |

- After each listener, run a microtask checkpoint. `Runtime/AnimationFrameLane` does it by hand, because one frame calls
  many listeners.
- `toggle`, `selectionchange`, a dialog's `close` and a control's `select` are queued, as their specifications say. Pump
  before you assert.
- `selectionchange` goes to the document for its own selection. For an `<input>` or `<textarea>` it goes to the control, and
  bubbles.
- An event interface may exist although nothing fires it, for a page that constructs one. The class says which state is
  missing.

## Activation and focus

- Following a link, submitting a form and opening a file chooser leave the DOM. They go to `BrowserActivationHost`.
- An element that is not rendered cannot take focus.
- Selectors and style sheets read the focus, press, hover and target of the page. Keep no second focus model.
- A caller that stands in for a user passes its `FocusOrigin`. It decides `:focus-visible`.
- **Events from `InputDispatcher` are trusted, because a client stands in for a user.** `element.click()` is not, and its
  default action still runs.
- New input that is a press, a key or the end of a touch calls `BrowserEventRealm.NoteUserActivation` before its event. Input
  of the protocol runs while a document loads, that of a `Page` method waits for the load.
- Handler attributes such as `onclick` need no subscription: the slot compares the attribute's text when it is used.
  `<body onload>` is the exception. It is installed when the parse ends.

## Forms

- `FormSubmission` ends where a canceled `submit` returns. `Runtime/FormSubmitter` does the rest.
- Two flags stop a form from submitting inside its own submission: *firing submission events* covers validation and
  `submit`, *constructing entry list* covers `formdata`. `form.submit()` looks at the second only.
- Validation comes before `submit`, and `form.submit()` skips both. Ask `willValidate` before `validity`: it excludes
  buttons and disabled controls.
- A submission sets the user validity of every control before it validates. So does a change that a user commits
  (`TextEditing.CommitUserChange`), and a trusted click on a checkbox or radio button, before `input`. A reset clears it.
- A script's `click()`, `checkValidity()` and `form.submit()` do not set it, and neither does a script's write.
- The entry list and `formdata` come before the method and the action are read: a listener can change both.
- Use `HtmlFormOwner.ControlsOf(form)` for submission and validation. `form.elements` leaves out image inputs.
- **An image button's coordinate is measured by the hit test of the release, before any listener runs**, for a click and
  for a tap. A listener may move or remove the button.
- That coordinate is a position in the flat box, so it can be larger than the image. Do not clamp it.

## Touch

- The contacts of a touch live on `BrowserEventRealm.Touches` and outlast the command. A contact keeps the target it started
  on.
- A tap uses the click's own helpers. No pointer event is fired for a touch.
- Touch emulation decides what a page can detect, not what a client may send.

## Keyboard and editing

- `rawKeyDown` runs the default action without inserting. `char` only inserts.
- Shift extends from the anchor, so keep `selectionDirection`.
- `maxlength` bounds what a user inserts, and nothing else.
- `change` fires on blur and on Enter in a one-line control, once per edit: when the user edited the control
  (`TextControl.ApplyUserValue`) and its value differs from the one at the focus. A script's write alone fires nothing.
- `contenteditable` edits one text node. It does not split or merge elements, so Enter does nothing there.
