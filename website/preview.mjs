import { readFile, realpath, stat } from 'node:fs/promises';
import { createServer } from 'node:http';
import { extname, join, sep } from 'node:path';

const root = await realpath(new URL('./dist', import.meta.url));
const base = '/AutoMouseClicker/';
const port = Number(process.env.PORT || 4173);
const mime = {
  '.html': 'text/html; charset=utf-8', '.css': 'text/css; charset=utf-8',
  '.js': 'text/javascript; charset=utf-8', '.xml': 'application/xml',
  '.png': 'image/png', '.svg': 'image/svg+xml', '.ico': 'image/x-icon',
  '.txt': 'text/plain; charset=utf-8', '.woff2': 'font/woff2'
};

// Check the resolved file, including symlinks and directory indexes.
async function localFile(name) {
  const file = await realpath(join(root, name));
  if (file !== root && !file.startsWith(root + sep)) throw new Error('Outside dist');
  return file;
}

createServer(async (req, res) => {
  const missing = () => res.writeHead(404).end('Not found');
  if (!['GET', 'HEAD'].includes(req.method)) return res.writeHead(405, { Allow: 'GET, HEAD' }).end();
  try {
    const { pathname, search } = new URL(req.url, 'http://127.0.0.1');
    const redirect = path => res.writeHead(302, { Location: path + search }).end();
    if (pathname === '/' || pathname === base.slice(0, -1)) return redirect(base);
    if (!pathname.startsWith(base)) return missing();
    const name = decodeURIComponent(pathname.slice(base.length));
    if (/[\\:\0]/.test(name) || name.split('/').includes('..')) return missing();
    let file = await localFile(name);
    if ((await stat(file)).isDirectory()) {
      if (!pathname.endsWith('/')) return redirect(pathname + '/');
      file = await localFile(join(name, 'index.html'));
    }
    const body = await readFile(file);
    res.writeHead(200, {
      'Content-Type': mime[extname(file)] || 'application/octet-stream',
      'Cache-Control': 'no-store'
    }).end(body);
  } catch {
    missing();
  }
}).listen(port, '127.0.0.1', () => console.log(`http://127.0.0.1:${port}${base}`));
