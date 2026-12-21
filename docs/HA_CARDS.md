# Your own wall dashboards with verpixeld cards

The automatic dashboards (`template:home`, `template:energy`, `template:security`, `template:room`) arrange themselves. If you want to decide what goes where, build a dashboard in Home Assistant and put verpixeld cards on it. The wall draws them exactly like the automatic dashboards, with the moving sky, the stream of energy and the shield. You can mix them with ordinary cards such as tiles, entities or gauges.

## In the editor

With the integration [verpixeld for Home Assistant](https://github.com/Jan1503/verpixeld-homeassistant) 1.3.0 or newer and verpixeld 2026.12.10 or newer the cards are in the card picker of Home Assistant: **Add card → verpixeld Home / Room / Security / Energy**. Their settings are fields (room, part, entities, made-up values), and the editor and the dashboard show the picture the wall draws, renewed every two seconds. One pixel of the wall is three pixels there.

Without the integration the cards still work on the wall. Home Assistant then does not know them and shows a red box such as *Custom element doesn't exist: verpixeld-room* in their place; keep such a dashboard for the wall only, and edit it in the raw configuration editor.

## In five steps

1. In Home Assistant open **Settings → Dashboards → Add dashboard → New dashboard from scratch**. Call it, for example, *Wall*; its address is then something like `dashboard-wall`.
2. Open the new dashboard, click the pencil, then **⋮ → Raw configuration editor**.
3. Replace everything with one of the examples below and save.
4. In verpixeld add the **HA Dashboard** extension to the wall (or open the one you have) and set **Dashboard** to the address from step 1.
5. Change the example: move cards, delete them, add others. The wall shows every change at once.

With the integration you can also add the cards one by one with **Add card** instead of pasting an example.

When there are several walls, `wall:` on a card names the one whose letters and settings draw its picture in the browser (by its id or name); without it the first wall does.

## The cards

| Card | What it shows | Options |
|---|---|---|
| `custom:verpixeld-home` | Clock, weather under a moving sky, the warmth of every room, what is on or open | `show: sky` (clock and weather only), `show: rooms` (the rooms and the line below them only) |
| `custom:verpixeld-room` | One room: warmth now and over the last day, humidity, lights, windows, heating, air, music, motion | `area:` the room, by its name or area id (without it the rooms take turns), `show: warmth` (without the tiles) |
| `custom:verpixeld-security` | A shield for all secure, open or alarm, locks, contacts, smoke detectors, motion and what happened last | `show: shield`, `show: tiles` or `show: events` for one part |
| `custom:verpixeld-energy` | Where the power comes from and where it goes, and the hours of today | `use:` devices shown first and always, by any of their sensors (power, energy or current); `leave_out:` devices never shown |

Every card also takes these options:

- `demo: true` shows made-up values. It is handy for trying out a layout.
- `use:` lists entities that count more than what the card would pick itself.
- `leave_out:` lists entities the card never shows.

Both lists can be written in either form:

```yaml
use:
  - sensor.kitchen_air_temperature
leave_out: sensor.fridge_temperature, binary_sensor.garage_window
```

The colours come from the HA Dashboard extension: background, card, label and value colour.

## Sizes

The wall cannot scroll, so everything on a view is made smaller until it fits. Cards keep the proportions you give them:

- `grid_options: {rows: 4}` makes a card four rows high. A tile is one row; without rows a home or energy card takes six, a room card four, and a single part three or four.
- `grid_options: {columns: 6}` makes a card half as wide as its section (12 is the whole section).
- `column_span: 2` on a section makes it as wide as two.
- A view of `type: panel` shows its one card on the whole wall.

Every view is a page. The pages take turns; **Seconds Per Page** in the extension sets how fast. Set **View** in the extension to show only one of them.

## Examples

### Home at a glance

The sky with clock and weather, two rooms, and the shield above what happened last.

```yaml
views:
  - title: Home
    type: sections
    max_columns: 3
    sections:
      - cards:
          - type: custom:verpixeld-home
            show: sky
            grid_options: {rows: 5}
      - cards:
          - type: custom:verpixeld-room
            area: Kitchen
            grid_options: {rows: 3}
          - type: custom:verpixeld-room
            area: Living room
            show: warmth
            grid_options: {rows: 2}
      - cards:
          - type: custom:verpixeld-security
            show: shield
            grid_options: {rows: 3}
          - type: custom:verpixeld-security
            show: events
            grid_options: {rows: 2}
```

### Only the rooms you care about, one after another

One view per room. With **Seconds Per Page** at 20 the wall shows each for 20 seconds.

```yaml
views:
  - title: Kitchen
    type: panel
    cards:
      - type: custom:verpixeld-room
        area: Kitchen
  - title: Bedroom
    type: panel
    cards:
      - type: custom:verpixeld-room
        area: Bedroom
        leave_out: sensor.bedroom_window_sill_temperature
  - title: Children
    type: panel
    cards:
      - type: custom:verpixeld-room
        area: Children's room
```

### Energy with your own numbers below it

The stream of energy, and below it three tiles you choose.

```yaml
views:
  - title: Energy
    type: sections
    max_columns: 2
    sections:
      - column_span: 2
        cards:
          - type: custom:verpixeld-energy
            grid_options: {rows: 5}
          - type: tile
            entity: sensor.solar_power
            grid_options: {columns: 4}
          - type: tile
            entity: sensor.battery_state_of_charge
            grid_options: {columns: 4}
          - type: tile
            entity: sensor.electricity_price
            grid_options: {columns: 4}
```

### A small panel by the door

The shield on its own, and below it whether the door is locked. On a wall of 128 × 64 pixels a few large things are easier to read than many small ones.

```yaml
views:
  - title: Door
    type: sections
    max_columns: 1
    sections:
      - cards:
          - type: custom:verpixeld-security
            show: shield
            grid_options: {rows: 3}
          - type: tile
            entity: lock.front_door
```

### Try it without your entities

The same cards with `demo: true` need nothing from your home. This lets you see a layout before you fill it in.

```yaml
views:
  - title: Demo
    type: sections
    max_columns: 3
    sections:
      - cards:
          - {type: custom:verpixeld-home, show: sky, demo: true, grid_options: {rows: 5}}
      - cards:
          - {type: custom:verpixeld-room, demo: true, grid_options: {rows: 5}}
      - cards:
          - {type: custom:verpixeld-energy, demo: true, grid_options: {rows: 5}}
```

## When something looks wrong

- **A room shows the wrong temperature.** Choose the right sensor in Home Assistant under *Settings → Areas → the room → ⚙ → Temperature sensor*, or name it under `use:`.
- **A thing should not be on the wall.** Put it under `leave_out:`.
- **A card says "Raum nicht gefunden" / "No room".** The name under `area:` differs from the one in Home Assistant. Use the name exactly as it is shown under *Settings → Areas*.
- **Everything is tiny.** There are too many cards for one page. Spread them over two views.
