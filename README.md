<div align="center">

[简体中文](README.md) · [English](README.en.md)

# 智点精灵 Ming AutoClicker

![License](https://img.shields.io/github/license/vigosss/AutoMouseClicker)
![Stars](https://img.shields.io/github/stars/vigosss/AutoMouseClicker)
![.NET](https://img.shields.io/badge/.NET-10.0-512BD4)

Windows 桌面自动化工具，支持鼠标连点、键鼠录制回放、可视化宏和定时任务。

**源码版本 v1.4.0** · [官方网站](https://vigosss.github.io/AutoMouseClicker/) · [下载最新正式版](https://github.com/vigosss/AutoMouseClicker/releases/latest) · [使用指南](docs/guide.zh-CN.md) · [更新日志](#更新日志)

</div>

## 快速上手

1. 在 Windows 11 上下载并完整解压 x64 发布包，运行 `Ming-AutoClicker.exe`。无需另装 .NET。
2. 第一次试用时，打开「鼠标连点 → 位置与参数」，选择「跟随鼠标」，将点击间隔设为 100 毫秒、点击次数设为 3。
3. 将鼠标移到空白文档里，按 `F8` 开始。再按一次可提前停止。可在「设置」中改键，实际热键以界面提示为准。

**升级前请备份整个 `Data` 目录。** 旧版宏升级时会备份到 `Data/Backups`，旧版本可能无法读取新节点和脚本。[数据与兼容性](docs/guide.zh-CN.md#数据与兼容性)

最低目标系统为 Windows 10 2004（内部版本 19041），正式支持 Windows 11。使用 OCR 时需安装对应语言的 Windows OCR 组件。

## 功能与界面

### 鼠标连点

选择左键、中键或右键，点击「位置与参数」设置固定坐标、跟随鼠标或绑定窗口。支持随机间隔、坐标偏移和按住时长。

![鼠标连点及参数摘要](docs/images/auto-clicker.png)

<details>
<summary>查看位置与参数</summary>

![点击间隔、次数、坐标及窗口绑定](docs/images/auto-click-options.png)

</details>

### 自动化宏

新建宏，或导入包含关联宏、录制和模板图片的 ZIP 宏包。选中宏即可运行，也可以给常用宏设置独立热键。

![宏列表与运行入口](docs/images/macro-list.png)

### 树形宏编辑器

从「更多」添加示例，拖动节点编排条件和循环。找图、找色和 OCR 的结果可保存为变量，供后续步骤判断。

![树形节点、条件分支与找图设置](docs/images/macro-editor.png)

按 `F9` 设置断点，在「控制台」勾选「断点调试」后运行，即可单步执行、查看日志和变量。**运行和单步执行都会发送真实输入。**

[第一个宏](docs/guide.zh-CN.md#编辑第一个宏) · [报表导出示例](docs/guide.zh-CN.md#在订单系统中导出报表) · [编辑脚本](docs/guide.zh-CN.md#查看和编辑脚本)

### 录制回放

未选中录制时，按 `F8` 开始录制，再按一次结束并保存。选中录制后，同一个热键控制回放。点击「录制转宏」可逐步编辑动作。

![录制列表、目标窗口及回放参数](docs/images/recording-playback.png)

### 定时任务

选择已保存的宏或录制，按小时、每天、每周或指定时间执行。程序需保持运行，电脑需解锁。错过的任务不会补跑。

![定时任务的下次运行时间与上次结果](docs/images/schedules.png)

<details>
<summary>查看任务编辑器和运行时间选择器</summary>

![设置任务目标、频率和回放参数](docs/images/schedule-editor.png)

![选择本地运行时间](docs/images/schedule-picker.png)

</details>

## 常用快捷键

| 按键 | 功能 |
| --- | --- |
| `F8`（默认） | 启动当前页的操作，或停止正在执行的任务 |
| `F9` | 为选中的宏节点设置或取消断点 |
| `Delete` | 删除节点树中选中的节点 |
| `Esc` | 取消截图、坐标拾取或关闭匹配结果 |

<details>
<summary>查看语言和全局热键设置</summary>

![简体中文、英文与全局快捷键设置](docs/images/settings.png)

</details>

## 更新日志

### v1.4.0

- 宏编辑器支持树形编排、条件分支、嵌套循环、变量和脚本。控制台集中显示断点、单步执行、日志和变量监视。
- 新增定时任务，可定时运行已保存的宏或回放录制。
- 新增 Windows OCR、锁定截屏和窗口绑定。录制可转换为独立的可编辑宏。
- 连点参数集中到「位置与参数」。录制回放的启停按钮会显示当前生效的快捷键。
- 支持恢复宏草稿和打包迁移关联资源。升级前请备份整个 Data 目录，旧版可能无法读取新宏。

## 项目资料

[历史版本](https://github.com/vigosss/AutoMouseClicker/releases) · [源码与构建](SOURCE_INFORMATION.md) · [测试说明](Tests/README.md) · [GPL-3.0-only](LICENSE) · [第三方声明](THIRD_PARTY_NOTICES.md)
