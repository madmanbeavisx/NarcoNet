// Browser style zoom: ctrl and the wheel, ctrl with + - and 0.
//
// This drives the webview's own zoom rather than a css transform, so text is re-rendered at the new
// size instead of being scaled up. The level is kept in localStorage, which is per application, so
// the window opens where it was left.
import { Window } from "/wails/runtime.js";

const MIN = 0.5;
const MAX = 3;
const STEP = 0.1;
const STORED = "narconet:zoom";

let level = clamp(Number(localStorage.getItem(STORED)) || 1);

function clamp(value) {
  // two decimals, so repeated steps do not drift into 1.2000000000000002
  return Math.min(MAX, Math.max(MIN, Math.round(value * 100) / 100));
}

function setZoom(value) {
  level = clamp(value);
  Window.SetZoom(level);
  localStorage.setItem(STORED, String(level));
}

// restore what was set last time
setZoom(level);

// passive: false, otherwise the browser refuses the preventDefault and the page scrolls as well as
// zooming
window.addEventListener(
  "wheel",
  (event) => {
    if (!event.ctrlKey) return;
    event.preventDefault();
    setZoom(level + (event.deltaY < 0 ? STEP : -STEP));
  },
  { passive: false },
);

window.addEventListener("keydown", (event) => {
  if (!event.ctrlKey) return;
  switch (event.key) {
    case "0":
      event.preventDefault();
      setZoom(1);
      break;
    // the + key reports as "=" without shift on most layouts
    case "+":
    case "=":
      event.preventDefault();
      setZoom(level + STEP);
      break;
    case "-":
      event.preventDefault();
      setZoom(level - STEP);
      break;
  }
});
