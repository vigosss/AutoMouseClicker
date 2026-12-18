(() => {
  const layout = document.querySelector('.guide-layout')
  if (!layout) return

  const toc = layout.querySelector('.guide-nav')
  const toggle = toc.querySelector('button')
  const topics = toc.querySelectorAll('a')
  const chapters = [...layout.querySelectorAll('.guide-chapter')]
  const rail = layout.querySelector('.guide-progress')
  const mobile = matchMedia('(max-width: 800px)')

  toggle.addEventListener('click', () => {
    toggle.setAttribute('aria-expanded', toggle.getAttribute('aria-expanded') !== 'true')
  })
  const closeMenu = () => toggle.setAttribute('aria-expanded', 'false')
  toc.addEventListener('click', e => {
    if (e.target.closest('a')) closeMenu()
  })
  document.addEventListener('click', e => {
    if (!toc.contains(e.target)) closeMenu()
  })
  toc.addEventListener('keydown', e => {
    if (e.key === 'Escape' && mobile.matches) {
      closeMenu()
      toggle.focus()
    }
  })
  mobile.addEventListener('change', closeMenu)

  rail.hidden = false
  let current
  const update = () => {
    const root = document.documentElement
    const top = parseFloat(getComputedStyle(chapters[0]).scrollMarginTop) +
      (parseFloat(getComputedStyle(root).scrollPaddingTop) || 0) + 4
    const atEnd = scrollY + innerHeight >= root.scrollHeight - 2
    const index = atEnd ? chapters.length - 1 : chapters.findLastIndex(el => el.getBoundingClientRect().top <= top)
    if (index === current) return
    if (current !== undefined) topics[Math.max(0, current)].removeAttribute('aria-current')
    current = index
    const i = Math.max(index, 0)
    const chapter = chapters[i]
    const link = topics[i]
    link.setAttribute('aria-current', 'location')
    if (!mobile.matches && (link.offsetTop < toc.scrollTop ||
        link.offsetTop + link.offsetHeight > toc.scrollTop + toc.clientHeight)) {
      toc.scrollTop = link.offsetTop - toc.clientHeight / 2
    }
    rail.querySelector('progress').value = i + 1
    rail.querySelector('span').textContent = `${i + 1} / ${chapters.length}`
    rail.querySelector('p').textContent = chapter.querySelector('h2').textContent
    rail.querySelector('nav').replaceWith(chapter.querySelector('.guide-pager').cloneNode(true))
    for (const switcher of document.querySelectorAll('a[data-language]')) {
      switcher.hash = index < 0 ? '' : chapter.dataset.alternate
    }
  }
  update()
  window.addEventListener('scroll', update, { passive: true })
  window.addEventListener('resize', update)
  window.addEventListener('pageshow', update)

  const en = document.documentElement.lang.startsWith('en')
  for (const button of layout.querySelectorAll('.guide-example button')) {
    const code = button.closest('.guide-example').querySelector('code')
    const label = button.textContent
    let timer
    button.hidden = false
    button.addEventListener('click', async () => {
      try {
        await navigator.clipboard.writeText(code.textContent)
        button.textContent = en ? 'Copied' : '已复制'
      } catch {
        const range = document.createRange()
        range.selectNodeContents(code)
        window.getSelection().removeAllRanges()
        window.getSelection().addRange(range)
        button.textContent = en ? 'Selected · Copy manually' : '已选中，请手动复制'
      }
      clearTimeout(timer)
      timer = setTimeout(() => { button.textContent = label }, 2200)
    })
  }
})()
