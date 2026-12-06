# 代码签名策略（Code Signing Policy）

Free code signing provided by [SignPath.io](https://signpath.io), certificate by [SignPath Foundation](https://signpath.org).

## 签名范围

SGCL 的 Windows 安装包（`SGCL-Setup-x.y.z.exe`）由 SignPath Foundation 签发的证书进行代码签名。签名在发布的二进制文件与本开源仓库的源码构建之间建立可验证的关联，用户可据此确认安装包来源完整、未被篡改。

## 团队角色

| 角色 | 成员 | 职责 |
|---|---|---|
| 作者 / 提交者（Authors） | 曙光鸽鸽（[@zhaoxiaoyu250](https://github.com/zhaoxiaoyu250)） | 拥有仓库源码的修改权限 |
| 审核者（Reviewers） | 曙光鸽鸽 | 审核外部 Pull Request |
| 批准者（Approvers） | 曙光鸽鸽 | 批准每次发布的签名请求 |

所有团队成员对 GitHub 与 SignPath 账号均启用多因素认证（MFA）。

## 构建与签名流程

1. 源码提交到本仓库 `main` 分支；
2. GitHub Actions 从源码执行可验证的自动化构建，生成安装包；
3. 每次发布的签名请求须经批准者手动批准；
4. SignPath.io 验证二进制由本仓库源码构建后完成签名；
5. 签名后的安装包发布到 [GitHub Releases](https://github.com/zhaoxiaoyu250/SGCL/releases) 与官网下载页，并公布 SHA-256 校验值。

## 隐私声明

本程序不会将任何信息传输到其他网络系统，**除非用户明确请求**——例如主动发起微软账号登录、浏览或下载 Modrinth 资源、检查更新。配置与账号缓存仅保存在本地 `%APPDATA%\SGCL`，不会上传到任何服务器。

## 违规举报

如发现使用 SignPath Foundation 证书签名的 SGCL 文件违反政策（例如包含恶意软件），请邮件至 <support@signpath.io> 并附上简明报告与违规证据。SignPath Foundation 将核实并采取相应措施。
