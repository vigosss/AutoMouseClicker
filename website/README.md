# 智点精灵官网

在 `website/` 下用 Node.js 24 和 npm 构建。生成的 HTML、CSS、图片和浏览器脚本都在 `dist/`，桌面端无需安装 Node.js。

```powershell
npm ci
npm run build
npm test
npm run preview
```

打开 [中文首页](http://127.0.0.1:4173/AutoMouseClicker/) 或 [English](http://127.0.0.1:4173/AutoMouseClicker/en/)。预览服务只监听本机，修改源码后重新运行 `npm run build` 并刷新页面。可用环境变量 `PORT` 指定其他端口。

## 内容维护

- 首页和共用导航分别在 `lib/home.mjs` 和 `build.mjs` 中。浏览器直接加载 `assets/` 下的 CSS 和 JavaScript。
- `lib/guide.mjs` 从 `docs/guide.zh-CN.md` 和 `docs/guide.en.md` 生成两份教程。新增章节时同步更新两份目录表和标题顺序，语言切换按章节顺序配对。图片复用 `docs/images/` 下的中英文截图。
- 首页更新日志取自对应 README 中第一个 `### vX.Y.Z` 段落。下载按钮独立查询 GitHub 的最新正式版，匹配同一版本的 `Ming-AutoClicker-vX.Y.Z.zip`。查询失败时链接到正式版页面。
- 分享图在构建时使用仓库已有的 Fusion Pixel 字体渲染，网页无需下载字体。字体来源及许可见[第三方声明](../THIRD_PARTY_NOTICES.md)。

## 上线

仓库的 **Settings → Pages → Build and deployment → Source** 选择 **GitHub Actions**。`Website` 工作流在面向 `main` 的 PR 上构建并测试，推送到 `main` 或在 `main` 手动运行时部署。仅上传 `website/dist`，不改变 Windows 发布流程。

生产地址为 [vigosss.github.io/AutoMouseClicker/](https://vigosss.github.io/AutoMouseClicker/)。首次部署后检查首页、教程、语言切换和 [sitemap.xml](https://vigosss.github.io/AutoMouseClicker/sitemap.xml)。
