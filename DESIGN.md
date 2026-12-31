---
name: silver-launcher
description: A local server launcher that looks like the menus of the game it runs.
colors:
  gold: "#d8c878"
  gold-lit: "#f2e8b8"
  gold-dim: "#a3965a"
  ink: "#18160f"
  cobalt: "#2468c4"
  cobalt-deep: "#083080"
  rail-top: "#0b0f17"
  alert: "#f5a27c"
  armed: "#8a3418"
  notice: "#3a1c10"
  notice-line: "#c85828"
  warning: "#e2c44e"
  ground: "#121314"
  panel: "#1b1c1e"
  log-ground: "#0c0d0e"
  line: "#3a3a3c"
  field-line: "#77756c"
  collected: "#696b73"
  fresh: "#fff8e6"
  cream: "#f0e8d8"
  quiet: "#aeaaa0"
typography:
  headline:
    fontFamily: "'Palatino Linotype', Palatino, 'Book Antiqua', Georgia, serif"
    fontSize: "2rem"
    fontWeight: 400
    lineHeight: 1.2
  brand:
    fontFamily: "'Palatino Linotype', Palatino, 'Book Antiqua', Georgia, serif"
    fontSize: "1.5rem"
    fontWeight: 400
    lineHeight: 1.5
  title:
    fontFamily: "'Palatino Linotype', Palatino, 'Book Antiqua', Georgia, serif"
    fontSize: "1.25rem"
    fontWeight: 400
    lineHeight: 1.3
  body-large:
    fontFamily: "'Segoe UI', system-ui, sans-serif"
    fontSize: "1.0625rem"
    fontWeight: 400
    lineHeight: 1.5
  body:
    fontFamily: "'Segoe UI', system-ui, sans-serif"
    fontSize: "0.9375rem"
    fontWeight: 400
    lineHeight: 1.5
  small:
    fontFamily: "'Segoe UI', system-ui, sans-serif"
    fontSize: "0.8125rem"
    fontWeight: 400
    lineHeight: 1.5
  log:
    fontFamily: "Consolas, monospace"
    fontSize: "0.8125rem"
    fontWeight: 400
    lineHeight: 1.6
rounded:
  none: "0"
  leaf: "0.75rem 0"
spacing:
  xs: "0.5rem"
  sm: "0.875rem"
  md: "1rem"
  lg: "1.5rem"
  xl: "2rem"
components:
  button:
    backgroundColor: "transparent"
    textColor: "{colors.cream}"
    typography: "{typography.body}"
    rounded: "{rounded.leaf}"
    padding: "0.35rem 1rem"
  button-hover:
    backgroundColor: "#d8c87826"
  button-active:
    backgroundColor: "#d8c87842"
  button-primary:
    backgroundColor: "{colors.gold}"
    textColor: "{colors.ink}"
    rounded: "{rounded.leaf}"
    padding: "0.35rem 1rem"
  button-primary-hover:
    backgroundColor: "{colors.gold-lit}"
  button-armed:
    backgroundColor: "{colors.armed}"
    textColor: "#ffffff"
  button-disabled:
    backgroundColor: "transparent"
    textColor: "{colors.quiet}"
  field:
    backgroundColor: "{colors.panel}"
    textColor: "{colors.cream}"
    rounded: "{rounded.none}"
    padding: "0.35rem 0.6rem"
  nav-link:
    textColor: "{colors.cream}"
    typography: "{typography.body-large}"
    padding: "0.5rem 0.75rem"
  nav-link-current:
    backgroundColor: "{colors.gold}"
    textColor: "{colors.ink}"
    rounded: "{rounded.leaf}"
  tile:
    size: "2.5rem"
  tray:
    padding: "0.75rem"
  collect-bar:
    backgroundColor: "{colors.panel}"
    padding: "0.875rem 2rem"
---

# Design System: silver-launcher

## Overview

**Creative North Star: "The Game's Own Menu"**

The launcher stays as close as possible to how the game Silver Palace looks, by the user's request. The ground is near-black and neutral, lines and actions are pale gold, the rail falls into cobalt, and text and icons are cream.

The shapes come from the game's own interface art, extracted from the installed client: the plate of each chest tile, the curled frame, and the icons. Controls keep their standard behaviour, and the page is dark only.

**Key Characteristics:**
- One plate-shaped tile per chest, grouped by district.
- Pale gold for lines, actions and selection. Cobalt for the rail and sealed chests.
- Leaf buttons with two opposite rounded corners.
- The game's own icons, recoloured by state.

## Colors

Neutral near-black carries the page. Pale gold leads, and cobalt is the only strong hue beside it.

### Primary
- **Pale Gold** (`gold`): primary buttons, button borders, the current navigation link, chests that will be collected, checkboxes, and the rule above the collect bar.
- **Lit Gold** (`gold-lit`): hover on primary buttons and tiles, the focus outline, and running status.
- **Dim Gold** (`gold-dim`): the rail edge and the outline of left-out tiles.
- **Ink** (`ink`): text and marks on gold.

### Secondary
- **Cobalt** (`cobalt`): the stripes of sealed tiles.
- **Deep Cobalt** (`cobalt-deep`): the foot of the rail, which starts at a blue-black (`rail-top`).

### Tertiary
- **Alert Apricot** (`alert`): error text and the border of an armed button.
- **Armed Rust** (`armed`): the fill of an armed button. Notices use `notice` with a `notice-line` border.
- **Warning Yellow** (`warning`): warning lines in the log.

### Neutral
- **Ground** (`ground`), **Panel** (`panel`) and **Log Ground** (`log-ground`): the page, the fields and collect bar, and the log.
- **Line** (`line`): row dividers and disabled borders. **Field Line** (`field-line`): the lighter border of inputs and selects.
- **Collected Grey** (`collected`) and **Fresh White** (`fresh`): collected and just-collected tiles.
- **Cream** (`cream`) and **Quiet** (`quiet`): main text with icons, and secondary text.

### Named Rules
**The Fixed Meaning Rule.** Each tile fill has one meaning in every district. Selecting or filtering never recolours a sealed or collected tile.

**The Cobalt Rule.** Cobalt belongs to the rail and to sealed or locked plates. Actions are gold.

## Typography

**Display Font:** Palatino Linotype (with Palatino, Book Antiqua, Georgia)
**Body Font:** Segoe UI (with system-ui)
**Label/Mono Font:** Consolas (log lines only)

**Character:** A classical book serif over the standard Windows interface face. All three are system faces by decision: the product runs only on Windows and the page makes no external requests.

### Hierarchy
- **Headline** (`headline`): the one page title per view.
- **Brand** (`brand`): the product name in the rail.
- **Title** (`title`): district, tray and section headings.
- **Body Large** (`body-large`): navigation, empty states and the Collect button.
- **Body** (`body`): everything else, at most 70ch (90ch in the collect bar).
- **Small** (`small`): the second line of a row.
- **Log** (`log`): log lines.

### Named Rules
**The Heading Only Rule.** Palatino is for headings and the product name, always at weight 400. Controls, counts and data use Segoe UI. Primary buttons are the only semibold text (600).

Counts and amounts use tabular figures. Text is in sentence case.

## Layout

A sticky full-height rail (14.5rem) stands beside one fluid column with 1.5rem top and 2rem side padding. The rail holds the brand and navigation at the top, and status with Start or Stop at its foot. Each view starts with its title and filters, then has 1.5rem between blocks.

- **Districts:** CSS columns, 19rem wide with a 2.25rem gap. A district never breaks across columns.
- **Items:** a list up to 44rem beside a sticky 22rem tray, 2.5rem apart.
- **Collect bar and log:** run edge to edge of the main column. The bar sticks to the bottom; the log fills the remaining height and scrolls inside itself.
- **At 60rem and below:** the rail becomes a block on top with smaller, wrapping links, side padding drops to 1rem, and the tray moves above the item list.

## Elevation & Depth

There are no shadows. Depth is tonal: the log is darker than the ground, fields and the collect bar are lighter, and 1px rules mark the edges. The rail's vertical gradient is the only one on a surface.

## Shapes

- **Leaf:** top-left and bottom-right corners rounded (0.75rem), the other two square. Used by buttons and the current navigation link.
- **Plate:** the game's notched round plate, used by chest tiles.
- **Curled frame:** the game's leaf-shaped frame with curls in two corners, used by the tray.
- **Square:** fields, notices, the log and the collect bar.

Art lives in `ui/img`. The plate and icons are white images used as CSS masks, so they take their colour from the palette. The frame keeps its own colours and is a border image. Checkboxes and scrollbars are native, tinted with the palette.

## Components

### Buttons
- **Shape:** leaf, 1px gold border, at least 2.25rem high (2.75rem in the collect bar).
- **Primary:** gold fill, ink text, semibold. Lit gold on hover.
- **Secondary:** transparent with cream text. Gold tint on hover (15%) and press (26%), in 150ms.
- **Armed:** the first click on Stop, Restore or Reset turns the button rust and replaces its label with a question. A second click within five seconds confirms.
- **Disabled:** neutral border and quiet text. The label says why where it can ("Enter the world first").
- **Focus:** 2px lit-gold outline, 2px offset, on every control. Tiles use no offset.

### Inputs / Fields
- **Style:** panel background, field-line border, square, 2.25rem high, with a visible label beside the field.
- **Checkbox:** native, 1rem, gold accent.

### Navigation
Links in the rail, each with a game icon (1.75rem) in the colour of its text. Hover adds a faint white tint. The current link is a gold leaf with ink text and icon.

### Cards / Containers
- **Tray:** the "To give" panel, inside the curled frame with no fill. It is the only framed panel.
- **Rows:** items and backups are lists with a rule under each row, not cards.
- **Notice:** full-width dark rust block for launcher errors. Results and errors of one action appear as text near its button.

### Collectable and Mission Lists
- **Groups:** one per kind or type, with the title and the finished count in quiet text. Rows run in as many 26rem columns as fit.
- **Row:** a small plate (1.375rem), the name, a line with state and district, and "Go there". A mission opens to its description and hints; the true ending is folded again as a spoiler.
- **Plate:** gold is available, fresh white is in progress, cobalt stripes are locked or part of a quest, grey is finished or collected. The state is always written out too.
- **Collect:** a collectable that can be taken has a checkbox instead of a plate, and its own Collect button. The kind filters show the progress of each kind, and a checkbox in each title ticks its rows. The button in the bar takes everything ticked and shown, and names the count.

### Travel Notice
A gold-edged notice that stays at the top of the page and says how to finish the move in the game. A refusal uses the rust notice.

### Chest Tiles (signature)
- **Tile:** the plate, inset by 2px in a 2.5rem square.
- **States:** will be collected is solid gold; left out is a dim-gold outline; just collected is fresh white; collected is grey; sealed has diagonal cobalt stripes.
- **Type marks:** medium has a dot and large a diamond. Mailbox, sky chest and safe have game icons. Small has no mark. Marks are cream, or ink on gold and fresh tiles.
- **Explanation:** the legend shows the states. The type filters show the marks, each beside its name.
- **Header:** a district checkbox, the title, and the collected and sealed counts in quiet text.
- **Behaviour:** tiles that can be selected are toggle buttons and turn lit gold on hover. The chest is described in the collect bar on hover and focus. Arrow keys move between tiles. The tile clicked or focused last keeps a lit-gold outline, and "Go to this chest" leads to it.
- **Motion:** a fill changes in 250ms. Collected tiles change in a wave, 3ms apart and capped at 600ms, and stay white until the pointer leaves the district. Reduced motion turns all transitions off.

## Do's and Don'ts

### Do:
- **Do** take new shapes and icons from the game's own interface art, as white masks coloured by the palette.
- **Do** use a filled gold button for the main action of a view, and outlined buttons for the rest.
- **Do** give every new tile state its own fill, a legend entry and a text description.
- **Do** put a new type mark in the type filter beside its name.
- **Do** ask for confirmation in the button itself for actions that close the game or replace progress.

### Don't:
- **Don't** round all four corners of a button, or add shadows.
- **Don't** use cobalt for actions or links.
- **Don't** show item icons. None are extracted from the game, so the page must not fake them.
- **Don't** load web fonts or other external files.
