// The OBS overlay: shows what Songless plays, over the local interface's WebSocket. Choices come from the address, before
// or after a "#" (what is after it never leaves the browser, so the token stands there):
//   look=card|bar|minimal|cover   theme=dark|light   align=left|center|right   position=top|middle|bottom
//   progress=0   times=0   cover=0   next=1   hidepaused=1   scale=0.5…4   accent=RRGGBB (else the cover's color)
'use strict';

const options = new URLSearchParams(location.search.slice(1) + '&' + location.hash.slice(1).replace(/#/g, '&'));
const $ = id => document.getElementById(id);
const choice = (name, allowed) => allowed.includes(options.get(name)) ? options.get(name) : allowed[0];
const isOn = (name, usual) => options.has(name) ? !['0', 'false', 'no', 'off'].includes(options.get(name)) : usual;

const token = options.get('token') || '';
const accent = /^[0-9a-f]{6}$/i.test((options.get('accent') || '').replace('#', '')) ? '#' + options.get('accent').replace('#', '') : null;
const hidePaused = isOn('hidepaused', false);
const still = matchMedia('(prefers-reduced-motion: reduce)');

const look = choice('look', ['card', 'bar', 'minimal', 'cover']);
document.body.classList.add(
  look === 'cover' ? 'cover-look' : look,
  choice('theme', ['dark', 'light']),
  choice('align', ['left', 'center', 'right']),
  choice('position', ['bottom', 'middle', 'top']));
document.body.classList.toggle('noprogress', !isOn('progress', true));
document.body.classList.toggle('notimes', !isOn('times', true));
document.body.classList.toggle('nocover', !isOn('cover', true));
const root = document.documentElement.style;
root.setProperty('--scale', String(Math.min(4, Math.max(0.5, parseFloat(options.get('scale')) || 1))));

const words = {
  en: { token: 'Songless doesn’t accept this link any more. Copy it again: Settings, Stream Deck & OBS.', next: 'Next: ' },
  de: { token: 'Songless nimmt diesen Link nicht mehr an. Kopier ihn neu: Einstellungen, Stream Deck & OBS.', next: 'Danach: ' },
  pl: { token: 'Songless nie przyjmuje już tego linku. Skopiuj go ponownie: Ustawienia, Stream Deck i OBS.', next: 'Następnie: ' },
};
const text = words[(options.get('lang') || navigator.language || 'en').slice(0, 2)] || words.en;

let status = null;
let received = 0;
let shownTrack = null;
let shownCover = null;
let coverMissing = false;
let coverTries = 0;
let coverCount = 0;
let hideTimer = 0;

function clock(seconds) {
  const s = Math.max(0, Math.floor(seconds));
  const rest = String(s % 60).padStart(2, '0');
  const minutes = Math.floor(s / 60);
  return minutes < 60 ? `${minutes}:${rest}` : `${Math.floor(minutes / 60)}:${String(minutes % 60).padStart(2, '0')}:${rest}`;
}

// A line too long for its place travels to its end and back.
function fit(line) {
  const span = line.firstElementChild;
  line.classList.remove('long');
  const over = span.scrollWidth - line.clientWidth;
  if (over <= 1 || still.matches) return;
  const far = over + 24;
  line.style.setProperty('--far', `-${far}px`);
  line.style.setProperty('--time', `${Math.max(7, far / 22).toFixed(1)}s`);
  line.classList.add('long');
}
const fitAll = () => document.querySelectorAll('.line:not([hidden])').forEach(fit);

function drawTrack(track) {
  $('title').textContent = track.title;
  $('artist').textContent = track.artist;
  coverTries = 0;
  drawCover(track);
  fitAll();
}

function drawCover(track) {
  shownCover = track.cover;
  coverMissing = false;
  coverTries += 1;
  // The address is a new one every time, so the old cover isn't kept.
  coverCount += 1;
  $('cover').onerror = () => {
    coverMissing = true;
    $('cover').removeAttribute('src');
  };
  $('cover').src = `/api/cover?token=${encodeURIComponent(token)}&n=${coverCount}`;
}

// A song can get its cover a moment after it started, and one that couldn't be loaded is asked for again.
function checkCover(track) {
  if (track.cover !== shownCover) coverTries = 0;
  else if (!coverMissing || coverTries >= 3) return;
  drawCover(track);
}

function draw() {
  const overlay = $('overlay');
  const track = status && status.track;
  const visible = !!track && !(hidePaused && status.state === 'paused');
  clearTimeout(hideTimer);
  if (!visible) {
    overlay.classList.remove('shown');
    hideTimer = setTimeout(() => { overlay.hidden = true; }, 400);
    if (!track) shownTrack = null;
    return;
  }
  document.body.classList.toggle('paused', status.state === 'paused');
  root.setProperty('--accent', accent || status.color || '#7ecec8');
  const first = overlay.hidden;
  overlay.hidden = false;
  const follower = status.next && status.next[0];
  $('next').hidden = !isOn('next', false) || !follower;
  const line = follower ? text.next + (follower.artist ? `${follower.title} – ${follower.artist}` : follower.title) : '';
  if ($('nextsong').textContent !== line) {
    $('nextsong').textContent = line;
    if (line) fit($('next'));
  }
  if (shownTrack !== track.id) {
    shownTrack = track.id;
    if (first || still.matches) drawTrack(track);
    else {
      overlay.classList.add('changing');
      setTimeout(() => {
        overlay.classList.remove('changing');
        if (status && status.track && status.track.id === track.id) drawTrack(track);
      }, 230);
    }
  } else if (!overlay.classList.contains('changing')) {
    if ($('title').textContent !== track.title) drawTrack(track);
    else checkCover(track);
  }
  requestAnimationFrame(() => overlay.classList.add('shown'));
  drawProgress();
}

function drawProgress() {
  if (!status || !status.track) return;
  const length = status.duration || 0;
  let position = status.position + (status.playing ? (performance.now() - received) / 1000 * (status.rate || 1) : 0);
  if (length) position = Math.min(position, length);
  $('progress').hidden = !length;
  $('bar').style.transform = `scaleX(${length ? (position / length).toFixed(4) : 0})`;
  $('position').textContent = clock(position);
  $('duration').textContent = length ? clock(length) : '';
}
setInterval(drawProgress, 250);

function hint(message) {
  $('hint').textContent = message || '';
  $('hint').hidden = !message;
}

// Songless may start after OBS, or restart: asked again until it answers.
let wait = 1000;
async function connect() {
  try {
    const answer = await fetch(`/api/status?token=${encodeURIComponent(token)}`, { cache: 'no-store' });
    if (answer.status === 401) {
      hint(text.token);
      status = null;
      draw();
      setTimeout(connect, 10000);
      return;
    }
  } catch { return again(); }
  hint('');
  const socket = new WebSocket(`ws://${location.host}/api/ws?token=${encodeURIComponent(token)}`);
  socket.onmessage = event => {
    const message = JSON.parse(event.data);
    if (message.type !== 'status') return;
    wait = 1000;
    status = message;
    received = performance.now();
    draw();
  };
  socket.onclose = again;
}

function again() {
  status = null;
  draw();
  setTimeout(connect, wait);
  wait = Math.min(wait * 1.6, 15000);
}

addEventListener('resize', fitAll);
connect();
