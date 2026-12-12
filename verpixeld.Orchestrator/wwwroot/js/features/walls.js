/* ============================================================================
   WALLS - the wall picker in the header of a wall's page
   The list belongs to the orchestrator; walls are added and changed on its overview page (/walls).
   ============================================================================ */

import { WALL_ID } from '../constants.js';
import { onReady } from '../utils/helpers.js';

onReady(async () => {
  const picker = document.getElementById('wall-picker');
  const here = document.documentElement.dataset.wallName;
  if (here) document.title = `${here} – verpixeld`;
  if (!picker) return;
  picker.addEventListener('change', () => location.assign(`/wall/${encodeURIComponent(picker.value)}/`));
  try {
    // Not through api.js: that one talks to the wall this page belongs to.
    const { data } = await (await fetch('/api/walls')).json();
    picker.replaceChildren(...data.walls.map(w => new Option(w.name, w.id, false, w.id === WALL_ID)));
    picker.hidden = data.walls.length < 2;
  } catch (error) {
    console.error('[WALLS]', error);
  }
});
