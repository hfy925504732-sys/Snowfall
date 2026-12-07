# ❄ Snowfall — Windows 轻量级桌面雪景与冬日微生态应用

<p align="center">
  <strong>双击即下雪 · 奶油厚雪贴合窗口与 Dock 栏 · 萌宠爬梯子/撑伞/乘气球 · 推雪车与圣诞雪橇彩蛋</strong>
</p>

<p align="center">
  <a href="https://hfy925504732-sys.github.io/Snowfall/"><strong>🌐 在线官网与使用教程</strong></a> ·
  <a href="https://pan.quark.cn/s/72c934662916"><strong>☁ 夸克网盘高速下载</strong></a> ·
  <a href="https://github.com/hfy925504732-sys/Snowfall/releases/download/v1.0.0/Snowfall_Setup.exe"><strong>⬇ GitHub 安装包直链</strong></a>
</p>

## 📸 实机效果展示

<p align="center">
  <img src="docs/images/preview.png" alt="Snowfall 实机效果展示" width="90%" />
</p>

## 📥 下载安装（内置 .NET 8，Win10 / Win11 开箱即用）

> **更换网盘链接位置**：修改下方链接，并同步修改 `docs/index.html` 顶部的 `DOWNLOAD_CONFIG` 即可。

- **夸克网盘（国内高速）**：[点击前往夸克网盘下载 Snowfall_Setup.exe](https://pan.quark.cn/s/72c934662916)
- **GitHub Releases 直链**：[直接下载 Snowfall_Setup.exe (v1.0.0)](https://github.com/hfy925504732-sys/Snowfall/releases/download/v1.0.0/Snowfall_Setup.exe)

---

## ✨ 核心功能亮点

1. **真实六瓣冰晶雪花 & 奶油厚雪**
   - 100% SkiaSharp 程序化渲染，4 种晶莹六瓣雪花缓慢自转飘落，搭配远景柔光微粒与微风摆动。
   - 屏幕底部、标准 Windows 窗口及澄台（ClearDock）Dock 栏/搜索胶囊顶部自然堆积起伏蓬松的奶油厚雪，拖动或关闭窗口时触发真实雪崩散落。
2. **4 位冬日萌宠 & 丰富道具互动**
   - **冰原小企鹅、圣诞小白熊、鲁道夫小驯鹿、圣诞小精灵** 在各个窗口与 Dock 平台间悠闲生活。
   - 支持**鼠标直接拎起拖动**、高空松手**自动撑开降落伞飘落**、**抓彩色气球飘上高处窗口**、**架木梯爬上 Dock 栏**、**踩滑雪板/坐小雪橇滑行**、**捧冒热气的热可可取暖**、**滚雪球打雪仗**、**摸头杀冒爱心**以及伙伴相遇互相打招呼。
3. **自动推雪车 & 节日彩蛋**
   - 积雪过厚时自动派出迷你推雪车（可直接开上 Dock 栏铲雪并沿边缘滑落）。
   - 天空定时或手动召唤**圣诞老人驯鹿雪橇**，沿途往下撒随机倾角落地的彩色礼物盒，点爆或超时自动炸出彩纸烟花、升空小星星、粉红爱心或滚动大雪球。
   - 左下角**5 层 3D 螺旋流光圣诞树**，点击加速转圈、抖落雪花、切换灯效主题。
4. **无干扰极简体验**
   - 全局鼠标穿透、不抢焦点、无全局鼠标钩子（防杀毒误报）。
   - 自动检测全屏游戏 / 全屏视频并休眠（CPU/GPU 占用归零），兼容 Wallpaper Engine 与澄台 ClearDock。

---

## 🖱️ 桌面互动手势速查

| 操作 | 效果 |
| :--- | :--- |
| **鼠标快速划过积雪** | 扫雪交互，扬起飞雪粒子 |
| **按住鼠标左键拖动小角色** | 拎起小企鹅/白熊/驯鹿/精灵，松手抛落高空自动撑降落伞 |
| **鼠标停在小角色头顶** | 触发“摸头杀”，小角色眯眼享受并冒出粉红爱心 |
| **`Ctrl + 鼠标左键` 点击积雪** | 在底部、Dock 栏或任意窗口顶边亲手堆一个雪人 |
| **`Alt + 鼠标左键` 点击/甩动** | 亲手揉出一颗可滚动的大雪球（滚过积雪变大、可滚落窗口边） |
| **左键点击圣诞树 / 雪人 / 礼物盒** | 圣诞树加速转圈换灯色 / 雪人炸成 3 颗雪球 / 提前拆开礼物盒 |
| **`Ctrl + Alt + S`** 或点击 Dock 图标 | 随时呼出 / 隐藏极简毛玻璃控制面板 |

---

## 🛠️ 安装教程

1. 下载 `Snowfall_Setup.exe`（已内置完整 `.NET 8` 运行时，无需额外安装运行库）。
2. 双击运行安装程序；若 Windows 弹出 **SmartScreen 保护提示**，点击 **「更多信息」→「仍要运行」** 即可。
3. 一路点击下一步，安装完成后勾选 **「立即启动 Snowfall」** 即可开始下雪。

---

## 🌐 部署宣传页到 GitHub Pages

1. 将本仓库推送到你的 GitHub。
2. 打开仓库的 **Settings → Pages**。
3. 在 **Build and deployment → Source** 选择 **Deploy from a branch**，分支选 `main`，目录选 **`/docs`**，点击 **Save**。
4. 等待 1 分钟即可通过 `https://<你的用户名>.github.io/<仓库名>/` 访问 Snowfall 官网！

## 🤖 使用其他 AI 编程工具一键部署

如果你习惯使用 **Antigravity / Cursor / Claude Code / Windsurf / Trae / GitHub Copilot** 等 AI 编程工具，只需打开一个空目录，把下面这段提示词直接发给 AI 即可自动克隆、编译、启动或打包：

```text
请帮我从 GitHub 仓库 https://github.com/hfy925504732-sys/Snowfall 一键部署并运行 Snowfall（Windows 桌面雪景应用）：
1. 克隆该仓库到当前工作目录（若未装 git 则直接下载源码 zip 解压）；
2. 检查本机 .NET 8 SDK 环境并编译 SnowDesktop/SnowDesktop.csproj (Release)；
3. 直接帮我启动运行；如需独立打包，执行自包含单文件 publish。
```

## 🔧 本地源码构建与重新打包

```powershell
# 编译并发布内置 .NET 8 的单文件 Snowfall.exe
dotnet publish SnowDesktop\SnowDesktop.csproj -c Release -r win-x64 --self-contained true -p:EnableCompressionInSingleFile=true -o publish\win-x64

# 使用 NSIS 生成安装包 Snowfall_Setup.exe
makensis /INPUTCHARSET UTF8 Installer\Snowfall.nsi
```
