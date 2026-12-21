# Moth logo

"Envelope moth": the envelope is the moth. The envelope's flap is the pale forewings, the envelope body is the purple hindwings, and the moth's body runs down the middle.

- `moth.svg` is the full logo. `moth-small.svg` drops the wing lines and body stripes, for icons 36 pixels and smaller.
- `concepts.png` shows the three concepts that were considered.
- `gen.js` regenerates every PNG in `src/WinUIMail/Assets` from the two SVGs. It needs Node and Playwright with Chromium:

  ```
  cd moth/design/logo
  node gen.js ../../src/WinUIMail/Assets
  ```

  It writes `ico-*.png` files too; combine them into `Moth.ico` (for example with ImageMagick: `magick ico-16.png ico-24.png ico-32.png ico-48.png ico-64.png ico-256.png Moth.ico`) and then delete them.

Colors: forewings #fae3b6 to #e8a560, hindwings #7a67bd to #54468f, body #3d3277.
