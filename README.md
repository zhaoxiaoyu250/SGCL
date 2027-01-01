# SGCL — Shining Glow Craft Launcher（星光璀璨启动器）

一个简洁、免费、开源的 Minecraft 第三方启动器。基于 .NET 8 / WPF，仅支持 Windows。

[![最新版本](https://img.shields.io/github/v/release/zhaoxiaoyu250/SGCL?label=%E6%9C%80%E6%96%B0%E7%89%88%E6%9C%AC)](https://github.com/zhaoxiaoyu250/SGCL/releases/latest)
[![许可协议](https://img.shields.io/github/license/zhaoxiaoyu250/SGCL?label=%E8%AE%B8%E5%8F%AF)](LICENSE)
[![代码签名](https://img.shields.io/badge/代码签名-计划接入%20SignPath-lightgrey)](#代码签名)

## 简介

SGCL（Shining Glow Craft Launcher，中文名**星光璀璨启动器**）是由 **@曙光鸽鸽** 开发的 Minecraft 第三方启动器。界面与操作习惯参考了 PCL2（Plain Craft Launcher 2）的设计思路，但 **SGCL 并非 PCL2 的分支，也未使用其源码**。

软件完全免费、开源（MIT License），**不分发 Minecraft 游戏本体**或任何受版权保护的游戏资源。启动游戏需要你自备合法的微软账号，并遵守 [Minecraft EULA](https://www.minecraft.net/eula)。

![SGCL 主界面](https://sgcl.pages.dev/assets/shots/launch.png)

| ![下载页](https://sgcl.pages.dev/assets/shots/download.png) | ![设置页](https://sgcl.pages.dev/assets/shots/settings.png) | ![更多页](https://sgcl.pages.dev/assets/shots/more.png) |
|---|---|---|

官网与下载：<https://sgcl.pages.dev> · 使用教程：<https://sgcl.pages.dev/guide>

## 功能特性

### 启动台仪表盘
- 主页右侧集中展示累计游玩时长、启动次数、已安装版本与最近游玩记录，点击最近游玩可切换当前版本
- 快捷入口直达下载游戏、浏览 Mod、导入整合包、版本动态、游戏目录与日志查看器
- 版本动态卡片读取 Mojang 公开版本清单，展示最新正式版与快照

### 游戏启动与版本管理
- 下载并安装 Minecraft 版本到任意目录，自动扫描本地已有版本
- 启动前进行文件完整性校验，缺失文件自动补全
- 版本设置：独立内存 / Java / 窗口尺寸 / 隔离、资源包、光影包、Mod 管理、存档与服务器列表
- 启动参数：最大内存、Java 路径、分辨率、全屏、额外 JVM 参数

### 下载源与 DoH 加速
- **默认开启 DoH 解析下载域名**（阿里 / 腾讯公共 DoH，结果缓存 5 分钟，失败自动回退系统 DNS），可在「设置 → 下载设置」关闭
- Mojang 官方源与 BMCLAPI 镜像可切换，支持一键测速
- 官方源下载失败时自动回退到国内镜像

### Mod 加载器与整合包
- 支持安装 **Fabric、Quilt、Forge、NeoForge**
- 支持导入 Modrinth `.mrpack` 与带 `manifest.json` 的整合包，自动创建独立版本并下载依赖文件

### 账号体系
- 侧边栏头像进入**账号管理页**：支持离线账号、微软正版账号（OAuth）、第三方（YMCL 等）登录账号的添加与切换
- 内置史蒂夫、艾莉克斯等多款默认头像，也可自定义本地图片头像
- 主页账户卡展示当前账号（头像 + 名字），可在主页快速切换账号（添加需进账号管理页）
- 微软账号令牌以 **Windows DPAPI（当前用户）加密**保存到 `%APPDATA%\SGCL`，同机其他用户无法解密

### 联机大厅
- 原版 / Fabric / Quilt 服务端**一键开服**（自动下载 server.jar、复制 mods、接受 EULA），Forge 提供辅助流程
- 内置服务器控制台：实时日志、命令输入、优雅停止
- ViaVersion 跨版本兼容、局域网地址提示、服务器直连（启动即进服）与收藏管理（与服务器列表共用数据）

### 崩溃分析
- 游戏异常退出时弹出**自绘崩溃分析窗口**（配色跟随软件主题，非系统默认弹窗）
- 读取日志 / 崩溃报告做本地诊断，给出可读原因与修复建议；「更多」页可手动发起分析

### 资源下载（Modrinth 集成）
- 搜索 **Mod、整合包、资源包、光影**
- 支持分页、排序（相关度 / 下载量 / 关注 / 最新 / 更新），按游戏版本与加载器过滤
- 查看项目的版本文件列表并下载

### Java 管理
- 自动定位 Java：依次查找配置路径 → 程序目录 → `JAVA_HOME` → `PATH` → 常见 JDK 安装目录
- 一键下载安装 Java 21（Adoptium Temurin 便携版，清华镜像优先、失败回退官方源）

### 系统与体验
- 内存检测：通过 Win32 API 获取物理内存，按 80% 建议最大可分配内存
- 主题与个性化：深 / 浅双主题实时切换；浅色下侧边栏自动变白、页面自动变浅灰；侧边栏颜色可自定义；页面背景图可换（内置 Minecraft 主题壁纸 + 自定义本地图片）；全部弹窗与对话框跟随软件配色
- 自动更新检查
- 配置与账号缓存持久化到 `%APPDATA%\SGCL`，支持旧版配置迁移
- 社交入口：优先唤起桌面客户端（抖音 / 快手 / B 站），未安装时回退到网页搜索

## 技术栈

| 项目 | 说明 |
|---|---|
| 运行时 | .NET 8（`net8.0-windows`） |
| UI 框架 | WPF |
| 安装器 | Inno Setup 6（含自定义卸载程序） |

核心依赖（均为 MIT License）：
- CmlLib.Core 4.1.0 — Minecraft 启动核心
- CmlLib.Core.Auth.Microsoft 3.4.0 — 微软账号认证
- System.Management 8.0.0 — 系统信息查询

## 运行环境

- **操作系统**：Windows 10 / 11（64 位）
- **运行库**：无需单独安装 .NET 运行时（安装包为自包含发布，已内置 .NET 8 运行时）
- **Java**：启动器可自动下载 / 定位；Minecraft 1.20.5+ 需 Java 21

## 下载与校验

- 官网下载页：https://sgcl.pages.dev/download
- GitHub Releases：https://github.com/zhaoxiaoyu250/SGCL/releases

每个安装包的 SHA-256 校验值公布在官网下载页与对应 GitHub Release 的说明中。下载后可在命令行执行：

```powershell
certutil -hashfile SGCL-Setup-1.0.4.exe SHA256
```

结果与公布值一致即说明文件完整、未被篡改。

## 代码签名

> 状态：**申请中**。当前发布的安装包尚未进行数字签名，下载后请用官网公布的 SHA-256 校验完整性。

计划在通过 [SignPath Foundation](https://signpath.org) 的开源项目签名申请后，由 SignPath.io（证书由 SignPath Foundation 签发）对二进制进行代码签名，使签名后的安装包能与本仓库源码构建相互对应。申请获批前，上述流程尚未生效。详见 [代码签名策略](docs/CODE_SIGNING_POLICY.md)。

## 隐私

完整隐私政策：<https://sgcl.pages.dev/privacy>

SGCL 在本地运行，不含统计 SDK、广告与遥测，**不向开发者服务器回传任何使用数据**。仅在你主动操作时会与以下服务通信：

| 服务 | 何时发起 | 发送的数据 |
|---|---|---|
| 微软 OAuth（login.live.com / login.microsoftonline.com） | 你主动登录微软账号时 | OAuth 授权信息 |
| Mojang / BMCLAPI | 下载游戏版本、校验文件时 | 版本名等下载元数据 |
| Modrinth（api.modrinth.com） | 你主动搜索 / 浏览 / 下载资源时 | 搜索关键词 |
| Adoptium / 清华镜像 | 你主动点击下载 Java 时 | 无 |
| minotar.net | **默认开启**的在线头像；可在「设置 → 体验」关闭 | 你的玩家名（用于渲染头像）。头像会缓存到本地，同一名字不再重复请求 |
| 阿里 / 腾讯公共 DoH（dns.alidns.com / doh.pub） | **默认开启**的 DoH 域名解析；可在「设置 → 下载设置」关闭 | 待解析的下载域名（如 api.modrinth.com）；解析失败自动回退系统 DNS |
| sgcl.pages.dev / GitHub | 你主动检查更新时 | 版本号 |

补充说明：
- 配置与账号缓存保存在 `%APPDATA%\SGCL`；微软令牌以 Windows DPAPI（当前用户）加密，不会明文落盘
- 草方块等界面图标均为本地内置资源，不会因此发起外部请求
- 关闭「使用在线头像」后，启动器不再向 minotar.net 发送任何信息，改用内置占位头像
- 除上述主动触发的请求外，本程序不会将信息传输到其他网络系统

## 从源码构建

需要 [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) 与 [Inno Setup 6](https://jrsoftware.org/isinfo.php)。

```powershell
# 1. 发布主程序到 Installer/publish_fd（自包含，内置 .NET 运行时）
dotnet publish ShiningGlowCraftLauncher.csproj -c Release -r win-x64 --self-contained true -o Installer/publish_fd

# 2. 编译自定义卸载程序到 Installer/uninstaller_dist（自包含，卸载不依赖运行库）
dotnet publish Installer/Uninstaller/SgclUninstaller.csproj -c Release -r win-x64 --self-contained true -o Installer/uninstaller_dist

# 3. 用 Inno Setup 编译安装包（输出到 Installer 同级目录，可加 /D 覆盖输出位置）
& "C:\Program Files (x86)\Inno Setup 6\ISCC.exe" Installer/SGCL.iss
```

自动化构建见 [.github/workflows/build.yml](.github/workflows/build.yml)。打 `v*` 标签时，CI 会构建安装包、生成 `version.json` / `versions.json` 并创建 Release。

## 许可

[MIT License](LICENSE) © 曙光鸽鸽

## 致谢

- [CmlLib](https://github.com/AlphaBs/CmlLib.Core)（AlphaBs）— Minecraft 启动与微软认证核心库
- [PCL2](https://github.com/Hex-Dragon/PCL2) — 界面与操作习惯的设计思路参考（SGCL 非其分支）
- [Adoptium Temurin](https://adoptium.net) — OpenJDK 发行版
- [Modrinth](https://modrinth.com) — 第三方资源平台

## 非隶属声明

SGCL 是独立的第三方工具，**与 Mojang Synergies AB、Microsoft Corporation 无任何隶属、赞助或背书关系**。Minecraft、Mojang 与相关标识均为其各自权利人的商标。

## 联系方式

- 作者：@曙光鸽鸽（抖音）
- 邮箱：re157665hgh@163.com（反馈 bug、安全软件误报或合作）
- 版权投诉（DMCA）：如认为本软件或相关内容侵犯你的权益，请通过上述邮箱联系并提供权属证明与涉嫌侵权的具体内容
