import { Resvg } from '@resvg/resvg-js'
import { fileURLToPath } from 'node:url'

// Each character is one pixel. Keep the same silhouette in the header, sky and favicon.
const sprite = [
  '             ####  ',
  '      ###   #ggg#  ',
  '      #gg# #gg##   ',
  '       ##g#g##     ',
  '        ####       ',
  '     ###mmmm###    ',
  '   ##mwwwwmmmmg##  ',
  '  #mwwmmmmmmmmmmg# ',
  '  #mwmmmmmmmmmmmg# ',
  ' #mm############gg#',
  ' #m#dddddddddddd#g#',
  ' #m#dddwdddddwdd#g#',
  ' #m#dddwdddddwdd#g#',
  ' #m#dpdddddddpdd#g#',
  ' #gm############mg#',
  '  #gmmmmmmmmmmmmg# ',
  '  #gggmmmmmmmmggg# ',
  '   #mm########mm#  ',
  '   #mg#      #mg#  ',
  '    ##        ##   '
]

function pixels(rows, palette) {
  return rows.map((row, y) => [...row].map((c, x) => palette[c]
    ? `<path fill="${palette[c]}" d="M${x} ${y}h1v1h-1z"/>` : '').join('')).join('')
}

const buddy = pixels(sprite, { '#': '#0c2737', m: '#71f6ce', g: '#22b69e', w: '#f3ffed', d: '#172d42', p: '#ff91ad' })
export const logo = `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 20 20" shape-rendering="crispEdges">${buddy}</svg>`

// Render the scenery at a low, fixed resolution. CSS scales these pixels with the viewport.
export function landscape(dark) {
  const [far, ridge, hill, shore, pine, tree, shade, water, wave, light, flower] = dark
    ? ['#24365b','#29466c','#23546d','#206273','#114557','#0d3548','#081d31','#224564','#377693','#72c6c8','#bc96ff']
    : ['#b9dce8','#9acdd9','#76c3c8','#58b5b3','#429fa2','#29828a','#1f687c','#a2dce5','#cef3ef','#f2ffff','#cab5ff']
  let seed = 1609
  const random = max => (seed = (seed * 16807) % 2147483647) % max
  let shapes = ''
  const box = (x,y,w,h,fill) => {
    shapes += `<rect x="${x}" y="${y}" width="${w}" height="${h}" fill="${fill}"/>`
  }
  function mountain(points, color, detail = 0) {
    let y = points[0]
    const width = 480 / (points.length - 1)
    for (let x = 0; x < 480; x += 2) {
      const i = Math.floor(x / width)
      const target = points[i] + (points[i+1] - points[i]) * (x / width - i)
      y = Math.round(target + Math.sin(x / 3) + Math.sin(x / 7))
      const top = y - random(detail + 1)
      box(x,top,2,88-top,color)
    }
  }
  mountain([13,27,46,32,41,52,45,55,29,47,24,28,6], far)
  mountain([22,39,46,47,52,58,49,49,39,31,12], ridge)
  mountain([34,44,56,59,63,59,62,51,38,34,30], hill, 2)
  box(0,62,480,26,water)
  for(let i = 0; i < 92; i++) box(random(480),62+random(26),random(16)+2,1,random(4) ? wave : light)

  function fir(x, y, height, color) {
    box(x,y-height,1,height,color)
    for(let j=1; j<=4; j++) {
      const end = Math.round(height * (0.13 + 0.19*j))
      for (let d = 0; d < end*0.46; d++) {
        const w = Math.floor(d * 0.5)
        box(x-w,y-height+end-Math.ceil(end*0.46)+d,w*2+1,1,color)
      }
    }
  }
  for (const right of [false, true]) {
    const side = x => right ? 479-x : x
    for (let x=0; x<(right ? 156 : 182); x++) {
      const y = Math.floor(45+22*Math.sin(x/100) + Math.sin(x/12))
      box(side(x), y, 1, 69-y, shore)
      if (random(5) === 1) fir(side(x),y,3+random(Math.floor(11-x/18)),shore)
    }
    for (let x=0; x<240; x++) {
      const y = Math.round(57+27*Math.sin(x/141) + Math.sin(x/10)*1.5)
      box(side(x),y,1,88-y,pine)
      if (x < 125 && !random(6)) fir(side(x),y+1,3+random(20-Math.floor(x/7)),pine)
      if (x > 167) continue
      const top = Math.round(64+26*Math.sin(x/144)+Math.sin(x/11)*1.6)
      box(side(x),top,1,88-top,tree)
      if (x < 104 && !random(7)) fir(side(x),top+2,7+random(19-Math.floor(x/6)),tree)
    }
    for(const [x,h] of (right ? [[4,43],[18,62],[29,39],[46,48],[59,32],[72,23],[106,17]]
      : [[1,62],[12,44],[25,54],[42,31],[55,41],[67,21],[93,16]])) {
      fir(side(x),74+Math.floor(x/9),h,shade)
    }
    for(let x=0; x<240; x++) {
      const y = Math.min(87,Math.round(71+17*Math.sin(x/112) + Math.sin(x/5)*0.8) - random(x<125 ? 4 : 2))
      box(side(x),y,1,88-y,shade)
      if(x<120 && !random(6)) {
        box(side(x),y-2,1,4,shore)
        box(side(x)-1,y-3,2,2,random(2) ? flower : light)
      }
    }
  }
  const svg = `<svg xmlns="http://www.w3.org/2000/svg" width="480" height="88">${shapes}</svg>`
  return new Resvg(svg, { font: { loadSystemFonts: false } }).render().asPng()
}

export function social(en, scenery) {
  const font = fileURLToPath(new URL('../../Assets/Fonts/fusion-pixel-12px-proportional-zh_hans.ttf', import.meta.url))
  const svg = `<svg xmlns="http://www.w3.org/2000/svg" width="1200" height="630">
    <rect width="1200" height="630" fill="#0c192b"/>
    <image width="1200" height="220" y="410" image-rendering="pixelated" href="data:image/png;base64,${scenery.toString('base64')}"/>
    <g transform="translate(480 63) scale(12)" shape-rendering="crispEdges">${buddy}</g>
    <g font-family="Fusion Pixel 12px Prop zh_hans" text-anchor="middle" fill="#ffffff">
      <text x="600" y="405" font-size="84">${en ? 'Ming AutoClicker' : '智点精灵'}</text>
      <text x="600" y="476" fill="#7df3d1" font-size="36">${en ? 'Open-source automation for Windows' : '开源 Windows 鼠标连点与键鼠自动化工具'}</text>
    </g></svg>`
  return new Resvg(svg, { imageRendering: 1, font: { loadSystemFonts: false, fontFiles: [font] } }).render().asPng()
}
