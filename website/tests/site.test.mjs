import assert from 'node:assert/strict'
import { readFileSync, readdirSync } from 'node:fs'
import { sep } from 'node:path'
import test from 'node:test'
import { parse } from 'parse5'

const base = 'https://vigosss.github.io/AutoMouseClicker/'
const { origin, pathname } = new URL(base)
const dist = new URL('../dist/', import.meta.url)
const read = file => readFileSync(new URL(file, dist), 'utf8')
const files = new Set(readdirSync(dist, { recursive: true }).map(file => file.split(sep).join('/')))

function* elements(node) {
  if (node.tagName) {
    const attrs = Object.fromEntries(node.attrs.map(a => [a.name, a.value]))
    yield { tag: node.tagName, ...attrs, text: node.childNodes.map(n => n.value ?? '').join('').trim() }
  }
  for (const child of node.childNodes ?? []) yield* elements(child)
}

const pages = new Map(['', 'en/', 'guide/', 'en/guide/'].map(path => [
  path, [...elements(parse(read(path + 'index.html')))]
]))

function checkLink(from, link) {
  const url = new URL(link, base + from)
  if (url.origin !== origin) return
  const message = `${from} → ${link}`
  assert.ok(url.href.startsWith(base), message)
  const path = decodeURIComponent(url.pathname.slice(pathname.length)).replace(/(^|\/)index\.html$/, '$1')
  assert.ok(files.has(!path || path.endsWith('/') ? path + 'index.html' : path), message)
  if (url.hash && pages.has(path)) {
    const id = decodeURIComponent(url.hash.slice(1))
    assert.ok(pages.get(path).some(e => e.id === id), message)
  }
}

for (const [path, nodes] of pages) {
  test(`${base + path} metadata and static content`, () => {
    assert.ok(nodes.find(e => e.tag === 'title')?.text)
    assert.ok(nodes.find(e => e.tag === 'meta' && e.name === 'description')?.content?.trim())
    assert.equal(nodes.find(e => e.rel === 'canonical')?.href, base + path)
    const zh = path.replace(/^en\//, '')
    for (const [lang, target] of Object.entries({ 'zh-CN': zh, en: 'en/' + zh, 'x-default': zh })) {
      assert.equal(nodes.find(e => e.rel === 'alternate' && e.hreflang === lang)?.href, base + target)
    }
    if (zh === 'guide/') {
      const chapters = nodes.filter(e => e.tag === 'section' && e['data-alternate'])
      assert.equal(chapters.length, 17)
      const other = pages.get(path === zh ? 'en/' + zh : zh)
      for (const chapter of chapters) {
        assert.ok(other.some(e => e.id === chapter['data-alternate'] && e['data-alternate'] === chapter.id), chapter.id)
      }
    } else {
      const schemas = nodes.filter(e => e.type === 'application/ld+json').map(e => JSON.parse(e.text))
      assert.ok(schemas.flatMap(s => s['@graph'] ?? s).some(s => s['@type'] === 'SoftwareApplication'))
    }
  })

  test(`${base + path} local links, assets and fragments`, () => {
    for (const node of nodes) {
      for (const link of [node.href, node.src, node.poster]) if (link) checkLink(path, link)
      if (node.property === 'og:image' || node.name === 'twitter:image') checkLink(path, node.content)
      if (node.srcset) for (const item of node.srcset.split(',')) checkLink(path, item.trim().split(/\s+/)[0])
    }
  })
}

test('local CSS assets and sitemap URLs', () => {
  for (const file of files) {
    if (!file.endsWith('.css')) continue
    for (const [, link] of read(file).matchAll(/url\(\s*['"]?([^'")\s]+)['"]?\s*\)/g)) checkLink(file, link)
  }
  const urls = [...read('sitemap.xml').matchAll(/<loc>([^<]+)<\/loc>/g)].map(m => m[1].trim())
  assert.deepEqual(urls.sort(), [...pages.keys()].map(path => base + path).sort())
})
