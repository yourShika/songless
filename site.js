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

const wanted = [["ios", /^ios-v/, /\.ipa$/], ["windows", /^windows-v/, /\.msi$/]];
async function newest() {
  const kept = JSON.parse(sessionStorage.getItem("releases") || "null");
  if (kept && Date.now() - kept.at < 600000) return kept.found;
  const found = {};
  // Two lines of versions share the list; the older one may sit on a later page.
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
  sessionStorage.setItem("releases", JSON.stringify({ at: Date.now(), found }));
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
