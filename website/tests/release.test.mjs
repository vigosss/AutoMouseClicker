import assert from 'node:assert/strict';
import test from 'node:test';
import { enhanceDownloads } from '../assets/release.js';

const releases = 'https://github.com/vigosss/AutoMouseClicker/releases';
const fallback = `${releases}/latest`;
const zip = {
  name: 'Ming-AutoClicker-v2.3.4.zip',
  browser_download_url: `${releases}/download/v2.3.4/Ming-AutoClicker-v2.3.4.zip`,
  size: 123 * 1024 ** 2
};
const release = {
  tag_name: 'v2.3.4', published_at: '2026-03-14T23:00:00Z',
  assets: [{ name: 'source.zip' }, zip]
};

function fixture() {
  const links = [0, 1].map(() => Object.assign(new EventTarget(), { href: fallback }));
  const nodes = {
    'a[data-download]': links,
    '[data-version]': [{ textContent: 'Latest' }, { textContent: 'Latest' }],
    '[data-size]': [{ textContent: 'ZIP' }],
    '[data-released]': [{ textContent: '' }]
  };
  const destinations = [];
  const page = {
    querySelectorAll: selector => nodes[selector],
    defaultView: { location: { assign: url => destinations.push(url) } }
  };
  return { page, links, nodes, destinations };
}

function click(link, options = {}) {
  const event = new Event('click', { cancelable: true });
  link.dispatchEvent(Object.assign(event, { button: 0, ...options }));
  return event.defaultPrevented;
}

test('one request updates all download links and labels, including a pending click', async () => {
  const { page, links, nodes, destinations } = fixture();
  const requests = [];
  const pending = enhanceDownloads(page, async url => {
    requests.push(url);
    return Response.json(release);
  });
  assert.ok(click(links[0]));
  assert.ok(click(links[0]));
  assert.deepEqual(destinations, []);
  await pending;
  assert.deepEqual(requests, ['https://api.github.com/repos/vigosss/AutoMouseClicker/releases/latest']);
  assert.deepEqual(destinations, [zip.browser_download_url]);
  for (const link of links) {
    assert.equal(link.href, zip.browser_download_url);
    assert.equal(click(link), false);
  }
  assert.deepEqual(nodes['[data-version]'].map(n => n.textContent), ['v2.3.4', 'v2.3.4']);
  assert.equal(nodes['[data-size]'][0].textContent, '123 MB');
  assert.equal(nodes['[data-released]'][0].textContent, '2026.03.14');
});

test('modified clicks and new tabs keep native behavior during lookup', async () => {
  const { page, links, destinations } = fixture();
  const pending = enhanceDownloads(page, async () => Response.json(release));
  for (const key of ['metaKey', 'shiftKey', 'ctrlKey', 'altKey']) {
    assert.equal(click(links[0], { [key]: true }), false);
  }
  assert.equal(click(links[0], { button: 1 }), false);
  links[1].target = '_blank';
  assert.equal(click(links[1]), false);
  await pending;
  assert.deepEqual(destinations, []);
});

test('rate limits, malformed data and invalid packages keep the release page and original labels', async () => {
  const responses = [
    new Response(null, { status: 403 }), new Response('invalid JSON'),
    ...[
      null, { draft: true }, { prerelease: true }, { tag_name: 'v2.3.4-rc' },
      { assets: [] }, { assets: [{ ...zip, name: 'other.zip' }] },
      { assets: [{ ...zip, browser_download_url: zip.browser_download_url.replace('vigosss', 'other') }] }
    ].map(change => Response.json(change && { ...release, ...change }))
  ];
  for (const response of responses) {
    const { page, links, nodes, destinations } = fixture();
    const pending = enhanceDownloads(page, async () => response);
    assert.ok(click(links[1]));
    await pending;
    assert.deepEqual(destinations, [fallback]);
    assert.ok(links.every(link => link.href === fallback));
    assert.equal(nodes['[data-version]'][0].textContent, 'Latest');
    assert.equal(nodes['[data-size]'][0].textContent, 'ZIP');
    assert.equal(nodes['[data-released]'][0].textContent, '');
    assert.equal(click(links[0]), false);
  }
});

test('the deadline starts at the lookup, not the click', async context => {
  context.mock.timers.enable({ apis: ['setTimeout'] });
  const { page, links, destinations } = fixture();
  const pending = enhanceDownloads(page, (_, { signal }) => new Promise((_, reject) => {
    signal.addEventListener('abort', () => reject(signal.reason));
  }));
  context.mock.timers.tick(3400);
  assert.ok(click(links[0]));
  context.mock.timers.tick(100);
  await pending;
  assert.deepEqual(destinations, [fallback]);
  assert.equal(click(links[1]), false);
});
