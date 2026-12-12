# Built-in HDRIs

Equirectangular `.hdr` files (Radiance RGBE) in this folder ship with SPainter.
They appear in the environment list of the viewport, next to the built-in skies.

- Only CC0 files (for example from polyhaven.com). Note the source in `SOURCES.md`.
- 2K is enough: the lighting uses a 512 cube. Bigger files only make the installer larger.
- In a dev build the app reads this folder directly, so new files show up without rebuilding.
