import { mkdirSync, cpSync, writeFileSync } from 'node:fs'
import { join } from 'node:path'
import { fileURLToPath } from 'node:url'
import { landscape, logo, social } from './lib/art.mjs'
import { icon } from './lib/icons.mjs'
import { renderGuide } from './lib/guide.mjs'
import { renderHome } from './lib/home.mjs'

const root = fileURLToPath(new URL('.', import.meta.url))
const dist = join(root, 'dist')
const origin = 'https://vigosss.github.io'
const base = '/AutoMouseClicker/'
const repo = 'https://github.com/vigosss/AutoMouseClicker'
const assets = base + 'assets/'
const titles = {
  zh: ['智点精灵 Ming AutoClicker｜免费的 Windows 鼠标连点器与键鼠录制工具', '智点精灵使用教程｜鼠标连点、键鼠录制、自动化宏与定时任务'],
  en: ['Ming AutoClicker | Free Windows Auto Clicker & Macro Recorder', 'Ming AutoClicker User Guide | Clicks, Macros & Scheduled Tasks']
}
const summaries = {
  zh: ['免费下载开源的 Windows 鼠标连点器智点精灵。录制和回放键鼠操作，用可视化宏完成找图、找色、OCR 识别和定时任务。', '从设置连点和录制回放开始，跟随图文教程编辑第一个宏，学习找图、OCR、脚本调试、定时任务与数据备份。'],
  en: ['Download Ming AutoClicker for Windows. Automate mouse clicks, record and replay keystrokes, build visual macros with image matching and OCR, and schedule tasks.', 'Set up auto clicking, replay mouse and keyboard input, create and debug your first macro, use image recognition and OCR, and schedule your workflows.']
}

function documentPage(lang, guide) {
  const en = lang === 'en'
  const t = (zh, english) => en ? english : zh
  const home = base + (en ? 'en/' : '')
  const leaf = guide ? 'guide/' : ''
  const canonical = origin + home + leaf
  const chinese = base + leaf
  const english = base + 'en/' + leaf
  const title = titles[lang][+guide]
  const description = summaries[lang][+guide]
  const og = origin + assets + `share-${lang}.png`
  const brand = `<a href="${home}" class="brand"><img src="${assets}ming.svg" alt="" width="38" height="38">${t('智点精灵', 'Ming AutoClicker')}</a>`
  const schema = {
    '@context': 'https://schema.org', url: canonical, description,
    ...(guide ? { '@type': 'TechArticle', headline: title, inLanguage: t('zh-CN','en') } : {
      '@type': 'SoftwareApplication', name: 'Ming AutoClicker', alternateName: '智点精灵',
      applicationCategory: 'UtilitiesApplication', operatingSystem: 'Windows', image: og,
      license: repo + '/blob/main/LICENSE', downloadUrl: repo + '/releases/latest',
      offers: { '@type': 'Offer', price: '0', priceCurrency: 'USD' }
    })
  }
  const links = [
    [home + '#features', t('功能介绍', 'Features')],
    [home + '#preview', t('软件预览', 'Preview')],
    [home + 'guide/', t('使用教程', 'Guide')],
    [home + '#releases', t('更新日志', 'Releases')],
    [home + '#faq', t('常见问题', 'FAQ')]
  ]
  const themes = [['system', t('跟随系统','System')],['light', t('浅色','Light')],['dark', t('深色','Dark')]]
  return `<!doctype html>
<html lang="${t('zh-CN', 'en')}">
<head>
  <meta charset="utf-8">
  <meta name="viewport" content="width=device-width,initial-scale=1">
  <title>${title.replaceAll('&','&amp;')}</title>
  <meta name="description" content="${description}">
  <link rel="canonical" href="${canonical}">
  <link rel="alternate" hreflang="zh-CN" href="${origin + chinese}">
  <link rel="alternate" hreflang="en" href="${origin + english}">
  <link rel="alternate" hreflang="x-default" href="${origin + chinese}">
  <meta property="og:type" content="${guide ? 'article' : 'website'}">
  <meta property="og:locale" content="${t('zh_CN','en_US')}">
  <meta property="og:url" content="${canonical}">
  <meta property="og:title" content="${title}">
  <meta property="og:description" content="${description}">
  <meta property="og:image" content="${og}">
  <meta property="og:image:width" content="1200">
  <meta property="og:image:height" content="630">
  <meta name="twitter:card" content="summary_large_image">
  <meta name="twitter:image" content="${og}">
  <link rel="icon" href="${assets}ming.svg" type="image/svg+xml">
  <script type="application/ld+json">${JSON.stringify(schema)}</script>
  <script>
    document.documentElement.classList.add('js')
    try { document.documentElement.dataset.theme = localStorage.getItem('ming-theme') || 'system' } catch {}
  </script>
  <link rel="stylesheet" href="${assets}site.css">
  <link rel="stylesheet" href="${assets}${guide ? 'guide' : 'home'}.css">
  <script defer src="${assets}site.js"></script>
  ${guide ? `<script defer src="${assets}guide.js"></script>` : `<script type="module" src="${assets}release.js"></script>`}
</head>
<body>
<a class="skip" href="#main">${t('跳到主要内容','Skip to content')}</a>
<header class="topbar"><div class="wrap bar">
  ${brand}
  <nav id="navigation" aria-label="${t('主导航','Main')}">
    ${links.map(([url, name]) => `<a href="${url}"${url === home+leaf ? ' aria-current="page"' : ''}>${name}</a>`).join('')}
  </nav>
  <div class="tools">
    <a class="git" href="${repo}" aria-label="GitHub">${icon('github')}<span>GitHub</span></a>
    <a data-language href="${en ? chinese : english}" lang="${t('en','zh-CN')}" aria-label="${t('EN · English','中文（简体）')}">${icon('globe')}${t('EN','中文')}</a>
    <details class="theme">
      <summary aria-label="${t('切换主题','Change theme')}" title="${t('切换主题','Change theme')}">${icon('light') + icon('dark')}</summary>
      <div>${themes.map(([key,label]) => `<button type="button" data-mode="${key}">${icon(key)}${label}${icon('check')}</button>`).join('')}</div>
    </details>
    <button type="button" class="hamburger" aria-expanded="false" aria-controls="navigation" aria-label="${t('导航菜单','Navigation menu')}">${icon('menu') + icon('close')}</button>
  </div>
</div></header>
<main id="main">${guide ? renderGuide(lang, base) : renderHome({lang, home, assets, repo})}</main>
<footer><div class="wrap">
  ${brand}<span>© 2026 M-ing</span>
  <nav aria-label="${t('页脚','Footer')}">
    <a href="${repo}">GitHub</a>
    <a href="${repo}/issues">${t('问题反馈','Feedback')}</a>
    <a href="${repo}/blob/main/LICENSE">GPL-3.0</a>
    <a href="${repo}/releases">${t('历史版本','All releases')}</a>
  </nav>
</div></footer>
<dialog class="viewer" aria-label="${t('软件截图','Screenshot')}">
  <button type="button" aria-label="${t('关闭','Close')}">${icon('close')}</button>
  <div></div>
</dialog>
</body>
</html>`
}

const save = (file, data) => writeFileSync(join(dist, file), data)
cpSync(join(root, 'assets'), join(dist, 'assets'), {recursive:true})
cpSync(join(root, '../docs/images'), join(dist, 'assets/images'), {recursive:true})
const night = landscape(true)
save('assets/night.png', night)
save('assets/day.png', landscape(false))
save('assets/ming.svg', logo)
const pages = []
for (const lang of ['zh','en']) {
  save(`assets/share-${lang}.png`, social(lang === 'en', night))
  for (const guide of [false,true]) {
    const path = (lang === 'en' ? 'en/' : '') + (guide ? 'guide/' : '')
    mkdirSync(join(dist,path), {recursive:true})
    save(path+'index.html', documentPage(lang,guide))
    pages.push(origin+base+path)
  }
}
save('sitemap.xml', `<?xml version="1.0" encoding="UTF-8"?>
<urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">
${pages.map(url => `  <url><loc>${url}</loc></url>`).join('\n')}
</urlset>`)
console.log(`Built ${pages.length} pages for ${origin+base}`)
