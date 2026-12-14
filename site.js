// The newest versions come from GitHub's list of releases; without it (offline, blocked) the links open that list.
const root = document.documentElement;
root.classList.add("js");

const seen = new IntersectionObserver((entries) => {
  for (const e of entries) if (e.isIntersecting) { e.target.classList.add("in"); seen.unobserve(e.target); }
}, { rootMargin: "0px 0px -8% 0px" });
for (const el of document.querySelectorAll(".rise")) seen.observe(el);

for (const button of document.querySelectorAll("[data-copy]")) {
  button.addEventListener("click", async () => {
    const before = button.textContent;
    try { await navigator.clipboard.writeText(button.dataset.copy); button.textContent = button.dataset.done; } catch { return; }
    setTimeout(() => { button.textContent = before; }, 2000);
  });
}

// The arrows under a row of cards: one screen of cards per press, faded at the ends, gone when everything fits.
for (const arrows of document.querySelectorAll(".arrows")) {
  const row = arrows.closest("section").querySelector(".row");
  const [back, on] = arrows.children;
  const cards = [...row.children];
  const ends = new Map([[cards[0], back], [cards.at(-1), on]]);
  const edge = new IntersectionObserver((entries) => {
    for (const e of entries) ends.get(e.target).setAttribute("aria-disabled", e.intersectionRatio > .98);
  }, { root: row, threshold: [0, .98, 1] });
  for (const card of ends.keys()) edge.observe(card);
  new ResizeObserver(() => { arrows.hidden = row.scrollWidth <= row.clientWidth + 1; }).observe(row);
  const step = (way) => {
    const card = cards[1].offsetLeft - cards[0].offsetLeft;
    row.scrollBy({ left: way * card * Math.max(1, Math.floor((row.clientWidth - 40) / card) - 1) });
  };
  back.addEventListener("click", () => step(-1));
  on.addEventListener("click", () => step(1));
}

// The equalizer on the page moves as the app's presets do.
const bands = [...document.querySelectorAll(".band")];
const presets = [...document.querySelectorAll("[data-gains]")];
for (const preset of presets) preset.addEventListener("click", () => {
  preset.closest(".tile").classList.add("met");
  for (const p of presets) p.setAttribute("aria-pressed", p === preset);
  preset.dataset.gains.split(" ").forEach((gain, i) => bands[i].style.setProperty("--g", gain / 7));
});

// The first button offers the app for the device in your hand. On the iPhone it leads to the steps: the file alone helps nobody there.
const here = document.querySelector("[data-here]");
const device = [["android", /Android/], ["ios", /iPhone|iPod/], ["windows", /Windows/]].find(([, agent]) => agent.test(navigator.userAgent))?.[0];
if (here && device) {
  here.textContent = here.dataset[device];
  if (device === "ios") here.href = here.dataset.iosHref;
  else here.dataset.app = device;
}

const wanted = [["ios", /^ios-v/, /\.ipa$/], ["windows", /^windows-v/, /\.msi$/], ["android", /^android-v/, /\.apk$/]];
async function newest() {
  const kept = JSON.parse(sessionStorage.getItem("newest") || "null");
  if (kept && Date.now() - kept.at < 600000) return kept.found;
  const found = {};
  // Three lines of versions share the list; the oldest may sit on a later page.
  for (let page = 1; page <= 3 && Object.keys(found).length < wanted.length; page++) {
    const r = await fetch(`https://api.github.com/repos/yourShika/songless/releases?per_page=100&page=${page}`);
    if (!r.ok) break;
    const list = await r.json();
    for (const [app, tag, file] of wanted) {
      if (found[app]) continue;
      for (const release of list) {
        const asset = !release.draft && !release.prerelease && tag.test(release.tag_name) && release.assets.find((a) => file.test(a.name));
        if (asset) { found[app] = { version: release.tag_name.replace(tag, ""), url: asset.browser_download_url, size: asset.size, at: release.published_at }; break; }
      }
    }
    if (list.length < 100) break;
  }
  sessionStorage.setItem("newest", JSON.stringify({ at: Date.now(), found }));
  return found;
}

if (document.querySelector("[data-app]")) newest().then((found) => {
  for (const el of document.querySelectorAll("[data-app]")) {
    const f = found[el.dataset.app];
    if (!f || !f.url.startsWith("https://github.com/yourShika/songless/")) continue;
    if (el.tagName === "A") el.href = f.url;
    else el.textContent = `${f.version}, ${new Date(f.at).toLocaleDateString(root.lang, { day: "numeric", month: "long", year: "numeric" })}, ${(f.size / 1048576).toLocaleString(root.lang, { maximumFractionDigits: 0 })} MB`;
  }
}).catch(() => {});
