# Contract — the full rules

## Errors
- The catalogue is the only way to make an error that compiles: the error type has no public constructor and no string factory. An expected failure is a value returned to the caller, never thrown; an exception is for the unexpected only, and each boundary handles it once. A guard check fails on a duplicate code, a malformed code, a prefix that disagrees with its category, a gap in the numbering, a repeated message and a broken placeholder.
- The code is the only origin the caller sees; internal names (class, action) go to the log line only. The screen shows the code and the answer's reference (its error id or trace id) beside the message, so support finds the log line.

## API responses
- The success and failure shapes are the project's one envelope (Project values: API envelope), the same for every endpoint.
- Leave only through the shared response helpers. A failure is a value made from the error catalogue, and the shared helper maps it to the answer.
- The HTTP status is the status: no status, success flag, page count, internal reference, controller or action name on the wire.
- The server sends no success sentence. Confirmation text lives in the client's label file.
- A write with nothing to return answers 204; a 200 carrying `true` only repeats the status.
- Versioning and compatibility rules are written before a public contract changes.
- Never return an entity. Project to a DTO in the query.
- An unexpected exception says nothing to the caller. The detail goes to the log.
- The correlation id is the W3C trace id: the caller sends `traceparent`, every hop continues it, and no other correlation header is created. A failure answer carries the trace id in its body (Project values: API envelope). If the project has a real-time channel, a message's meta carries the originating request's trace id.
- The API documents itself. The reference page reads the OpenAPI document, so a new endpoint appears with its verb, path, parameters, schemas and failures, and no hand-kept list exists.
  - An endpoint owes the document a standard exit, or `[ProducesResponseType]` for a non-standard 2xx. A bare `ActionResult` is guessed from the verb, and the guess is wrong.
  - Never hide an endpoint from the document unless it is genuinely not part of the API.
  - Look at the reference page before calling the work done. This is a gate step.
- No architecture theater: no wrapper, field, abstraction or request that cannot answer "what concrete problem does this solve?". Prefer the smallest useful response.
- `count` is the number of matching rows across every page, sent only when the endpoint pages. A very large set pages by cursor or keyset, not offset. Computation may move to the client when it is safe; large data never moves there to move computation.

## Support matrix and accessibility
"Works on phones, tablets and PCs" means the entries of the support matrix (Project values: Support matrix), each tested in every theme and text direction the product supports.
- Pass conditions per entry, measured by the gate's render step:
  - `document.documentElement.scrollWidth <= window.innerWidth` after the first painted frame and after every transition.
  - The content reflows at a 320 px width and at 200 % zoom without two-dimensional scrolling.
  - Every interactive target is at least 24 × 24 px.
  - Text contrast is at least 4.5:1 and non-text contrast at least 3:1, against the nearest ancestor that sets the background.
  - The focused control is visible and not obscured.
- The level is WCAG 2.2 AA (criteria 1.4.3, 1.4.4, 1.4.10, 1.4.11, 2.4.7, 2.4.11, 2.5.8), which contains 2.1 AA. A contract naming another standard needs its own mapping and audit. Say whether a screen reader is in the matrix.
- Accessibility is tested, never claimed: automated checks on each entry, then by hand keyboard-only, by touch, on a slow network, a screen reader where the matrix has one, zoom and reflow, contrast, reduced motion and recovery from an error. Rendered behaviour is never proven by reading source. Semantic HTML comes first and ARIA only where semantics are missing; a label attribute alone makes no component accessible.
- Text direction and localisation never change stored data formats, physical coordinates or keyboard order. `user-select`, `touch-action` and hidden overflow never stand in for a usable design; background animation loops idle under reduced motion.
- Browsers come from the support matrix. A reasonable default is the current and previous major of each major desktop and mobile browser.
- Colours come from the theme tokens, never a page's own literal. `prefers-reduced-motion` stops non-essential animation. Anything unhandled reaches the one global diagnostics path, and a recoverable screen failure is caught by an error boundary.
