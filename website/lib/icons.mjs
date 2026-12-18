const lines = {
  download: 'M12 3v12m-5-5 5 5 5-5M4 15v5h16v-5',
  book: 'M12 6c-3-2-6-2-10-2v15c4 0 7 0 10 2 3-2 6-2 10-2V4c-4 0-7 0-10 2Zm0 0v15',
  arrow: 'M4 12h16m-6-6 6 6-6 6',
  go: 'M5 19 19 5M6 5h13v13',
  next: 'm9 6 6 6-6 6',
  prev: 'm15 6-6 6 6 6',
  down: 'm6 9 6 6 6-6',
  close: 'M5 5l14 14M19 5 5 19',
  menu: 'M3 6h18M3 12h18M3 18h18',
  light: 'M12 2v2m0 16v2M2 12h2m16 0h2M5 5l1.5 1.5m11 11L19 19M5 19l1.5-1.5m11-11L19 5M17 12a5 5 0 1 1-10 0 5 5 0 0 1 10 0Z',
  dark: 'M20.8 14A9 9 0 0 1 10 3.2 9.1 9.1 0 1 0 20.8 14Z',
  system: 'M2 4h20v13H2zM12 17v4m-4 0h8',
  globe: 'M22 12a10 10 0 1 1-20 0 10 10 0 1 1 20 0ZM2 12h20M12 2q8 10 0 20-8-10 0-20Z',
  zoom: 'M17 10a7 7 0 1 1-14 0 7 7 0 1 1 14 0Zm-2 5 6 6M7 10h6m-3-3v6',
  check: 'm4 12 5 5L20 6',
  plus: 'M4 12h16M12 4v16',
  github: 'M9 21.5V18c0-1.1.3-1.6.8-2-4-.5-6.3-2.4-6.3-6a5.7 5.7 0 0 1 1.6-4c-.2-.9-.3-2.4.3-3.5C6.8 2.5 8 3 9 4a12 12 0 0 1 6 0c1.2-1 2.4-1.5 3.7-1.5.5 1.1.5 2.6.2 3.5a5.7 5.7 0 0 1 1.6 4c0 3.6-2.3 5.5-6.3 6 .5.4.8.9.8 2v3.5M9 19c-4.4 1.5-4.3-2.1-7-2.5'
}

export function icon(name) {
  return `<svg class="icon" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-linecap="round" stroke-linejoin="round" stroke-width="1.9" aria-hidden="true"><path d="${lines[name]}"/></svg>`
}

// Square corners and two-tone fills echo the application's pixel buttons.
const drawings = {
  click: ['M5 3h2v2h2v2h2v2h2v2h2v2h2v2h-5v2h2v4h-3v-2H9v-3H7v2H5Z','M12 3V1m4 5 3-3m0 7h3M1 9h2'],
  record: ['M5 4h14v2h2v12h-2v2H5v-2H3V6h2Z','M10 9h4v1h1v4h-1v1h-4v-1H9v-4h1Z'],
  macro: ['M3 3h7v6H3ZM14 15h7v6h-7ZM14 4h7v5h-7Z','M6 10v8h7M6 12h6V7h1'],
  vision: ['M3 6h18v13H3ZM3 17l6-6 5 5 3-3 4 4','M14 10h2m-9-7H2v5m15-5h5v5M7 22H2v-5m15 5h5v-5'],
  ocr: ['M5 4h14v16H5Z','M9 8h6v2M9 8v2m3-2v8m-2 0h4M2 12h3m14 0h3'],
  clock: ['M7 3h10v2h2v2h2v10h-2v2h-2v2H7v-2H5v-2H3V7h2V5h2Z','M12 7v6h4'],
}

export function pixelIcon(name) {
  const [body, detail] = drawings[name]
  return `<svg class="pixel-icon" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="square" aria-hidden="true">
    <path fill="var(--paint)" d="${body}"/><path d="${detail}"/></svg>`
}
