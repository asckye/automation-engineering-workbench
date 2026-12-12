# Unified guideline fixtures

All files here are authored for the `guidelineProfile=wincc-unified` audit tests (FEAT-GUIDE-a2); none is a Siemens file or contains
guideline text.

- [TagLoops.hmi.yml](TagLoops.hmi.yml) and [TagLoops.hmi.js](TagLoops.hmi.js) follow the native global-script export pair (a YAML file
  naming the module's script file next to the JavaScript module). The audit reads only the `.js` file; the YAML file shows that `.yml`
  files are ignored. The module has per-item tag access in loops and callbacks plus guards that must stay silent.
- [Waits.js](Waits.js) is a plain script file with blocking loops (clock polling, tag polling, an endless loop) and loops with an exit,
  an `await` or only a comment, which must stay silent.

The tests also copy `legacy-leftovers.js` and `unified-clean.js` from [Migration](../Migration/README.md) and the
[ReadActualValue script example](../../../../../content/reference/tool-examples/languages/ReadActualValue.hmi.js) into a temporary directory.
