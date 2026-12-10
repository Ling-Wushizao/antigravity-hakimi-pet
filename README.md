<p align="center">
  <img src="docs/hero-banner.png" alt="Antigravity Hakimi Pet" width="100%" />
</p>

<h1 align="center">Antigravity Hakimi Pet 🐾（哈基米猫娘桌宠）</h1>

<p align="center">
  <img src="https://img.shields.io/badge/Platform-Windows%2010%2F11-5B8CFF?style=flat-square" alt="Windows" />
  <img src="https://img.shields.io/badge/Runtime-.NET%20Framework%204.x-9B72CB?style=flat-square" alt="Runtime" />
  <img src="https://img.shields.io/badge/Dependencies-Zero%20External-4FD1A5?style=flat-square" alt="Zero Dependencies" />
  <img src="https://img.shields.io/badge/Sprites-19%20Chibi%20Poses-FF8EC3?style=flat-square" alt="19 Sprites" />
</p>

<p align="center">
  零外部依赖的原生 C# WPF Windows 桌面宠物，与 <b>Google Antigravity</b> 进程及工作状态实时同步，内置 <b>19 张高清透明插画立绘</b>。
</p>

---

## 核心特性

### 1. Antigravity 深度同步 + 随机从边框后方偷摸探头
- **低开销增量同步**：通过 `FileSystemWatcher` 增量监听本地日志 + 进程监控 + 可选 `ConversationService` API，实时区分 **思考中 / 敲代码 / 跑命令 / 查资料 / 小报错皱眉 / 连续报错哈气 / 任务完成 / 空闲打盹**。
- **随机偷摸探头监工**：干活时按当前好感度概率随机从 Antigravity 窗口顶边或侧边后方探出猫耳与异瞳小脑袋；鼠标靠近（低好感时）还会心虚脸红缩回去；长按拎出后乖乖留在原地不弹回。
- **一键切回窗口**：任务完成时气泡显示当前任务标题，点击猫娘直接激活切回 Antigravity 窗口。

<p align="center">
  <img src="docs/border-peek-demo.png" alt="Border Peek Demo" width="100%" />
</p>

### 2. 19 张全彩立绘 + 真·侧面走路 + 自然眨眼
- 待机自然眨眼（`idle` ↔ `idle_blink`）、0.11 秒交叉淡入淡出、双帧真·左右侧面迈步循环（绝不镜像左玫红右金黄异瞳与右耳四角星发夹）、全彩矢量粒子与预烘焙软阴影。

<p align="center">
  <img src="docs/expressions-showcase.png" alt="18 Showcase Poses" width="100%" />
</p>

### 3. 4 档好感度升降系统（Lv.1 ～ Lv.4）
- **4 档称号**：`Lv.1 戒备小猫 (0-24)` → `Lv.2 熟悉搭档 (25-59)` → `Lv.3 贴心粘人精 (60-119)` → `Lv.4 灵魂共鸣猫娘 (120-200)`。
- **涨好感**：摸头顺毛、滚轮喂小鱼饼干、双击 360° 转圈跳、共同完成任务。
- **掉好感**：吃撑还硬塞、狂戳惹她哈气、偷袭尾巴/小脚（Lv.3 以上解锁害羞撒娇反加好感）、狂甩转晕。

### 4. 贴心桌面物理与交互
- **长按拖动 + 松手就近落脚**：轻点 / 双击 / 拖动互不冲突，松手后在当前位置下方小范围柔和落脚并记忆位置。
- **全屏游戏/视频自动避让**：检测到全屏应用时自动隐藏，切回桌面自动恢复。
- **逗猫追鼠标 & 联动启停**：支持迈小碎步追鼠标、早午晚问候、久坐伸懒腰提醒，以及随 Antigravity 同步启停（无开机自启）。

---

## 快速使用

### 方式一：直接下载运行（推荐）
1. 前往本仓库右侧 [**Releases**](https://github.com/Ling-Wushizao/antigravity-hakimi-pet/releases) 页面下载单文件 `HakimiPet.exe`。
2. 双击即可运行（Windows 10 / 11 系统自带 `.NET Framework 4.x`，无需安装任何额外运行库）。
3. 右键猫娘或系统托盘图标可打开完整分类菜单：**和猫猫玩** / **Antigravity 联动** / **外观与偏好**。

### 方式二：从源码一键编译
无需安装 Visual Studio 或 .NET SDK，直接使用 Windows 自带 `csc.exe` 编译：

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

编译后会自动将 `assets/*.png` 与 `hakimi.ico` 全部内嵌打包为单文件 `HakimiPet.exe`。
