---
name: "SnapShelf Design System"
description: "Material Design 3 dual-theme (light & dark) desktop design system for SnapShelf, a cross-platform screenshot shelf and gallery for Windows WPF and Linux Wayland."
---

## Overview

SnapShelf is a fast, quiet desktop utility for capturing, organizing, and retrieving screenshots across Windows WPF and Linux Wayland. The interface follows **Material Design 3** tonal layering and pill-shaped navigation geometry, balancing high-density visual scanning with calm breathing room. Light mode uses crisp cool-neutral surfaces (`#FAF8FF`) with cobalt-indigo accents (`#003EB4` / `#2557D6`); dark mode shifts to deep slate-navy neutrals (`#11131A`) with luminous periwinkle primaries (`#B5C4FF`) to prevent halation during late-night workflows.

## Colors

Semantic roles are derived from a cobalt-indigo seed (`#2557D6`) for WCAG AA contrast across both light and dark desktop themes.

- **Primary & Secondary Containers:** Used for active navigation pills, selected card rings, batch-action bars, and favorite star badges.
- **Tonal Surfaces:** Hierarchy moves outward from `surface` (canvas) to `surface-container-low` (navigation rail & side drawer) to `surface-container-lowest` (screenshot cards in light mode) or `surface-container` (cards in dark mode).

```yaml
colors:
  light:
    primary: "#003EB4"
    on-primary: "#FFFFFF"
    primary-container: "#2557D6"
    on-primary-container: "#D5DCFF"
    secondary: "#4E5C8F"
    on-secondary: "#FFFFFF"
    secondary-container: "#B6C4FE"
    on-secondary-container: "#415082"
    tertiary: "#832F00"
    on-tertiary: "#FFFFFF"
    tertiary-container: "#AA3F00"
    on-tertiary-container: "#FFD5C5"
    error: "#BA1A1A"
    on-error: "#FFFFFF"
    error-container: "#FFDAD6"
    on-error-container: "#93000A"
    background: "#FAF8FF"
    on-background: "#191B23"
    surface: "#FAF8FF"
    surface-dim: "#D9D9E4"
    surface-bright: "#FAF8FF"
    surface-container-lowest: "#FFFFFF"
    surface-container-low: "#F3F3FE"
    surface-container: "#EDEDF8"
    surface-container-high: "#E8E7F2"
    surface-container-highest: "#E2E1EC"
    on-surface: "#191B23"
    surface-variant: "#E0E1F3"
    on-surface-variant: "#434654"
    outline: "#747686"
    outline-variant: "#C3C5D7"
    inverse-surface: "#2E3038"
    inverse-on-surface: "#F0F0FB"
    inverse-primary: "#B5C4FF"
  dark:
    primary: "#B5C4FF"
    on-primary: "#00287C"
    primary-container: "#2557D6"
    on-primary-container: "#D5DCFF"
    secondary: "#B6C4FE"
    on-secondary: "#1E2E5D"
    secondary-container: "#384778"
    on-secondary-container: "#A8B6EF"
    tertiary: "#FFB597"
    on-tertiary: "#591D00"
    tertiary-container: "#AA3F00"
    on-tertiary-container: "#FFD5C5"
    error: "#FFB4AB"
    on-error: "#690005"
    error-container: "#93000A"
    on-error-container: "#FFDAD6"
    background: "#11131A"
    on-background: "#E2E1EC"
    surface: "#11131A"
    surface-dim: "#11131A"
    surface-bright: "#373941"
    surface-container-lowest: "#0C0E15"
    surface-container-low: "#191B23"
    surface-container: "#1E1F27"
    surface-container-high: "#282A32"
    surface-container-highest: "#33343D"
    on-surface: "#E2E1EC"
    surface-variant: "#434654"
    on-surface-variant: "#C3C5D7"
    outline: "#8D90A0"
    outline-variant: "#434654"
    inverse-surface: "#E2E1EC"
    inverse-on-surface: "#2E3038"
    inverse-primary: "#2053D3"
```

## Typography

**Alatsi** anchors display and section headings with clean geometric poise, **Instrument Sans** handles all UI labels, filters, and metadata with high legibility, and **Red Hat Mono** renders timestamps, dimensions, and file sizes with `tabular-nums` alignment. CJK text falls back seamlessly to system UI sans (`PingFang SC`, `Microsoft YaHei`, `Noto Sans SC`).

```yaml
typography:
  headline-lg:
    fontFamily: "Alatsi"
    fontSize: 24px
    fontWeight: 400
    lineHeight: 32px
    letterSpacing: -0.25px
  headline-sm:
    fontFamily: "Alatsi"
    fontSize: 20px
    fontWeight: 400
    lineHeight: 28px
    letterSpacing: 0px
  title-md:
    fontFamily: "Instrument Sans"
    fontSize: 16px
    fontWeight: 600
    lineHeight: 24px
    letterSpacing: 0px
  title-sm:
    fontFamily: "Instrument Sans"
    fontSize: 14px
    fontWeight: 600
    lineHeight: 20px
    letterSpacing: 0.1px
  body-md:
    fontFamily: "Instrument Sans"
    fontSize: 14px
    fontWeight: 400
    lineHeight: 20px
    letterSpacing: 0.1px
  body-sm:
    fontFamily: "Instrument Sans"
    fontSize: 12px
    fontWeight: 400
    lineHeight: 16px
    letterSpacing: 0.2px
  label-lg:
    fontFamily: "Instrument Sans"
    fontSize: 14px
    fontWeight: 500
    lineHeight: 20px
    letterSpacing: 0.1px
  label-md:
    fontFamily: "Instrument Sans"
    fontSize: 12px
    fontWeight: 500
    lineHeight: 16px
    letterSpacing: 0.3px
  label-sm:
    fontFamily: "Red Hat Mono"
    fontSize: 12px
    fontWeight: 500
    lineHeight: 16px
    letterSpacing: 0.2px
```

## Layout & Spacing

Designed for a **1280×884** desktop window shell: a persistent `224px` left navigation drawer (`surface-container-low`), a `64px` top toolbar containing search, source/date filter chips, multi-select batch actions, and theme switcher, a scrollable date-grouped adaptive card grid (`grid-cols-2 md:grid-cols-3 lg:grid-cols-4`), and an optional right-side inspector drawer (`300px`) that slides or toggles open on demand. Spacing follows a strict `4px` / `8px` grid.

```yaml
spacing:
  xs: 4px
  sm: 8px
  md: 12px
  lg: 16px
  xl: 24px
  2xl: 32px
```

## Elevation & Depth

Hierarchy relies on **tonal surface contrast** and crisp `1px` `outline-variant` hairline borders rather than heavy drop shadows. Screenshot cards sit on `surface-container-lowest` (light) or `surface-container` (dark) with subtle hover lift and a translucent dark scrim (`inverse-surface/90`) for floating quick-action buttons (Copy, Open, Favorite).

## Shapes

Material Design 3 rounded geometry: pill-shaped navigation indicators, search bar, filter chips, and action buttons (`full`), paired with `16px` (`lg`) screenshot cards and `12px` (`md`) inner thumbnail frames.

```yaml
rounded:
  sm: 4px
  DEFAULT: 8px
  md: 12px
  lg: 16px
  xl: 24px
  full: 9999px
```

## Motion & Micro-interaction

Interactions are crisp and desktop-native: hover action overlays and selection rings resolve in `120ms`, while the inspector drawer and theme transitions settle in `220ms` using Material 3 standard easing.

```yaml
motion:
  state-change:
    duration: 120ms
    delay: 0ms
    timingFunction: ease-out
  surface-enter:
    duration: 220ms
    delay: 0ms
    timingFunction: cubic-bezier(0.2, 0, 0, 1)
  surface-exit:
    duration: 160ms
    delay: 0ms
    timingFunction: cubic-bezier(0.3, 0, 1, 1)
```

## Voice & Content Strategy

Copy is concise, scannable, and written in Simplified Chinese for primary UI labels with `tabular-nums` monospace metadata (`15:22`, `1920×1080`, `40.1 KB`). Source tags use consistent single-word nouns (`截图`, `剪贴板`, `拖入`, `文件`). Hover actions use clear verb-first labels (`复制`, `打开`, `收藏`).

## Components

Component implementations live as individual HTML sticker sheet files in
`components/`. Each file contains the canonical, styled HTML components with
`<!-- COMPONENT: name -->` comment markers. Read each file before use.

- **Button** → `@components/button.html` — `button-primary`, `button-icon`, `button-with-icon`
- **Card** → `@components/card.html` — `card-elevated`, `card-action`, `card-interactive`, `card-interactive-2`
- **Chip** → `@components/chip.html` — `chip-action`, `chip-input`, `chip-with-icon`
- **Drawer** → `@components/drawer.html` — `drawer-left`
- **Searchbar** → `@components/searchbar.html` — `searchbar-standard`, `searchbar-with-suggestions`
