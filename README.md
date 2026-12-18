<p align="center"><img src="assets/logo.png" width="200" alt="FloatView logo"></p>

# FloatView

A tiny borderless image and GIF viewer for Windows.

Images float on your desktop with no frame or title bar, and transparent pixels are truly
see-through, animated GIFs included. Pin them on top of everything, fade them out, or let them
bounce around your screen.

<p align="center">
  <img src="assets/demo-desktop.gif" width="640" alt="Dancing cats floating on the desktop with no window frame, being resized and closed">
</p>
<p align="center">
  <img src="assets/demo-youtube.gif" width="640" alt="A dancing baby GIF pinned on top of Chrome while browsing YouTube">
</p>

## Download

Grab `FloatView-Windows.exe` from the [Releases page](../../releases/latest). It's a single
program with nothing to install; just run it.

Windows may show a SmartScreen warning the first time because the app isn't signed. Click
**More info → Run anyway**.

## How to use it

- **Open an image:** run FloatView and pick an image, or open an image *with* it (right-click an
  image → **Open with** → choose FloatView, or drag a file onto the exe).
- **Move:** click and drag anywhere on the image.
- **Resize:** drag any corner (the aspect ratio is kept). A marker appears as you approach a
  corner and brightens when you're on the grab spot.
- **Close / Pin:** hover the top-right corner to reveal ✕ and 📌. Pinning keeps the image on top
  of everything else; click again to unpin.

Run it several times to float several images at once.

### Right-click menu

- **Replace image** in this window, or **open new images**, each in its own window
- **Show in folder**
- **Pin on top**
- **Size:** 25%–300%, or fit to screen
- **Rotate:** rotate left / right / 180°, flip horizontally or vertically
- **Opacity:** 10%–100%
- **Pause / play** animated GIFs
- **Copy image** (keeps transparency in apps that support it)

### Fun menu

- **Bounce:** hops up and down.
- **DVD screensaver:** drifts around the screen, changing colour off each wall. Watch for a
  corner hit!
- **Follow me:** trails after your mouse like a pet.
- **Peekaboo:** hides behind the nearest screen edge and peeks out now and then, turned so it's
  always peeking into the screen. It's shy, so it ducks back if your cursor gets close; grab
  the sliver left on screen to right-click it.
- **Colour:** Rainbow, or a solid Red, Orange, Yellow, Green, Cyan, Blue, Purple or Pink
  overlay. Works alongside any of the other effects.
- **Multiply:** copies pop out and bounce to a stop around the image. Each copy is its own
  window.

Only one of Bounce, DVD screensaver, Follow me and Peekaboo runs at a time; pick it again to
turn it off.

### Shortcuts

| Key | Action |
| --- | --- |
| `Ctrl+R` | Replace image |
| `Ctrl+O` | Open new image |
| `Ctrl+C` | Copy image |
| `Space` | Pause / play GIF |
| `Esc` | Close |

Supports GIF, PNG, JPG, BMP, ICO and TIFF.

## Building it yourself

Double-click `build_windows.bat` → `dist\FloatView.exe`. It uses the C# compiler that ships
with Windows (.NET Framework 4.x), so there's nothing to install.

Pushing a tag like `v1.0.0` makes GitHub build it and publish it as a release (see
`.github/workflows/build.yml`).

The icon in `assets/` was made for this project (`tools/make_icon.ps1` regenerates it).

## How this was made

FloatView was created by [Larnce O](https://larnce.com) together with
[Claude](https://www.anthropic.com/claude), an AI assistant made by Anthropic, using
Claude Code.
