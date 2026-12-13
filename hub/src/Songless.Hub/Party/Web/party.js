'use strict';
// The page guests of a party see: their name, what plays, a search, their wishes and the queue with its votes. The key of
// the party is the part of the address after "#"; it and the guest's own key go in headers. Whatever comes from others
// (names, titles) is only ever put in as text.

const TEXTS = {
  en: {
    joinTitle: 'Join the party',
    joinText: 'Wish for songs and vote for what comes next.',
    yourName: 'Your name',
    join: 'Join',
    privacy: 'Everyone here sees your name next to your songs. It is gone when the party ends.',
    now: 'Now playing',
    nothing: 'Nothing is playing right now.',
    paused: 'Paused',
    wish: 'Wish for a song',
    searchLabel: 'Song or artist',
    search: 'Search',
    searching: 'Searching…',
    found: n => n === 1 ? '1 song found' : `${n} songs found`,
    none: 'No songs found. Try other words.',
    tooShort: 'Type at least two letters.',
    closeResults: 'Close the search results',
    add: 'Wish',
    addLabel: t => `Wish for ${t}`,
    coming: 'Coming up',
    left: n => n === 0 ? 'You have made all your wishes for now. There is room again once one of them has played.' : n === 1 ? 'You can wish for 1 more song.' : `You can wish for ${n} more songs.`,
    approve: 'The host looks at every wish first.',
    mine: 'Your wishes',
    next: 'Coming up',
    nextEmpty: 'Nothing is in the queue yet. Wish for something.',
    votesNote: 'Wishes with more votes play sooner.',
    by: n => `Wish from ${n}`,
    byMe: 'Your wish',
    voteLabel: (t, n) => `Vote for ${t}, votes: ${n}`,
    withdraw: t => `Take back ${t}`,
    waiting: 'Waiting for the host',
    queued: 'In the queue',
    playing: 'Playing now',
    played: 'Was played',
    declined: 'The host said no',
    removed: 'Taken out of the queue',
    doneWaiting: 'Sent. The host decides.',
    doneQueued: 'Your song is in the queue.',
    doneVote: 'Someone wished for it already. You voted for it.',
    overTitle: 'The party is over',
    overText: 'Thanks for being there. You can close this page.',
    lostTitle: 'The party can’t be reached',
    lostText: 'It is probably over, or your phone isn’t in the same Wi-Fi any more.',
    again: 'Try again',
    linkTitle: 'This link doesn’t work',
    linkText: 'Scan the QR code of the party again.',
    blockedTitle: 'You can’t take part any more',
    blockedText: 'The host has blocked you from this party.',
    offline: 'No connection to the party. Are you in the same Wi-Fi?',
    e_name: 'Please type a name.',
    e_full: 'The party is full right now. Try again later.',
    e_limit: 'You have made all your wishes for now.',
    e_already: 'This song is already coming up.',
    e_declined: 'The host said no to this song.',
    e_slow: 'That was a bit much at once. Wait a moment.',
    e_gone: 'That isn’t possible any more. Search for the song again.',
    e_search: 'The search doesn’t work right now. Try again in a moment.',
    e_bad: 'That didn’t work.',
    e_net: 'No connection to the party.',
  },
  de: {
    joinTitle: 'Mach bei der Party mit',
    joinText: 'Wünsch dir Songs und stimm ab, was als Nächstes kommt.',
    yourName: 'Dein Name',
    join: 'Mitmachen',
    privacy: 'Alle hier sehen deinen Namen bei deinen Songs. Nach der Party ist er weg.',
    now: 'Jetzt läuft',
    nothing: 'Gerade läuft nichts.',
    paused: 'Pausiert',
    wish: 'Song wünschen',
    searchLabel: 'Song oder Künstler',
    search: 'Suchen',
    searching: 'Suche läuft …',
    found: n => n === 1 ? '1 Song gefunden' : `${n} Songs gefunden`,
    none: 'Keine Songs gefunden. Versuch es mit anderen Wörtern.',
    tooShort: 'Gib mindestens zwei Buchstaben ein.',
    closeResults: 'Suchergebnisse schließen',
    add: 'Wünschen',
    addLabel: t => `${t} wünschen`,
    coming: 'Kommt schon',
    left: n => n === 0 ? 'Mehr Wünsche gehen gerade nicht. Sobald einer gelaufen ist, kannst du dir wieder etwas wünschen.' : n === 1 ? 'Du kannst dir noch 1 Song wünschen.' : `Du kannst dir noch ${n} Songs wünschen.`,
    approve: 'Der Gastgeber sieht sich jeden Wunsch erst an.',
    mine: 'Deine Wünsche',
    next: 'Als Nächstes',
    nextEmpty: 'In der Warteschlange ist noch nichts. Wünsch dir etwas.',
    votesNote: 'Wünsche mit mehr Stimmen kommen früher dran.',
    by: n => `Wunsch von ${n}`,
    byMe: 'Dein Wunsch',
    voteLabel: (t, n) => `Für ${t} stimmen, Stimmen: ${n}`,
    withdraw: t => `${t} zurücknehmen`,
    waiting: 'Wartet auf den Gastgeber',
    queued: 'In der Warteschlange',
    playing: 'Läuft gerade',
    played: 'Wurde gespielt',
    declined: 'Vom Gastgeber abgelehnt',
    removed: 'Aus der Warteschlange genommen',
    doneWaiting: 'Geschickt. Der Gastgeber entscheidet.',
    doneQueued: 'Dein Song ist in der Warteschlange.',
    doneVote: 'Den hat sich schon jemand gewünscht. Du hast dafür gestimmt.',
    overTitle: 'Die Party ist vorbei',
    overText: 'Schön, dass du dabei warst. Du kannst diese Seite schließen.',
    lostTitle: 'Die Party ist nicht erreichbar',
    lostText: 'Wahrscheinlich ist sie vorbei, oder dein Handy ist nicht mehr im selben WLAN.',
    again: 'Noch einmal versuchen',
    linkTitle: 'Dieser Link geht nicht',
    linkText: 'Scanne den QR-Code der Party noch einmal.',
    blockedTitle: 'Du kannst nicht mehr mitmachen',
    blockedText: 'Der Gastgeber hat dich für diese Party gesperrt.',
    offline: 'Keine Verbindung zur Party. Bist du im selben WLAN?',
    e_name: 'Bitte gib einen Namen ein.',
    e_full: 'Die Party ist gerade voll. Versuch es später noch einmal.',
    e_limit: 'Mehr Wünsche gehen gerade nicht.',
    e_already: 'Dieser Song kommt schon.',
    e_declined: 'Diesen Song hat der Gastgeber abgelehnt.',
    e_slow: 'Das war etwas viel auf einmal. Warte kurz.',
    e_gone: 'Das geht nicht mehr. Such den Song noch einmal.',
    e_search: 'Die Suche geht gerade nicht. Versuch es gleich noch einmal.',
    e_bad: 'Das hat nicht geklappt.',
    e_net: 'Keine Verbindung zur Party.',
  },
  pl: {
    joinTitle: 'Dołącz do imprezy',
    joinText: 'Zamawiaj utwory i głosuj, co zagra następne.',
    yourName: 'Twoje imię',
    join: 'Dołącz',
    privacy: 'Wszyscy widzą tu Twoje imię przy Twoich utworach. Po imprezie znika.',
    now: 'Teraz gra',
    nothing: 'Teraz nic nie gra.',
    paused: 'Wstrzymano',
    wish: 'Zamów utwór',
    searchLabel: 'Utwór lub wykonawca',
    search: 'Szukaj',
    searching: 'Szukam…',
    found: n => `Znalezione utwory: ${n}`,
    none: 'Brak utworów. Spróbuj innych słów.',
    tooShort: 'Wpisz co najmniej dwie litery.',
    closeResults: 'Zamknij wyniki wyszukiwania',
    add: 'Zamów',
    addLabel: t => `Zamów ${t}`,
    coming: 'Zaraz zagra',
    left: n => n === 0 ? 'Na razie nie można zamówić więcej. Gdy któryś z Twoich utworów zagra, znów będzie miejsce.' : `Możesz jeszcze zamówić utworów: ${n}.`,
    approve: 'Gospodarz najpierw sprawdza każde życzenie.',
    mine: 'Twoje życzenia',
    next: 'Następne',
    nextEmpty: 'Kolejka jest jeszcze pusta. Zamów coś.',
    votesNote: 'Życzenia z większą liczbą głosów grają wcześniej.',
    by: n => `Życzenie od: ${n}`,
    byMe: 'Twoje życzenie',
    voteLabel: (t, n) => `Głosuj na ${t}, głosy: ${n}`,
    withdraw: t => `Wycofaj ${t}`,
    waiting: 'Czeka na gospodarza',
    queued: 'W kolejce',
    playing: 'Teraz gra',
    played: 'Już po odtworzeniu',
    declined: 'Odrzucone przez gospodarza',
    removed: 'Usunięte z kolejki',
    doneWaiting: 'Wysłane. Decyduje gospodarz.',
    doneQueued: 'Twój utwór jest w kolejce.',
    doneVote: 'Ktoś już o niego prosi. Twój głos został dodany.',
    overTitle: 'Impreza się skończyła',
    overText: 'Dzięki za udział. Możesz zamknąć tę stronę.',
    lostTitle: 'Brak połączenia z imprezą',
    lostText: 'Pewnie już się skończyła albo telefon nie jest w tej samej sieci Wi-Fi.',
    again: 'Spróbuj ponownie',
    linkTitle: 'Ten link nie działa',
    linkText: 'Zeskanuj kod QR imprezy jeszcze raz.',
    blockedTitle: 'Nie możesz już brać udziału',
    blockedText: 'Gospodarz zablokował Ci udział w tej imprezie.',
    offline: 'Brak połączenia z imprezą. Czy to ta sama sieć Wi-Fi?',
    e_name: 'Wpisz imię.',
    e_full: 'Impreza jest teraz pełna. Spróbuj później.',
    e_limit: 'Na razie nie można zamówić więcej.',
    e_already: 'Ten utwór zaraz zagra.',
    e_declined: 'Ten utwór został odrzucony przez gospodarza.',
    e_slow: 'Trochę za dużo naraz. Poczekaj chwilę.',
    e_gone: 'To już niemożliwe. Wyszukaj utwór jeszcze raz.',
    e_search: 'Wyszukiwanie teraz nie działa. Spróbuj za chwilę.',
    e_bad: 'Nie udało się.',
    e_net: 'Brak połączenia z imprezą.',
  },
};

const language = (navigator.languages && navigator.languages.length ? navigator.languages : [navigator.language || 'en'])
  .map(l => String(l).slice(0, 2).toLowerCase()).find(l => l in TEXTS) || 'en';
const T = TEXTS[language];
const $ = id => document.getElementById(id);

document.documentElement.lang = language;
for (const element of document.querySelectorAll('[data-t]')) element.textContent = T[element.dataset.t];
$('query').placeholder = T.searchLabel;

const party = location.hash.slice(1);
const STORE = 'songless-party';
let guest = '';
let version = 0;
let view = null;
let results = [];
let over = false;
let failures = 0;
let failingSince = 0;
/** The party couldn't be reached for a while: its page was taken away. */
let lost = false;
const LOST_AFTER = 30000;

// The guest's key, so that a reload (or the same code scanned again) is the same guest. Only while the party lasts.
function load() {
  try {
    const saved = JSON.parse(localStorage.getItem(STORE) || 'null');
    if (saved && saved.party === party) return String(saved.guest || '');
    localStorage.removeItem(STORE);
  } catch { /* a private window */ }
  return '';
}
function save(key) {
  guest = key;
  try {
    if (key) localStorage.setItem(STORE, JSON.stringify({ party, guest: key }));
    else localStorage.removeItem(STORE);
  } catch { /* a private window: until the page is closed */ }
}

// MARK: Asking

class Refused extends Error {
  constructor(code) { super(code); this.code = code; }
}

async function ask(path, body, limit = 35000) {
  const stop = new AbortController();
  const timer = setTimeout(() => stop.abort(), limit);
  try {
    const headers = { 'X-Party': party, 'X-Guest': guest };
    if (body) headers['Content-Type'] = 'application/json';
    const answer = await fetch(path, {
      method: body ? 'POST' : 'GET', headers, body: body && JSON.stringify(body),
      credentials: 'omit', cache: 'no-store', redirect: 'error', signal: stop.signal,
    });
    const text = answer.status === 204 ? '' : await answer.text();
    const data = text ? JSON.parse(text) : {};
    if (!answer.ok) throw new Refused(typeof data.error === 'string' ? data.error : 'bad');
    return data;
  } catch (e) {
    throw e instanceof Refused ? e : new Refused('net');
  } finally {
    clearTimeout(timer);
  }
}

/** The refusals that change the whole page. True when it was one. */
function leaves(code) {
  if (code === 'ended') end(T.overTitle, T.overText);
  else if (code === 'link') end(T.linkTitle, T.linkText);
  else if (code === 'blocked') end(T.blockedTitle, T.blockedText);
  else if (code === 'join') { save(''); lost = false; version = 0; view = null; show('join'); }
  else return false;
  return true;
}

function end(title, text) {
  over = true;
  save('');
  say(title, text, false);
}

/** A page with a message instead of the party: nothing of the party, its guests and wishes is kept behind it. */
function say(title, text, canTryAgain) {
  view = null;
  version = 0;
  results = [];
  for (const list of ['results', 'wishes', 'queue', 'now-song']) $(list).replaceChildren();
  delete $('now-song').dataset.shape;
  $('me').textContent = $('query').value = $('search-state').textContent = $('toast').textContent = '';
  $('results-close').hidden = $('me').hidden = $('offline').hidden = true;
  $('message-title').textContent = title;
  $('message-text').textContent = text;
  $('again').hidden = !canTryAgain;
  $('again').disabled = false;
  show('message');
  $('message-title').focus();
}

/** The host may have ended the party while this phone slept: then nobody is there any more to say so. */
function lose() {
  lost = true;
  say(T.lostTitle, T.lostText, true);
}

function show(part) {
  for (const id of ['message', 'join', 'party']) $(id).hidden = id !== part;
}

let toastTimer = 0;
function toast(text) {
  const toast = $('toast');
  toast.textContent = text;
  toast.classList.add('shown');
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => { toast.classList.remove('shown'); toast.textContent = ''; }, 4500);
}

function complain(e) {
  const code = e instanceof Refused ? e.code : 'bad';
  if (!leaves(code)) toast(T['e_' + code] || T.e_bad);
}

// MARK: Drawing

function make(tag, className, text) {
  const element = document.createElement(tag);
  if (className) element.className = className;
  if (text !== undefined) element.textContent = text;
  return element;
}

function icon(path) {
  const svg = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
  svg.setAttribute('viewBox', '0 0 24 24');
  svg.setAttribute('width', '20');
  svg.setAttribute('height', '20');
  svg.setAttribute('aria-hidden', 'true');
  const line = document.createElementNS('http://www.w3.org/2000/svg', 'path');
  line.setAttribute('d', path);
  line.setAttribute('fill', 'none');
  line.setAttribute('stroke', 'currentColor');
  line.setAttribute('stroke-width', '2');
  line.setAttribute('stroke-linecap', 'round');
  line.setAttribute('stroke-linejoin', 'round');
  svg.append(line);
  return svg;
}
const UP = 'M12 19V6M6 11l6-6 6 6', CROSS = 'M6 6l12 12M18 6L6 18';

function cover(song) {
  if (!song.art || !/^https:\/\//.test(song.art)) return make('span', 'cover');
  const image = make('img', 'cover');
  image.alt = '';
  image.loading = 'lazy';
  image.decoding = 'async';
  image.referrerPolicy = 'no-referrer';
  image.addEventListener('error', () => image.replaceWith(make('span', 'cover')));
  image.src = song.art;
  return image;
}

function row(song, label, isBad) {
  const row = make('div', 'song');
  const text = make('div', 'text');
  text.append(make('span', 'title', song.title), make('span', 'artist', song.artist));
  if (label) text.append(make('span', isBad ? 'by is-bad' : 'by', label));
  row.append(cover(song), text);
  return row;
}

/** Only rows that changed are made anew, so nothing flickers and the focus stays where it is. */
function fill(list, songs, keyOf, makeRow) {
  const old = new Map([...list.children].map(li => [li.dataset.key, li]));
  const focused = document.activeElement && document.activeElement.closest('li');
  const refocus = focused && list.contains(focused) ? focused.dataset.key : null;
  const items = songs.map((song, i) => {
    const key = String(keyOf(song, i));
    const shape = JSON.stringify(song);
    const kept = old.get(key);
    if (kept && kept.dataset.shape === shape) return kept;
    const li = make('li');
    li.dataset.key = key;
    li.dataset.shape = shape;
    li.append(makeRow(song));
    return li;
  });
  list.replaceChildren(...items);
  if (refocus !== null) {
    const again = items.find(li => li.dataset.key === refocus);
    const button = again && again.querySelector('button');
    if (button && document.activeElement !== button) button.focus({ preventScroll: true });
  }
}

const byText = song => song.mine ? T.byMe : song.by ? T.by(song.by) : '';

function draw() {
  $('me').textContent = view.me;
  $('me').hidden = false;
  const now = $('now-song');
  const shape = JSON.stringify([view.now || null, view.playing]);
  if (now.dataset.shape !== shape) {
    now.dataset.shape = shape;
    now.replaceChildren(view.now
      ? row(view.now, [byText(view.now), view.playing ? '' : T.paused].filter(Boolean).join(' · '))
      : make('p', 'none', T.nothing));
  }
  $('left').textContent = [T.left(view.left), view.approve ? T.approve : ''].filter(Boolean).join(' ');

  $('mine').hidden = view.wishes.length === 0;
  fill($('wishes'), view.wishes, s => s.wish, song => {
    const line = row(song, T[song.status] || '', song.status === 'declined' || song.status === 'removed');
    if (song.status === 'waiting' || song.status === 'queued') {
      const back = make('button', 'act');
      back.type = 'button';
      back.append(icon(CROSS));
      back.setAttribute('aria-label', T.withdraw(song.title));
      back.addEventListener('click', () => act(back, '/api/withdraw', { wish: song.wish }));
      line.append(back);
    }
    return line;
  });

  const votable = view.voting && view.queue.some(s => s.wish);
  $('votes-note').hidden = !votable;
  $('next-empty').hidden = view.queue.length > 0;
  let places = new Map();
  fill($('queue'), view.queue, s => {
    // Songs the host queued have no id here; the same one twice counts up.
    const name = s.wish || `${s.title}\n${s.artist}`;
    const n = (places.get(name) || 0) + 1;
    places.set(name, n);
    return `${name}\n${n}`;
  }, song => {
    const line = row(song, byText(song));
    if (song.wish && view.voting) {
      const vote = make('button', 'act vote');
      vote.type = 'button';
      vote.append(icon(UP), make('span', '', String(song.votes)));
      vote.setAttribute('aria-pressed', String(!!song.voted));
      vote.setAttribute('aria-label', T.voteLabel(song.title, song.votes));
      vote.disabled = !!song.mine;
      vote.addEventListener('click', () => act(vote, '/api/vote', { wish: song.wish, on: !song.voted }));
      line.append(vote);
    }
    return line;
  });
}

async function act(button, path, body) {
  button.disabled = true;
  try {
    await ask(path, body);
  } catch (e) {
    complain(e);
  } finally {
    button.disabled = false;
  }
}

// MARK: Searching and wishing

function drawResults() {
  $('results-close').hidden = results.length === 0;
  fill($('results'), results, s => s.ref, song => {
    const line = row(song);
    const add = make('button', 'act', song.coming ? T.coming : T.add);
    add.type = 'button';
    add.disabled = !!song.coming;
    if (!song.coming) add.setAttribute('aria-label', T.addLabel(song.title));
    add.addEventListener('click', () => wish(song, add));
    line.append(add);
    return line;
  });
}

async function wish(song, button) {
  button.disabled = true;
  try {
    const { status } = await ask('/api/wish', { ref: song.ref });
    toast(status === 'vote' ? T.doneVote : status === 'waiting' ? T.doneWaiting : T.doneQueued);
    results = results.map(s => s.ref === song.ref ? { ...s, coming: true } : s);
    drawResults();
  } catch (e) {
    button.disabled = false;
    complain(e);
  }
}

let searching = false;
$('search').addEventListener('submit', async event => {
  event.preventDefault();
  const query = $('query').value.trim();
  if (searching) return;
  if (query.length < 2) { $('search-state').textContent = T.tooShort; return; }
  searching = true;
  $('query').blur();
  $('search-state').textContent = T.searching;
  try {
    const found = await ask('/api/search', { query });
    results = Array.isArray(found.songs) ? found.songs : [];
    $('search-state').textContent = results.length ? T.found(results.length) : T.none;
    drawResults();
  } catch (e) {
    $('search-state').textContent = '';
    complain(e);
  } finally {
    searching = false;
  }
});

$('results-close').addEventListener('click', () => {
  results = [];
  drawResults();
  $('search-state').textContent = '';
  $('query').value = '';
  $('query').focus();
});

// MARK: Joining, and staying up to date

$('join').addEventListener('submit', async event => {
  event.preventDefault();
  const button = event.target.querySelector('button');
  const problem = $('join-problem');
  problem.hidden = true;
  button.disabled = true;
  try {
    const joined = await ask('/api/join', { name: $('name').value });
    save(joined.key);
    version = 0;
    follow();
  } catch (e) {
    const code = e instanceof Refused ? e.code : 'bad';
    if (code === 'join' || !leaves(code)) {
      problem.textContent = T['e_' + code] || T.e_bad;
      problem.hidden = false;
    }
  } finally {
    button.disabled = false;
  }
});

let following = 0;
async function follow() {
  const me = ++following;
  while (!over && guest && me === following) {
    // A page nobody looks at asks for nothing; it catches up once it is seen again.
    if (document.hidden) return;
    try {
      const next = await ask(`/api/state?v=${version}`, undefined, lost ? 8000 : 35000);
      if (me !== following || over) return;
      failures = 0;
      lost = false;
      $('offline').hidden = true;
      view = next;
      version = next.v;
      draw();
      if ($('party').hidden) show('party');
    } catch (e) {
      if (me !== following || over) return;
      if (leaves(e.code)) return;
      // Asked once more from the page that says so (`again`, or the phone was unlocked).
      if (lost) return;
      if (failures++ === 0) failingSince = Date.now();
      if (e.code === 'net' && failures > 1 && Date.now() - failingSince >= LOST_AFTER) { lose(); return; }
      if (failures > 1) {
        $('offline').textContent = T.offline;
        $('offline').hidden = false;
      }
      await new Promise(done => setTimeout(done, Math.min(15000, 1000 * failures)));
    }
  }
}
document.addEventListener('visibilitychange', () => {
  if (document.hidden || !guest || over) return;
  // Just unlocked: the Wi-Fi gets a moment to come back.
  failures = 0;
  follow();
});
$('again').addEventListener('click', async () => {
  $('again').disabled = true;
  await follow();
  $('again').disabled = false;
  if (lost) toast(T.offline);
});

if (!party) {
  end(T.linkTitle, T.linkText);
} else {
  guest = load();
  if (guest) follow();
  else show('join');
}
// The address changed to another party's (its code scanned in the same tab): a fresh start.
window.addEventListener('hashchange', () => location.reload());
