# SGCL — Shining Glow Craft Launcher

一个简洁、免费、开源的 Minecraft 第三方启动器。基于 .NET 8 / WPF，仅支持 Windows。

[![最新版本](https://img.shields.io/github/v/release/zhaoxiaoyu250/SGCL?label=%E6%9C%80%E6%96%B0%E7%89%88%E6%9C%AC)](https://github.com/zhaoxiaoyu250/SGCL/releases/latest)
[![许可协议](https://img.shields.io/github/license/zhaoxiaoyu250/SGCL?label=%E8%AE%B8%E5%8F%AF)](LICENSE)
[![代码签名](https://img.shields.io/badge/代码签名-SignPath%20Foundation-blue)](#代码签名)

## 简介

SGCL（Shining Glow Craft Launcher）是由 **@曙光鸽鸽** 开发的 Minecraft 第三方启动器。界面与操作习惯参考了 PCL2（Plain Craft Launcher 2）的设计思路，但 **SGCL 并非 PCL2 的分支，也未使用其源码**。

软件完全免费、开源（MIT License），**不分发 Minecraft 游戏本体**或任何受版权保护的游戏资源。启动游戏需要你自备合法的微软账号，并遵守 [Minecraft EULA](https://www.minecraft.net/eula)。

## 功能特性

### 游戏启动与版本管理
- 下载并安装 Minecraft 版本到任意目录，自动扫描本地已有版本
- 启动前进行文件完整性校验，缺失文件自动补全
- 启动参数：最大内存、Java 路径、分辨率、全屏、额外 JVM 参数

### 下载源与镜像
- Mojang 官方源与 BMCLAPI 镜像可切换
- 官方源下载失败时自动回退到国内镜像

### Mod 加载器
- 支持安装 **Fabric、Quilt、Forge、NeoForge**

### 账号登录
- 微软账号 OAuth 登录，令牌仅保存在本地 `%APPDATA%\SGCL`

### 资源下载（Modrinth 集成）
- 搜索 **Mod、整合包、资源包、光影**
- 支持分页、排序（相关度 / 下载量 / 关注 / 最新 / 更新），按游戏版本与加载器过滤
- 查看项目的版本文件列表并下载

### Java 管理
- 自动定位 Java：依次查找配置路径 → 程序目录 → `JAVA_HOME` → `PATH` → 常见 JDK 安装目录
- 一键下载安装 Java 21（Adoptium Temurin 便携版，清华镜像优先、失败回退官方源）

### 系统与体验
- 内存检测：通过 Win32 API 获取物理内存，按 80% 建议最大可分配内存
- 主题切换：实时换肤，主题色保存到配置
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
- [CmlLib.Core](https://github.com/AlphaBs/CmlLib.Core) 4.1.0 — Minecraft 启动核心
- CmlLib.Core.Auth.Microsoft 3.4.0 — 微软账号认证
- System.Management 11.0.0 — 系统信息查询

## 运行环境

- **操作系统**：Windows 10 / 11（64 位）
- **运行库**：.NET 8 桌面运行时（安装器会自动检测，缺失时引导到微软官方下载页）
- **Java**：启动器可自动下载 / 定位；Minecraft 1.20.5+ 需 Java 21

## 下载与校验

- 官网下载页：https://sgcl.pages.dev/download
- GitHub Releases：https://github.com/zhaoxiaoyu250/SGCL/releases

每个安装包的 SHA-256 校验值公布在官网下载页与对应 GitHub Release 的说明中。下载后可在命令行执行：

```powershell
certutil -hashfile SGCL-Setup-1.0.2.exe SHA256
```

结果与公布值一致即说明文件完整、未被篡改。

## 代码签名

Free code signing provided by [SignPath.io](https://signpath.io), certificate by [SignPath Foundation](https://signpath.org).

签名的 Windows 安装包将发布二进制与本仓库的源码构建相关联，用户可据此验证安装包来源完整、未被篡改。详见 [代码签名策略](docs/CODE_SIGNING_POLICY.md)。

## 隐私

SGCL 在本地运行，**不收集或上传你的个人数据**：
- 配置与账号缓存保存在 `%APPDATA%\SGCL`，不会发送到任何服务器
- 微软登录通过 OAuth 与微软官方服务器完成，令牌仅本地保存
- Modrinth 等第三方 API 仅在你主动浏览 / 下载时发起请求
- 本程序不会将信息传输到其他网络系统，除非用户明确请求（如登录、下载资源、检查更新）

## 从源码构建

需要 [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) 与 [Inno Setup 6](https://jrsoftware.org/isinfo.php)。

```powershell
# 1. 发布主程序到 Installer/publish_fd
dotnet publish ShiningGlowCraftLauncher.csproj -c Release -r win-x64 --self-contained false -o Installer/publish_fd

# 2. 编译自定义卸载程序到 Installer/uninstaller_dist
dotnet publish Installer/Uninstaller/SgclUninstaller.csproj -c Release -r win-x64 --self-contained false -o Installer/uninstaller_dist

# 3. 用 Inno Setup 编译安装包（输出到 Installer 同级目录，可加 /D 覆盖输出位置）
& "C:\Program Files (x86)\Inno Setup 6\ISCC.exe" Installer/SGCL.iss
```

自动化构建见 [.github/workflows/build.yml](.github/workflows/build.yml)。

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
