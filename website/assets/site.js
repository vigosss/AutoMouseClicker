const root = document.documentElement
const theme = document.querySelector('.theme')
const burger = document.querySelector('.hamburger')
const nav = document.querySelector('#navigation')

function selectTheme(mode) {
  root.dataset.theme = mode
  for (const button of theme.querySelectorAll('[data-mode]')) {
    button.setAttribute('aria-pressed', button.dataset.mode === mode)
  }
}
selectTheme(root.dataset.theme || 'system')
theme.addEventListener('click', event => {
  const choice = event.target.closest('button')
  if (!choice) return
  selectTheme(choice.dataset.mode)
  try { localStorage.setItem('ming-theme', choice.dataset.mode) } catch {}
  theme.open = false
  theme.querySelector('summary').focus()
})

function setMenu(open) {
  burger.setAttribute('aria-expanded', open)
  nav.classList.toggle('open', open)
}
document.addEventListener('click', event => {
  if (!theme.contains(event.target)) theme.open = false
  setMenu(burger.contains(event.target) && !nav.classList.contains('open'))
})
document.addEventListener('keydown', event => {
  if (event.key !== 'Escape') return
  if (nav.classList.contains('open')) burger.focus()
  if (theme.open) theme.querySelector('summary').focus()
  theme.open = false
  setMenu(false)
})

const viewer = document.querySelector('.viewer')
if (viewer.showModal) {
  for (const link of document.querySelectorAll('a[data-zoom]')) {
    link.addEventListener('click', event => {
      if (event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return
      event.preventDefault()
      const image = new Image()
      image.src = link.href
      image.alt = link.querySelector('img').alt
      image.addEventListener('click', () => image.classList.toggle('full'))
      viewer.querySelector('div').replaceChildren(image)
      viewer.showModal()
    })
  }
  viewer.addEventListener('click', event => {
    if (event.target === viewer || event.target.closest('button')) viewer.close()
  })
}

const choices = [...document.querySelectorAll('.choices a')]
function showShot(choice) {
  for (const item of choices) {
    item.setAttribute('aria-pressed', choice === item)
    document.querySelector(item.hash).hidden = choice !== item
  }
}
if (choices.length) {
  showShot(choices.find(item => item.hash === location.hash) || choices[0])
  choices.forEach((choice,i) => {
    choice.addEventListener('click', event => {
      event.preventDefault()
      showShot(choice)
    })
    choice.addEventListener('keydown', event => {
      if (!['ArrowLeft','ArrowRight',' '].includes(event.key)) return
      event.preventDefault()
      const direction = event.key === ' ' ? 0 : event.key === 'ArrowRight' ? 1 : -1
      const next = choices.at((i + direction) % choices.length)
      showShot(next)
      next.focus()
    })
  })
}

const hero = document.querySelector('.hero')
if (hero && matchMedia('(prefers-reduced-motion:no-preference)').matches) {
  if ('IntersectionObserver' in window) {
    const observer = new IntersectionObserver(entries => {
      for (const entry of entries) {
        if (!entry.isIntersecting) continue
        if (entry.boundingClientRect.top > innerHeight * .72) entry.target.classList.add('arrived')
        observer.unobserve(entry.target)
      }
    })
    document.querySelectorAll('.lift').forEach(el => observer.observe(el))
  }
  if (matchMedia('(pointer:fine)').matches) {
    const glow = hero.querySelector('.glow')
    hero.addEventListener('pointermove', event => {
      glow.style.setProperty('--x', event.clientX + 'px')
      glow.style.setProperty('--y', (event.clientY - hero.getBoundingClientRect().top) + 'px')
    })
  }
}
