import { readFileSync } from 'node:fs'
import GithubSlugger from 'github-slugger'
import MarkdownIt from 'markdown-it'

const md = new MarkdownIt()
const escape = md.utils.escapeHtml
const fence = md.renderer.rules.fence
md.renderer.rules.fence = (tokens, i, options, env, renderer) => `
  <div class="guide-example">
    <div><span>${escape(tokens[i].info)}</span>
      <button type="button" hidden aria-live="polite">${env.en ? 'Copy code' : '复制代码'}</button>
    </div>
    ${fence(tokens, i, options, env, renderer)}
  </div>`

// The two guides share the same chapter order. Keep the GitHub fragment IDs
// while using the task groups from the source table for the reading order.
function readGuide(locale) {
  const file = new URL(`../../docs/guide.${locale}.md`, import.meta.url)
  const tokens = md.parse(readFileSync(file, 'utf8'), {})
  const slugger = new GithubSlugger()
  const title = tokens[1].content
  const titleId = slugger.slug(title)
  const headings = []
  for (const [i, token] of tokens.entries()) {
    if (token.type !== 'heading_open' || token.tag !== 'h2') continue
    const title = tokens[i + 1].content
    headings.push({ title, id: slugger.slug(title), start: i })
  }
  const intro = tokens.slice(0, headings[0].start)
  const table = intro.findIndex(t => t.type === 'table_open')
  if (table === -1) throw new Error(`Missing chapter directory in ${file.pathname}`)
  const home = intro.findIndex(t => t.children?.some(child =>
    child.type === 'link_open' && child.attrGet('href').startsWith('../README')))
  const groups = []
  for (const token of intro.slice(table)) {
    if (token.type === 'table_close') break
    if (token.type === 'tr_open') groups.push({ links: [] })
    if (token.type !== 'inline') continue
    const group = groups.at(-1)
    group.title ??= token.content
    token.children.forEach((child, i) => {
      if (child.type !== 'link_open') return
      const id = decodeURIComponent(child.attrGet('href').slice(1))
      group.links.push({ id, label: token.children[i + 1].content })
    })
  }
  const chapters = headings.map((heading, i) => ({
    ...heading, body: tokens.slice(heading.start + 3, headings[i + 1]?.start)
  }))
  return {
    title, titleId,
    // Exclude the H1 and the paragraph containing repository navigation.
    intro: intro.slice(home === -1 ? 3 : home + 2, table),
    groups: groups.filter(group => group.links.length),
    chapters
  }
}

const screenshots = {
  'configure-auto-clicking': [
    ['auto-clicker', '鼠标连点', 'Auto Clicker'],
    ['auto-click-options', '位置与参数', 'Position & timing']
  ],
  'record-and-replay': [['recording-playback', '录制与回放', 'Record & Playback']],
  'edit-your-first-macro': [['macro-editor', '树形宏编辑器', 'Macro editor']],
  'import-and-export': [['macro-list', '宏列表与导入导出', 'Macro list and transfer controls']],
  'schedule-a-macro-or-playback': [
    ['schedules', '定时任务列表', 'Scheduled tasks'],
    ['schedule-editor', '编辑任务', 'Task editor']
  ],
  'language-settings': [['settings', '语言和全局热键', 'Language and global hotkeys']]
}

function figures(images, base, en) {
  return `<div class="guide-figures">${images.map(([name, zh, english]) => {
    const file = `${en ? 'en/' : ''}${name}.png`
    const png = readFileSync(new URL(`../../docs/images/${file}`, import.meta.url))
    const url = `${base}assets/images/${file}`
    const caption = escape(en ? english : zh)
    return `<a data-zoom href="${url}" aria-label="${en ? 'Enlarge' : '放大'} ${caption}">
      <img src="${url}" width="${png.readUInt32BE(16)}" height="${png.readUInt32BE(20)}"
        alt="${caption}" ${name === 'auto-clicker' ? 'fetchpriority="high"' : 'loading="lazy"'} decoding="async">
      <span>${caption}<svg width="16" height="16" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5" aria-hidden="true">
        <path d="M2 6V2h4m4 0h4v4m0 4v4h-4m-4 0H2v-4"/></svg></span>
    </a>`
  }).join('')}</div>`
}

export function renderGuide(lang, base) {
  const en = lang === 'en'
  const guide = readGuide(en ? 'en' : 'zh-CN')
  const other = readGuide(en ? 'zh-CN' : 'en')
  if (guide.chapters.length !== other.chapters.length) {
    throw new Error('Keep chapter headings in sync between both user guides')
  }
  const render = tokens => md.renderer.render(tokens, md.options, { en })
  const byId = new Map(guide.chapters.map((chapter, i) => [
    chapter.id, { ...chapter, alternate: other.chapters[i].id }
  ]))
  const order = guide.groups.flatMap(group => group.links.map(link => byId.get(link.id)))
  if (order.includes(undefined) || new Set(order).size !== order.length || order.length !== guide.chapters.length) {
    throw new Error(`Check the table of contents in the ${lang} user guide`)
  }
  const contents = guide.groups.map(group => `
    <p>${escape(group.title)}</p>
    ${group.links.map(link => `<a href="#${link.id}">${escape(link.label)}</a>`).join('')}`).join('')

  function chapter({ title, id, body, alternate }, i) {
    const images = screenshots[en ? id : alternate]
    const split = images ? body.findIndex(t => !t.level && t.nesting === -1) + 1 : 0
    const prev = order[i - 1], next = order[i + 1]
    return `<section id="${id}" data-alternate="${alternate}" class="guide-chapter">
      <h2><a href="#${id}">${escape(title)}</a></h2>
      ${images ? render(body.slice(0, split)) + figures(images, base, en) : ''}
      ${render(body.slice(split))}
      <nav class="guide-pager" aria-label="${en ? 'Chapter navigation' : '章节跳转'}">
        ${prev ? `<a href="#${prev.id}"><span>← ${en ? 'Previous' : '上一节'}</span>${escape(prev.title)}</a>` : ''}
        ${next ? `<a href="#${next.id}"><span>${en ? 'Next' : '下一节'} →</span>${escape(next.title)}</a>` : ''}
      </nav>
    </section>`
  }

  const toc = en ? 'Contents' : '教程目录'
  return `<div class="guide-layout">
    <nav class="guide-nav" aria-label="${toc}">
      <button type="button" aria-expanded="false" aria-controls="guide-topics">${toc}</button>
      <div id="guide-topics">${contents}</div>
    </nav>
    <article class="guide-article">
      <div class="guide-crumb"><a href="${base}${en ? 'en/' : ''}">${en ? 'Home' : '首页'}</a>
        <span aria-hidden="true">/</span> ${en ? 'User guide' : '使用教程'}</div>
      <h1 id="${guide.titleId}">${escape(guide.title)}</h1>
      <div class="guide-intro">${render(guide.intro)}</div>
      ${order.map(chapter).join('')}
    </article>
    <aside class="guide-progress" hidden>
      <div>${en ? 'Reading progress' : '阅读进度'} <span></span></div>
      <progress max="${order.length}" value="1" aria-label="${en ? 'Chapter' : '当前章节'}"></progress>
      <p></p>
      <nav></nav>
      <a href="#${guide.titleId}">↑ ${en ? 'Back to top' : '回到顶部'}</a>
    </aside>
  </div>`
}
