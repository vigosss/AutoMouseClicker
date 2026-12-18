const repository = 'vigosss/AutoMouseClicker';
const endpoint = `https://api.github.com/repos/${repository}/releases/latest`;

function findPackage(release) {
  const tag = release?.tag_name;
  if (typeof tag !== 'string' || !/^v\d+\.\d+\.\d+$/.test(tag) ||
      release.draft || release.prerelease || !Array.isArray(release.assets)) return;

  // The release workflow publishes a versioned ZIP alongside GitHub's source archives.
  const name = `Ming-AutoClicker-${tag}.zip`;
  const url = `https://github.com/${repository}/releases/download/${tag}/${name}`;
  return release.assets.find(asset => asset?.name === name && asset.browser_download_url === url);
}

function setText(page, selector, value) {
  for (const node of page.querySelectorAll(selector)) node.textContent = value;
}

export async function enhanceDownloads(page, request = fetch) {
  const links = page.querySelectorAll('a[data-download]');
  if (!links.length) return;

  // Only delay a normal same-tab click while the one shared lookup is pending.
  let clicked;
  function waitForRelease(event) {
    const link = event.currentTarget;
    if (event.defaultPrevented || event.button !== 0 || event.metaKey || event.ctrlKey ||
        event.altKey || event.shiftKey || (link.target && link.target !== '_self')) return;
    event.preventDefault();
    clicked = link;
  }

  const controller = new AbortController();
  const timer = setTimeout(() => controller.abort(), 3500);
  for (const link of links) link.addEventListener('click', waitForRelease);
  try {
    const response = await request(endpoint, { signal: controller.signal });
    if (!response.ok) return;
    const release = await response.json();
    const asset = findPackage(release);
    if (!asset) return;

    for (const link of links) link.href = asset.browser_download_url;
    setText(page, '[data-version]', release.tag_name);
    if (Number.isSafeInteger(asset.size) && asset.size > 0) {
      setText(page, '[data-size]', `${Math.round(asset.size / 1024 ** 2)} MB`);
    }
    if (typeof release.published_at === 'string' && Number.isFinite(Date.parse(release.published_at))) {
      const date = new Date(release.published_at).toISOString().slice(0, 10);
      setText(page, '[data-released]', date.replaceAll('-', '.'));
    }
  } catch {
    // Network errors, timeouts and non-JSON responses leave the static releases/latest link intact.
  } finally {
    clearTimeout(timer);
    for (const link of links) link.removeEventListener('click', waitForRelease);
    if (clicked) page.defaultView.location.assign(clicked.href);
  }
}

if (typeof document !== 'undefined') enhanceDownloads(document);
