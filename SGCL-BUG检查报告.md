
> 检查对象：ShiningGlowCraftLauncher（SGCL，.NET 8 WPF）
> 检查日期：2026-12-26
> 检查方式：全量通读 Services/、Dialogs/、MainWindow.* 、App.xaml.cs、Controls/、模型层，并核对 csproj / app.manifest / build.yml；工程可编译（0 错 0 警）。
> 结论：共发现 **42 项**（严重 1 / 高 8 / 中 26 / 低 7）。检查数量 > 本轮修复的 30 项。

## 图例
- 严重：功能主线断裂或必崩
- 高：常用路径下崩溃 / 数据错误 / 状态被污染
- 中：特定条件下功能错误或误导
- 低：边角场景、体验或轻微泄漏

---

## 一、严重（1）

### S1｜选了带加载器的版本，启动的却是「裸原版」，Mod 完全不加载
- `Services/LaunchService.cs:170` 定义了 `DisplayToRealVersion`（显示名 → 真实加载器目录名映射），并在 `:200/:219/:228` 反复写入；但全仓库**没有任何一处读取**它（`MainWindow.xaml.cs:1750` 填充版本下拉框用的是 `GetSelectableVersions()` 的显示名）。
- 触发：装了 `fabric-loader-x-1.20.1` 后，下拉框显示为 `1.20.1`（`MainWindow.xaml.cs:1747`）。启动时把 `"1.20.1"` 传给 `LaunchAsync`，CmlLib 解析到的是**纯原版** `versions/1.20.1/1.20.1.json`（原版目录因 `inheritsFrom` 被 `:206` 从下拉框隐藏，但磁盘上仍在），于是启动的是不带 Fabric 的原版。
- 后果：用户装了 Fabric/Forge 并放了 Mod，却「莫名不生效」——这是启动器最核心的功能断裂。
- 建议：启动前用 `DisplayToRealVersion[显示名]` 还原真实版本 id 再交给 `LaunchAsync`；映射缺失时回退显示名。

---

## 二、高（8）

### H1｜「从文件安装」的落盘目录与 Mod 列表/打开目录不是同一个
- `MainWindow.xaml.cs:4299` 非隔离分支硬编码 `gamePath\mods`，而列表、刷新、「打开文件夹」都走 `ResolveManagingModsDir()`（`:4091`，非隔离时优先返回用户自定义的 `_config.ModsPath`）。
- 触发：在设置里填了自定义 Mods 目录 → 点「从文件安装」→ jar 落到 `gamePath\mods`，列表却读 `ModsPath` → 刚装的 Mod「永远不出现」，像安装失败。
- 建议：`:4299` 直接改用 `ResolveManagingModsDir()`，不要在调用点重复拼路径。

### H2｜重复启动后，旧游戏进程退出会清空新进程的 `_gameProcess`
- `MainWindow.xaml.cs:1498-1522`：第二次启动把 `_gameProcess` 覆盖为新进程，而第一次进程注册的 `Exited` 闭包末尾**无条件**执行 `_gameProcess = null`。`BtnLaunch` 在 `finally`（`:1547`）于 `Task.Delay(1500)` 后即恢复可点，游戏运行中可再次启动。
- 后果：第一个游戏退出时把仍在运行的第二个游戏句柄清掉 → 关闭主窗时不再提示/`Kill`（`:790`）、「游戏运行中」删除保护失效（`:3988`）、`_gameMonitor` 停止统计。
- 建议：改为 `if (ReferenceEquals(_gameProcess, process)) _gameProcess = null;`，且游戏运行期间禁用启动按钮。

### H3｜皮肤库页未纳入统一页面清单，造成页面叠加、导航「假死」
- `MainWindow.xaml.cs:406` 的 `AllPages` 不含 `Page_Skins` / `Page_SkinLibrary`，而 `ShowPage` 的「折叠其余页」循环只遍历 `AllPages`；`BtnBackToSkins_Click`（`MainWindow.Skins.cs:546`）/`OpenSkinLibrary`（`:517`）又直接改 `Visibility` 而不走 `ShowPage`，`_currentPage` 不同步。
- 触发：从皮肤库直接点侧栏「主页/下载」→ 目标页被设 Visible 但皮肤库（XAML 层级在 `Page_Launch` 之后）仍覆盖在上层 → 界面卡在皮肤库；且因 `_currentPage` 判断早退（`:434`），再次进皮肤页可能无反应。
- 建议：把两个皮肤页并入 `AllPages`，或让皮肤库进出统一走 `ShowPage`。

### H4｜服务器窗口定时器永久泄漏
- `Dialogs/ServersWindow.xaml.cs:54`：`Loaded += async (_,_) => { Load(); await RefreshAllAsync(); _timer.Start(); };`，`Closed` 里 `_timer.Stop()`。
- 触发：打开后立刻关闭（离线主机每台 3.5s 超时，窗口常先被关掉）→ `Closed` 已 `Stop()`，随后 `Loaded` 续体继续跑到 `Start()` → 定时器每 30 秒永久触发并持有已关闭窗口，每开合一次多泄漏一个，持续对外发起 TCP 连接。
- 建议：`Closed` 置 `_closed` 标志并在 `Start()` 前判断，或把 `Start()` 移到 `await` 之前。

### H5｜皮肤库在 UI 线程同步下载 10 张远程头像，无异常处理
- `MainWindow.Skins.cs:641`：`BuildSkinLibrary` 循环里 `Source = new BitmapImage(new Uri($"https://minotar.net/helm/{playerName}/100.png"))`，无超时、无 try/catch、无 `BeginInit/CacheOption`。
- 触发：网络慢则整窗冻结；离线/404 时异常从渲染期抛出，最终被 `App.xaml.cs:35` 兜底弹「启动器错误」；每次进入都无缓存重复下载。
- 建议：仿 `LoadIconAsync`（`MainWindow.xaml.cs:1102`）用下载流 + `Freeze()` 异步加载并缓存，失败给占位图。

### H6｜取消下载后「取消」按钮永久禁用
- `Dialogs/DownloadVersionDialog.xaml.cs:393` 点停止下载时 `BtnCancel.IsEnabled = false;`，而取消完成后的 `finally`（`:304-319`）只恢复 `BtnStart`/`BtnCancel.Content`，全文再无 `BtnCancel.IsEnabled = true`（`EnsureJavaAsync` 的 `finally` `:381-386` 同理）。
- 后果：取消成功后按钮显示「取消」却永远点不动，只剩右上角关闭可用。
- 建议：`finally` 统一 `BtnCancel.IsEnabled = true;`。

### H7｜`DialogResult` 赋值即关窗，与 `Closing` 二次确认矛盾
- `Dialogs/DownloadVersionDialog.xaml.cs:411-412`：下载中点关闭 → 弹「确定取消并关闭吗？」→ `_cts?.Cancel(); DialogResult = _completed;`。WPF 给 `DialogResult` 赋值本身触发关窗 → 立即进入 `OnClosing`（`:415`），此时 `finally` 未跑、`_running` 仍为 `true` → **再弹一次**确认框；若此处点「否」→ `e.Cancel=true`，出现「已取消却关不掉、DialogResult 又已写入」的矛盾态。`:398-399` 同一路径。
- 建议：用 `_closingConfirmed` 标志跳过二次询问，且不要既赋 `DialogResult` 又显式 `Close()`。

### H8｜Mod 检查更新把「项目最新版」当成「有更新」，重复下载并覆盖
- `Services/ModrinthService.cs:181`：`/version_files/update` 返回的是该项目符合条件的**最新版**，本地已是最新时同样返回；代码把每条返回都记为可更新，`MainWindow.xaml.cs:1696-1706` 随即备份 + 重下 + 覆盖同内容文件。
- 后果：每次检查都把全部来自 Modrinth 的 Mod 列为「待更新」，浪费流量并覆盖用户文件。
- 建议：比对返回版本 `files[].hashes.sha1` 与本地 hash，相等则跳过。

---

## 三、中（26）

### M1｜`ToDictionary` 遇重复 SHA1 抛异常，整个「检查更新」失败
- `Services/ModrinthService.cs:176` `map.ToDictionary(m => m.Sha1..., ...)`。mods 目录存在两份内容相同的 jar（浏览器重复下载/改名重导入极常见）→ SHA1 相同 → 抛「An item with the same key」，功能整体报错。
- 建议：`GroupBy(...).ToDictionary(g=>g.Key, g=>g.First().FilePath)`。

### M2｜「数据包」分类被静默改成「Mod」，结果还塞进 datapacks 目录
- `Services/ModrinthService.cs:37` 白名单只有 `mod/modpack/resourcepack/shader`，`datapack` 被改写为 `mod`；但 UI 有 `datapack` 分类（`MainWindow.xaml:687`）、下载落盘也确有 `datapacks` 目录（`MainWindow.xaml.cs:3051`）。用户点「数据包」看到的是 Mod 列表，下载后还塞进 datapacks 目录。
- 建议：白名单加入 `"datapack"`。

### M3｜Java 镜像下载按字符串序挑「最新」，位数进位时选到旧构建
- `Services/JavaInstaller.cs:124` `.OrderByDescending(v => v, StringComparer.OrdinalIgnoreCase)` 对文件名里的版本做字典序，`..._17.0.5_8.zip` 会大于 `..._17.0.12_7.zip`。随后 `GetExpectedSha256Async` 取的是最新包校验值，比对必然失败 → 整个镜像下载白跑，最后以「请检查网络」报错。
- 建议：正则抽版本号按数值比较，或改用 Adoptium `release_name`。

### M4｜校验值取用逻辑对官方/镜像不对称
- `Services/JavaInstaller.cs:156/163`：官方 URL 分支直接取数组**第一个** checksum（未按目标文件名核对，`/assets/latest` 可能多条目）；镜像分支若 `binary.package.name` 与 URL 文件名略有差异就返回 `""` → `DownloadAsync:192` 抛「无法获取 SHA-256」，镜像路径事实上不可用。
- 建议：官方分支也按文件名精确匹配，取不到就明确报错。

### M5｜Java 安装无条件递归删除旧目录，被占用即失败
- `Services/JavaInstaller.cs:79-81`：新包就绪后无条件 `Directory.Delete(javaDir, true)`；若该 `java.exe` 正被运行中的游戏占用则抛 `IOException`，被 `:94` 裸 catch 吞掉转去重下官方源，用户只看到「请检查网络」。
- 建议：先 `Move(javaDir, javaDir+".old")` 让位，失败即提示「Java 正被占用」，成功后再删备份。

### M6｜裸 `catch` 把 SHA-256 校验失败当成「换源重试」
- `Services/JavaInstaller.cs:94`：裸 catch 把篡改/损坏（`:193/:198` 的校验失败）、磁盘满、目录占用全当成「可换源」，既丢失真实错误，也静默吞掉安全校验告警。
- 建议：只捕获网络/IO 类异常，`InvalidDataException`（校验失败）直接上抛。

### M7｜ServerPing 的 VarInt 越界检查在位移之后且阈值错
- `Services/ServerPing.cs:159`（同步版）与 `:176`（异步版）：`shift += 7; if (shift > 35) throw;`。第 6 个字节会执行 `(b & 0x7F) << 35`，C# 对 int 位移按 `& 0x1F` 取模等价 `<< 3`，畸形/恶意超长 VarInt 被解析成看似合法的错误长度（甚至负数），再让 `new byte[length]` 抛 OverflowException 掩盖真因。合法 VarInt 最多 5 字节。
- 建议：改为 `if (shift > 28) throw`（第 5 字节只允许低 4 位）。

### M8｜游玩记录非原子写 + 解析失败当「无记录」，历史被清零
- `Services/PlaytimeService.cs:39` 直接 `File.WriteAllText` 覆盖（同项目 `ConfigService.cs:142` 用的是 `.tmp`+`File.Move` 原子替换）；`:31` 的 `Load()` 用空 catch 把半截 JSON 当「无记录」，下次 `RecordStart` 立刻写回空列表 → 历史时长与启动次数静默清零。
- 建议：原子写；解析失败时备份坏文件而非丢弃。

### M9｜崩溃诊断用裸词无边界匹配，误诊挤掉真因
- `Services/CrashDiagnosis.cs:31` 的 `"requires"`、`:41` 的 `"Unable to access"` 是高频英文片段，`text.Contains` 极易命中普通日志（如 “Sodium requires …”）造成误诊；`:61` 只保留前 3 条并 `break`，误报会把真正原因挤掉。
- 建议：删除裸词或改带词边界的正则，并按规则权重取 Top-N。

### M10｜诊断报告在游戏运行时抓不到最关键的 latest.log
- `Services/DiagnosticsService.cs:126` `File.Copy` 以 `FileShare.Read` 打开源；latest.log 由游戏 log4j 以写方式持有 → 共享冲突抛异常，`catch {}` 静默吞掉 → 「游戏运行中点生成诊断报告」的 zip 里恰恰缺少最重要的一份日志。
- 建议：用 `new FileStream(path, Open, Read, FileShare.ReadWrite)` 流式拷贝，失败时在报告里写明「日志读取失败」。

### M11｜DoH 全连不上时不再回退系统 DNS，抗污染反致打不开
- `Services/AppInfo.cs:85-87`：只在 DoH **解析不到**任何地址时才回退系统 DNS；一旦 DoH 返回过期/污染/仅特定 CDN 的 IP，`:94-108` 逐个连接失败后就 `throw lastError`，永不尝试系统 DNS 的真实 IP，表现为「别人能开本启动器打不开」。
- 建议：把系统 DNS 地址追加到候选末尾，或 DoH 全败后回退重试一轮。

### M12｜关窗确认「否」之后，气泡引导已被不可逆拆掉
- `MainWindow.xaml.cs:789` 在弹「确认关闭」之前就先 `StopBubbleHints()`（置 `_bubbleInitialized=false`、清空 `BubbleLayer`）；用户点「否」（`:794` `e.Cancel=true`）留在窗口，但气泡引导永久失效（`InitBubbleHints` 只在 `Loaded` 调一次）。
- 建议：把清理移到确认通过之后，或放到 `Closed`。

### M13｜关掉「界面动画」后，运行中的镐子 Forever 动画永不停止
- `Controls/PickaxeLoader.xaml.cs:11` 静态 `AnimationsEnabled`；`SaveGlobalConfig`（`MainWindow.xaml.cs:392`）只改静态属性，不通知已加载实例。正在转的镐子（`RepeatBehavior.Forever`）要等下次 `IsVisibleChanged`/`Unloaded` 才停 → 取消勾选后动画仍在满 CPU 跑。
- 建议：改成 DependencyProperty，或开关处遍历实例 `StopAnimation()`。

### M14｜全局异常弹窗期间定时器继续触发，可能连环崩溃
- `App.xaml.cs:35-41`：`DispatcherUnhandledException` 里 `MessageBox.Show` 跑嵌套模态消息循环，`_gameMonitor`（2s）、气泡分钟定时器、LogViewer（1.5s）全部继续触发；若异常来自某定时器回调，就会每 tick 再抛 → 崩溃框连环弹、崩溃日志反复刷写；`Handled=true` 还让应用带损坏状态继续运行。
- 建议：弹窗前先停后台定时器，并对同一异常去重。

### M15｜皮肤素材「负缓存」永久生效
- `MainWindow.Skins.cs:172`：`catch { AssetCache[cacheKey] = null; return null; }`。首次下载内容异常（HTML 伪装 PNG）解码失败即缓存 `null` 永久生效，之后重新下载同名文件也永远显示不出来，且无日志提示。
- 建议：负缓存不写；写盘/覆盖后按 `LastWriteTime` 或主动移除该 key 失效。

### M16｜下载线程数：滑块区间与配置校验区间不一致，设置重启后丢失
- `MainWindow.xaml:1307` 滑块 `Minimum=16 Maximum=128 Value=64`；`Services/ConfigService.cs:106` 只接受 1–32，否则重置为默认 8。
- 触发：启动时配置值被钳到滑块下限 16（与保存值不符）；用户拖到 64/128 → 保存 → 下次启动被改回 8，设置凭空丢失且无提示。
- 建议：统一区间常量，校验时按滑块范围钳位而非重置默认。

### M17｜头像/图标缓存用普通 Dictionary 且在 await 之后写，并发可损坏
- `MainWindow.xaml.cs:1083` `AvatarCache[name] = bmp;`、`:1122` `IconCache[url] = bmp;` 均在 `ConfigureAwait(false)` 之后（线程池线程）；`AvatarCache/IconCache` 是普通 `Dictionary`（`:981/:982`），多处并发触发可致内部结构损坏或抛异常（被 catch 吞掉后表现为头像/图标随机不显示）。
- 建议：改 `ConcurrentDictionary`，或把写入放进 `Dispatcher.InvokeAsync`。

### M18｜「启动后自动退出启动器」必然被关窗确认框阻塞
- `MainWindow.xaml.cs:1533-1537`：`QuitAfterLaunch` 时 `Application.Current.Shutdown()` 触发 `MainWindow_Closing`，而此时 `_gameProcess != null && !HasExited` 恒成立 → `:790` 弹模态框要求确认终止游戏，「自动退出」变成「等用户点确定」。
- 建议：该路径置 `_suppressClosePrompt` 跳过提示（或先记时长再直接退出）。

### M19｜内存建议的版本判断条件永真，Mod 数恒 0
- `MainWindow.xaml.cs:3581` `var dir = _managingVersion != null ? ... : ...;`，而 `_managingVersion` 声明为 `= ""`（`:43`）且只被赋 `""`，永不 `null` → 三元式恒走 `ResolveManagingModsDir()`；未打开版本设置时拼出不存在的 `...\versions\\mods` → `modCount` 恒 0，建议内存永远只按基础值给出。
- 建议：改 `!string.IsNullOrEmpty(_managingVersion)`。

### M20｜设置页分类映射漏掉 `update`，胶囊与高亮错位
- `MainWindow.xaml.cs:678` `FindSettingsTabButton` 只映射 theme/download/默认 launch，但 `GlobalSettingsTab_Click` 支持 4 个 tab 且高亮 `GTabUpdate`。进「更新」tab 后切走再回来 → 胶囊滑回「启动」，文字高亮停在「更新」。
- 建议：补 `"update" => GTabUpdate`。

### M21｜Mod 批量更新用远端文件名直接拼落盘路径，未清洗
- `MainWindow.xaml.cs:1685` `Path.Combine(modsDir, ... : u.FileName)`，`u.FileName` 来自 Modrinth 响应（`ModrinthService.cs:199`），未做非法字符与父目录清理（对比 `:2767` 处下载单文件时是有 `Path.GetInvalidFileNameChars()` 清洗的）。异常源可用 `..\..\x.jar` 写到 mods 目录之外，或含 `:` 时抛异常被 `:1690` `catch{failed++;}` 静默吞掉。
- 建议：`Path.GetFileName` + 非法字符替换，并校验结果仍在 `modsDir` 下。

### M22｜下载页用「界面当前值」改了服务根目录却不落配置，两套路径分叉
- `MainWindow.xaml.cs:2256-2258`：`_launchService.Configure(path, ...)`，`path` 取自未保存的输入框；而其余全部逻辑（`ResolveSubDir`、`ResolveManagingModsDir`、日志/诊断/删除版本）仍用 `_config.GamePath`。启动前也不重新 `Configure` → 版本列表明明有、启动却报「版本不存在」，且方法返回后不还原。
- 建议：下载完在 `finally` 恢复 `Configure(_config...)`，或全部逻辑改读服务当前根目录。

### M23｜局部开关复用 `SaveGlobalConfig`，把半截输入一起持久化
- `MainWindow.xaml.cs:3607`（QuitAfterLaunch）、`:3615`（OfflineMode）、`:3595`（内存建议）、`:3635`（测速）都调用 `SaveGlobalConfig()`，而它无条件读所有控件（`:372-384`）。用户正在改「游戏目录」框未保存时点这些开关 → 半截路径被写入全局配置并立即 `Configure`（`:397`）→ 版本列表清空、启动失败。
- 建议：这些局部开关只写自己的字段再 `SaveGlobal`，不要复用全量保存。

### M24｜在线版本列表无属性通知，安装完「已安装」不刷新
- `Models/OnlineVersionItem.cs` 是普通 POCO，无 `INotifyPropertyChanged`；`MainWindow.xaml.cs:1762` 直接改 `item.IsInstalled`，而这些对象已绑定进列表 → 下载安装完按钮仍显示「下载此版本」，只有重新过滤/重载才更新，用户会重复点下载。
- 建议：实现通知接口并触发，或改完重建 Items。

### M25｜Mod 检查更新无重入保护，二次运行覆盖上一轮备份
- `MainWindow.xaml.cs:1607`（`async void`）在 `SetBusy(false)`（`:1643`）之后到批量替换（`:1693`）期间无任何禁用/重入标志，用户可再次点「检查更新」。第二次 `:1682` 的 `File.Move(旧文件, backup\同名, overwrite:true)` 会覆盖第一轮刚备份的旧 jar，两个循环还会互相 `File.Move` 同一文件。
- 建议：加 `_modUpdating` 标志禁用按钮，备份文件名加时间戳。

### M26｜整合包导入先建目标目录再解析基础版本 json，失败残留「幽灵版本」
- `MainWindow.xaml.cs:2126` 先 `Directory.CreateDirectory(target)`，紧接 `:2129-2132` 才 `JsonNode.Parse(File.ReadAllText(baseJson))`。`:2102` 的前置校验只判断基础版本**目录**存在，未判断 json 存在/可解析；目录在但 json 缺失/损坏（Forge 安装中断常见）时抛异常，`:2200` catch 只弹一句失败，已建空目录 `target` 不清理 → 列表出现一个打不开的空版本。
- 建议：把 json 读取/解析移到 `CreateDirectory` 之前，并在 catch 删除半成品目录。

---

## 四、低（7）

### L1｜整合包路径穿越被静默跳过，却提示「导入成功」
- `MainWindow.xaml.cs:2159`：`if (!dest.StartsWith(targetRoot,...)) continue;` 既不累加 `failedDownloads` 也不累加 `done` → `:2195` 的失败警告不出现，最终弹「导入成功」（`:2196`），实际缺文件，启动才报错。
- 建议：跳过时 `failedDownloads++` 并记录被跳过的 `rel`。

### L2｜日志查看器先更新水位再读文件，读失败后不再重试
- `Dialogs/LogViewerWindow.xaml.cs:52-54`：先写 `_lastWrite/_lastLength` 再 `ReadTail`；若 `ReadTail` 抛共享冲突，`catch` 只写「读取失败」。因水位已提前更新，游戏若不再写新行，下 tick 相等判断直接 `return`，界面永远停在旧内容且不自动恢复。
- 建议：读取成功后再提交水位，或异常时把 `_lastLength` 回退。

### L3｜气泡提示静态数组写实例控件引用，泄漏且二次窗口失效
- `MainWindow.Bubbles.cs:116` `RandomBubbleTips[1].Anchor = BtnNavDownload;`（`RandomBubbleTips` 是 `static readonly`）。窗口关闭后静态数组仍强引用已关闭窗口的按钮（GC 无法回收）；若将来再开一个 `MainWindow`，锚点判等对新控件恒 false，锚定与点击跳转静默失效。
- 建议：改为按 key 在调用时查表，或把该数组改为实例字段。

### L4｜游玩时长摘要读取不加锁，与写入并发读到半截文件
- `Services/PlaytimeService.cs:93` `GetSummary` 是唯一不取 `Gate` 锁的公开方法，与游戏退出回调里的写文件（`MainWindow.xaml.cs:1525` 路径）并发读同一文件，撞上写一半的文件被 `Load` 的 catch 吞成「尚无游玩记录」。
- 建议：`GetSummary` 同样 `lock (Gate)`。

### L5｜内存探测失败时的兜底上限从不生效
- `Services/MemoryDetector.cs:52` 失败返回 `(0, FallbackMaxAllowedMb)`，而调用处 `MainWindow.xaml.cs:299` 只在 `totalMb > 0` 时才设置 `Maximum` → 兜底上限被整体跳过，滑块上限仍是 XAML 里的固定值。
- 建议：检测失败时仍采用兜底上限，或在 UI 明示「无法检测」。

### L6｜社交协议注册状态被永久缓存，运行期新装客户端不更新
- `Services/SocialLinkService.cs:60` `ProtocolCache` 进程内永久缓存「未注册」结果，与主页每次刷新重测的意图矛盾：运行期间用户新装客户端后检测状态不更新。
- 建议：给负缓存设 TTL 或在检测到相关页刷新时失效。

### L7｜「更多披风」按钮打开的是皮肤库（页里没有披风）
- `MainWindow.Skins.cs:502` `BtnMoreCapes_Click => OpenSkinLibrary();`，但 `BuildSkinLibrary` 只生成玩家皮肤卡，页面标题写死「皮肤库」，进去没有任何披风可选；点击卡片也只调 `ApplyOnlineSkinAsync` 改皮肤。与按钮文案/注释不符。
- 建议：补披风库页，或暂改为打开披风外部页/隐藏该按钮。

---

## 备注（已排查但未发现真实缺陷，避免误报）
- 全部 XAML 事件处理器、`StaticResource` key 在代码/资源中均存在；工程 `dotnet build` 通过（0 错 0 警）。
- `csproj` 与代码引用的 `pack://` 图片均在打包清单内（`herobrine/mojang/notch/silver.png` 在磁盘但未被引用，属冗余素材非缺陷）。
- `app.manifest` 为 `asInvoker` + Per-Monitor V2 DPI，合理；`SaveService` 的 NBT 读取、`GameType` 映射、`ConfigService` 磁盘探测逻辑核对无误。
- `FabricService` 镜像参数、主窗口进度回调的线程切换、集合「先收集后删除」写法均正确。
