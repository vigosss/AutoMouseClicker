import { readFileSync } from 'node:fs'
import MarkdownIt from 'markdown-it'
import { icon, pixelIcon } from './icons.mjs'

function notes(en) {
  const file = new URL(en ? '../../README.en.md' : '../../README.md', import.meta.url)
  const text = readFileSync(file, 'utf8').replaceAll('\r', '')
  const match = /^### (v\d+\.\d+\.\d+)\n/m.exec(text)
  if (!match) throw new Error(`Missing release notes in ${file}`)
  const section = text.slice(match.index + match[0].length).split(/^#{1,3} /m, 1)[0]
  return { version: match[1], html: new MarkdownIt().render(section.trim()) }
}

const features = [
  ['click', '鼠标连点', 'Auto clicking', '跟随鼠标、固定坐标或绑定窗口，按需设置点击间隔和次数。', 'Follow the pointer, use a fixed position or bind a window. Choose the interval and click count.', '设置连点','configure-auto-clicking'],
  ['record', '键鼠录制', 'Record & replay', '录下一次键鼠操作，变速循环回放，也可以转为宏再逐步编辑。', 'Capture a sequence once, replay it at your own speed or turn it into an editable macro.', '录制与回放','record-and-replay'],
  ['macro', '可视化宏', 'Visual macros', '拖动节点编排条件和循环，用断点和单步执行检查每一个动作。', 'Drag steps into branches and loops. Set breakpoints and step through each action.', '编辑第一个宏','edit-your-first-macro'],
  ['vision', '找图找色', 'Image & color search', '按截图匹配按钮，或用颜色定位目标。界面变化时重新查找位置。', 'Locate a button by matching a screenshot or finding a color, even when a layout changes.', '找图动作配置','find-image-action'],
  ['ocr', '文字识别', 'Text recognition', '用 Windows OCR 在本机读取屏幕文字，根据识别结果决定下一步。', 'Read on-screen text locally with Windows OCR, then branch based on the result.', 'ocr-识别与锁定截屏','ocr-and-locked-screenshots'],
  ['clock', '定时任务', 'Scheduled tasks', '安排宏或录制在指定时间运行，支持每小时、每天、每周重复。', 'Schedule a macro or recording for a specific time, or repeat it hourly, daily or weekly.', '定时执行宏或回放','schedule-a-macro-or-playback']
]

const previews = [
  ['auto-clicker', '鼠标连点', 'Auto clicker', 820, 620],
  ['macro-editor', '宏编辑器', 'Macro editor', 1120, 740],
  ['recording-playback', '录制回放', 'Record & replay', 820, 620],
  ['schedules', '定时任务', 'Schedules', 960, 448]
]

export function renderHome({ lang, home, assets, repo }) {
  const en = lang === 'en'
  const t = (zh, english) => en ? english : zh
  const images = assets + 'images/' + (en ? 'en/' : '')
  const guide = home + 'guide/'
  const release = notes(en)
  const download = `<a data-download class="button primary" href="${repo}/releases/latest">${icon('download')}${t('免费下载','Download free')}</a>`
  const meta = `<div class="platform"><svg viewBox="0 0 16 16" aria-hidden="true"><path fill="currentColor" d="M0 2l6-1v6H0zm7-1 9-1v7H7zM0 8h6v6l-6-1zm7 0h9v8l-9-2z"/></svg>Windows x64<i></i>${t('开源免费','Open source')}<i></i>${t('解压即用','Portable ZIP')}</div>`
  const heading = (tag, title) => `<div class="section-title"><span>${tag}</span><h2>${title}</h2></div>`
  const steps = [
    [t('下载并解压','Download & extract'),t('完整解压 Windows x64 压缩包，运行 <code>Ming-AutoClicker.exe</code>。','Extract the entire Windows x64 ZIP and run <code>Ming-AutoClicker.exe</code>.')],
    [t('设置连点参数','Set up three clicks'),t('在「位置与参数」选择跟随鼠标，设置间隔 100 毫秒、点击 3 次。','In Position & timing, choose Follow pointer, set a 100 ms interval and enter 3 clicks.')],
    [t('按 F8 开始','Press F8 to start'),t('把鼠标移到空白文档，按 <kbd>F8</kbd> 启动。再按一次可提前停止。','Move the pointer over a blank document and press <kbd>F8</kbd>. Press again to stop early.')]
  ]
  const faq = [
    [t('智点精灵可以免费使用吗？','Is Ming AutoClicker free?'),t(`可以。智点精灵遵循 GPL-3.0-only 开源许可证，所有功能均可免费使用。你可以在 <a href="${repo}">GitHub</a> 查看源代码。`,`Yes. It is free and open source under GPL-3.0-only. The source code is available on <a href="${repo}">GitHub</a>.`)],
    [t('支持哪些系统？需要安装 .NET 吗？','Which systems are supported? Do I need .NET?'),t('正式支持 Windows 11 x64。最低目标为 Windows 10 2004（19041），兼容性以实际运行情况为准。发布包已包含 .NET，使用 OCR 需安装对应语言的 Windows OCR 组件。','Windows 11 x64 is officially supported. Windows 10 version 2004 (19041) is the minimum build target, with best-effort compatibility. The ZIP includes .NET. OCR requires the Windows OCR component for your language.')],
    [t('如何停止连点或修改快捷键？','How do I stop clicking or change the hotkey?'),t('默认按 F8 启动或停止当前操作。你可以在主窗口右下角的「设置」里更改全局快捷键，也可以用页面底部的停止按钮。','F8 starts or stops the current task by default. Change the global hotkey in Settings or use the stop button at the bottom of the window.')],
    [t('能在后台点击指定窗口吗？','Can I click a window in the background?'),t('绑定窗口后可启用后台点击。部分应用会忽略后台消息，请先在安全的位置测试。定时任务需要程序保持运行且电脑已解锁。','Bind the target window and enable background clicks. Some apps ignore these messages, so test on a safe target first. Scheduled tasks require the app to stay open and the PC to be unlocked.')],
    [t('升级时如何保留宏和录制？','How do I keep my macros and recordings when updating?'),t(`先备份程序旁完整的 <code>Data</code> 文件夹，再升级。旧版本可能无法读取新节点和脚本。详见<a href="${guide}#数据与兼容性">数据与兼容性</a>。`,`Back up the entire <code>Data</code> folder beside the executable before updating. Older versions may not read new nodes or scripts. See <a href="${guide}#data-and-compatibility">Data and compatibility</a>.`)]
  ]
  return `
<section class="hero">
  <div class="sky" aria-hidden="true">
    <div class="glow"></div><div class="clouds"></div>
    ${Array.from({length:12}, (_,i)=>`<i class="spark s${i}"></i>`).join('')}
  </div>
  <div class="wrap hero-content">
    <div class="intro">
      <a href="#releases" class="release-link"><i></i><span data-version>${t('正式版','Stable')}</span>${t('更新日志','Release notes')}${icon('next')}</a>
      <h1>${t('让重复操作，<br><em>自动完成。</em>', 'Make clicks<br><em>automatic.</em>')}</h1>
      <p>${t('智点精灵是开源的 Windows 桌面自动化工具。<br>支持鼠标连点、键鼠录制、可视化宏和定时任务。','Ming AutoClicker is a free, open-source Windows app for auto clicking, recording input, building macros and scheduling tasks.')}</p>
      <div class="actions">${download}<a class="button secondary" href="${guide}">${icon('book')}${t('使用教程','User guide')}</a></div>
      ${meta}
    </div>
    <div class="showcase">
      <img class="buddy" alt="" src="${assets}ming.svg" width="80" height="80">
      <a data-zoom class="screen" aria-label="${t('放大主界面','Enlarge app preview')}" href="${images}auto-clicker.png">
        <img class="app" fetchpriority="high" src="${images}auto-clicker.png" width="820" height="620" alt="${t('智点精灵 Ming AutoClicker 鼠标连点器主界面','Ming AutoClicker main window on Windows')}">
        <span aria-hidden="true" class="pointer">
          <svg viewBox="0 0 22 25" fill="none" shape-rendering="crispEdges">
            <path fill="#101c30" d="M0 0h3v2h2v2h2v2h2v2h2v2h2v2h2v2h2v2h-6v2h2v3h1v2h-3v2H8v-3H7v-2H6v-3H5v1H4v1H3v1H2v1H0z"/>
            <path fill="#86ffdc" d="M2 4h1v1h1v1h1v1h1v1h1v1h1v1h1v1h1v1h1v1h1v1H8v2h1v2h1v2h1v2H9v-2H8v-2H7v-2H6v-2H5v1H4v1H3v1H2z"/>
            <path fill="#fff" d="M2 4h1v1h1v1h1v1H4v6H2z"/>
          </svg>
        </span>
      </a>
    </div>
  </div>
  <div class="land" aria-hidden="true"></div>
</section>
<section id="features" class="wrap block">
  ${heading('FEATURES', t('强大功能，简单操作','One tool, six ways to automate'))}
  <div class="features">
    ${features.map(([key,zh,eng,body,desc,id,anchor]) => `<a href="${guide}#${t(id,anchor)}" class="feature lift">
      ${pixelIcon(key)}${icon('go')}<h3>${t(zh,eng)}</h3><p>${t(body,desc)}</p>
    </a>`).join('')}
  </div>
</section>
<section id="preview" class="tinted block">
  <div class="wrap">
    ${heading('PREVIEW', t('探索软件界面','A closer look'))}
    <div class="gallery">
      <div class="choices" aria-label="${t('切换截图','Choose a screenshot')}" role="group">
        ${previews.map(([key,zh,eng],i) => `<a href="#shot-${key}" aria-pressed="${i===0}" role="button">${t(zh,eng)}</a>`).join('')}
      </div>
      <div class="slides">
        ${previews.map(([key,zh,eng,width,height]) => `<a href="${images}${key}.png" data-zoom id="shot-${key}" aria-label="${t('放大'+zh,'Enlarge '+eng)}">
          <img loading="lazy" width="${width}" height="${height}" src="${images}${key}.png" alt="${t(zh,eng)}">${icon('zoom')}</a>`).join('')}
      </div>
    </div>
  </div>
</section>
<section class="wrap block">
  ${heading('QUICK START',t('三步快速上手','Your first three clicks'))}
  <div class="steps">${steps.map(([title,text],i)=>`<div class="lift"><span>0${i+1}</span><h3>${title}</h3><p>${text}</p></div>`).join('')}</div>
  <a class="text-link" href="${guide}">${t('阅读完整使用教程','Read the full guide')}${icon('arrow')}</a>
</section>
<section id="releases" class="tinted block">
  <div class="wrap notes">
    <div>${heading('CHANGELOG', t('更新日志','Release notes'))}
      <a class="text-link" href="${repo}/releases">${t('查看全部版本','All releases')}${icon('go')}</a>
    </div>
    <div class="release-body">
      <h3><a href="${repo}/releases/tag/${release.version}">${release.version} ${icon('go')}</a></h3>
      ${release.html}
    </div>
  </div>
</section>
<section id="faq" class="wrap block">
  ${heading('FAQ',t('常见问题','Frequently asked questions'))}
  <div class="questions">${faq.map(([q,a])=>`<details><summary>${q}${icon('plus')}</summary><p>${a}</p></details>`).join('')}</div>
</section>
<section class="ending">
  <div class="land" aria-hidden="true"></div>
  <h2>${t('准备好解放双手了吗？','Ready to automate?')}</h2>
  ${download}
  <p>Windows x64 · <span data-version>${t('最新正式版','Latest release')}</span> · <span data-size>ZIP</span></p>
</section>`
}
