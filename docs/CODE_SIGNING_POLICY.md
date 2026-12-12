# 代码签名策略（Code Signing Policy）

> **当前状态：申请中。** 本仓库正在申请 [SignPath Foundation](https://signpath.org) 的开源项目免费代码签名。
> 在申请获批、CI 中真正接入签名步骤之前，发布的安装包**尚未签名**；此时请以官网公布的 SHA-256 校验文件完整性。
> 下文描述的是获批**之后**将要执行的流程，不代表当前已经生效。

## 签名范围

SignPath 申请获批后，SGCL 的 Windows 安装包（`SGCL-Setup-x.y.z.exe`）将由 SignPath Foundation 签发的证书进行代码签名。签名会在发布的二进制文件与本开源仓库的源码构建之间建立可验证的关联，用户可据此确认安装包来源完整、未被篡改。

## 团队角色

| 角色 | 成员 | 职责 |
|---|---|---|
| 作者 / 提交者（Authors） | 曙光鸽鸽（[@zhaoxiaoyu250](https://github.com/zhaoxiaoyu250)） | 拥有仓库源码的修改权限 |
| 审核者（Reviewers） | 曙光鸽鸽 | 审核外部 Pull Request |
| 批准者（Approvers） | 曙光鸽鸽 | 批准每次发布的签名请求 |

> 说明：当前为个人项目，上述三个角色暂由同一人担任；SignPath Foundation 若对职责分离有额外要求，将在正式接入前补齐独立成员。

所有团队成员对 GitHub 与 SignPath 账号均启用多因素认证（MFA）。

## 构建与签名流程（获批后生效）

1. 源码提交到本仓库 `main` 分支；
2. GitHub Actions 从源码执行可验证的自动化构建（`.github/workflows/build.yml`），生成安装包；
3. 打 `v*` 标签时，CI 生成 `version.json` / `versions.json` 并创建 Release；
4. 每次发布的签名请求须经批准者手动批准；
5. SignPath.io 验证二进制由本仓库源码构建后完成签名；
6. 签名后的安装包发布到 [GitHub Releases](https://github.com/zhaoxiaoyu250/SGCL/releases) 与官网下载页，并公布 SHA-256 校验值。

## 隐私声明

完整隐私政策见 <https://sgcl.pages.dev/privacy>。

本程序不会将信息传输到其他网络系统，除非由用户操作触发。会联网的功能及发送的数据见上述隐私政策与 [README 隐私章节](../README.md#隐私)，包括：微软账号登录、游戏/资源下载、Java 下载、检查更新，以及**默认开启、可在设置中关闭**的在线头像（向 minotar.net 发送玩家名）。配置与账号缓存仅保存在本地 `%APPDATA%\SGCL`，微软令牌以 Windows DPAPI（当前用户）加密存储。

## 违规举报

如发现使用 SignPath Foundation 证书签名的 SGCL 文件违反政策（例如包含恶意软件），请邮件至 <support@signpath.io> 并附上简明报告与违规证据。SignPath Foundation 将核实并采取相应措施。
