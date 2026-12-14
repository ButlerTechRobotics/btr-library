# BTR logo and brand: implementation brief

Paste this whole file to Claude. It has everything needed to reproduce the Butler Tech Robotics (BTR)
logo and header bar used in the BTR web apps and the BTR Library add-in.

## 1. The logo mark (standalone SVG)

Save this as `btr-logo.svg`. Use it as is. Don't redraw or "clean up" the paths.

```svg
<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 120 90" width="120" height="90">
  <path d="M16,45 C16,27 40,24 60,45 C80,66 104,63 104,45 C104,27 80,24 60,45 C40,66 16,63 16,45 Z" fill="none" stroke="#0B3BBF" stroke-width="9"/>
  <path d="M85.9,37.5 L92.6,39.8 L92.6,50.2 L85.9,52.5 L85.4,54.1 L89.4,60.0 L83.3,68.3 L76.5,66.3 L75.2,67.3 L75.0,74.4 L65.2,77.6 L60.8,72.0 L59.2,72.0 L54.8,77.6 L45.0,74.4 L44.8,67.3 L43.5,66.3 L36.7,68.3 L30.6,60.0 L34.6,54.1 L34.1,52.5 L27.4,50.2 L27.4,39.8 L34.1,37.5 L34.6,35.9 L30.6,30.0 L36.7,21.7 L43.5,23.7 L44.8,22.7 L45.0,15.6 L54.8,12.4 L59.2,18.0 L60.8,18.0 L65.2,12.4 L75.0,15.6 L75.2,22.7 L76.5,23.7 L83.3,21.7 L89.4,30.0 L85.4,35.9 Z" fill="#181818" stroke="#fff" stroke-width="2.5" stroke-linejoin="round"/>
  <path d="M60,45 L49.4,25.7 A22,22 0 0 1 70.6,25.7 Z" fill="#F26A1B"/>
  <path d="M60,45 L75.1,29.0 A22,22 0 0 1 81.6,49.1 Z" fill="#F26A1B"/>
  <path d="M60,45 L79.9,54.4 A22,22 0 0 1 62.8,66.8 Z" fill="#F26A1B"/>
  <path d="M60,45 L57.2,66.8 A22,22 0 0 1 40.1,54.4 Z" fill="#F26A1B"/>
  <path d="M60,45 L38.4,49.1 A22,22 0 0 1 44.9,29.0 Z" fill="#F26A1B"/>
  <circle cx="60" cy="45" r="6" fill="#181818"/>
  <path d="M60,45 C76,62 100,62 102,47" fill="none" stroke="#0B3BBF" stroke-width="9" stroke-linecap="round"/>
  <text x="60" y="55" text-anchor="middle" font-family="Big Shoulders Display, Arial Black, sans-serif" font-weight="800" font-size="30" fill="#fff" stroke="#181818" stroke-width="5" paint-order="stroke" letter-spacing="1">BTR</text>
</svg>
```

The mark is a blue infinity loop with a dark gear behind it. The gear has five orange wedges in its center and
white "BTR" lettering on top. It's drawn to sit on a dark background (`#181818`).

## 2. Lockup (logo + wordmark)

This is how it appears in the header: the mark on the left, then two lines of text. Replace `APP NAME` with the
name of the student's app.

```svg
<svg xmlns="http://www.w3.org/2000/svg" width="236" height="44" viewBox="0 0 236 44">
  <!-- paste the 120x90 mark here as a nested <svg x="0" y="2" width="54" height="40" viewBox="0 0 120 90">…</svg> -->
  <text x="62" y="25" font-family="Big Shoulders Display" font-weight="800" font-size="24" letter-spacing="0.72" fill="#ffffff">APP NAME</text>
  <text x="62" y="37" font-family="Barlow Condensed" font-weight="600" font-size="10.5" letter-spacing="1.47" fill="#f26a1b">BUTLER TECH ROBOTICS · 144 · 325</text>
</svg>
```

## 3. Header bar

- Background: charcoal `#181818`, about 58 px tall.
- Lockup: 10 px from the left, vertically centered, drawn at 236 × 44.
- Two stripes along the bottom edge, each 3 px tall: **blue `#0b3bbf` on top, orange `#f26a1b` on the bottom**.

## 4. Colors

| Role | Light | Dark |
|---|---|---|
| Header bar | `#181818` | `#101010` |
| 325 blue | `#0b3bbf` | `#3d6bff` |
| 144 orange | `#f26a1b` | `#ff7a2e` |
| Accent (buttons, focus) | `#e85d12` | `#ff7a2e` |
| Page background | `#eef1f5` | `#15171b` |
| Panel | `#f7f8fa` | `#1b1d21` |
| Border | `#d3d9e1` | `#32363e` |
| Text | `#181a1f` | `#eceef2` |
| Muted text | `#5d6675` | `#9aa2af` |

The logo mark itself always uses the light-column blue and orange (`#0B3BBF`, `#F26A1B`).

## 5. Fonts

All three are free under the SIL Open Font License, on Google Fonts:

- **Big Shoulders Display**, weight 800: the "BTR" letters and the app-name wordmark.
- **Barlow Condensed**, weight 600: the tagline, buttons, labels and headings (buttons are UPPERCASE).
- **Barlow**, weights 400 and 500: body text.

For a web page:

```html
<link href="https://fonts.googleapis.com/css2?family=Big+Shoulders+Display:wght@800&family=Barlow:wght@400;500&family=Barlow+Condensed:wght@600&display=swap" rel="stylesheet">
```

If the logo is used where fonts can't load (a favicon, a PNG export or a desktop app), render the SVG to PNG once
with Big Shoulders Display installed, at 1×, 1.5× and 2×. The text in the SVG falls back to Arial Black otherwise,
which looks wrong.

## 6. Small icon (favicon / tab icon)

A simplified mark for 16–32 px sizes, where the full logo is unreadable:

```svg
<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 32 32"><rect width="32" height="32" rx="6" fill="#181818"/><circle cx="11" cy="16" r="6" fill="none" stroke="#f26a1b" stroke-width="2.6"/><circle cx="23" cy="16" r="4" fill="none" stroke="#0b3bbf" stroke-width="2.6"/></svg>
```
