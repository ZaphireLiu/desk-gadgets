# desk-gadgets

Windows 上的两个 medium IL 小工具，不需要管理员权限，也不注入输入：

- **`displayctl`**：切换显示拓扑（VDD 虚拟屏 / 物理屏），带状态保存、恢复和看门狗回滚。
- **`mediactl`**：通过 Windows SMTC（System Media Transport Controls）控制媒体播放。

设计背景与 P0 验证结论见文末「已知行为」。

## 环境

- Windows 10 2004+ / Windows 11
- .NET 10 SDK（构建）
- `displayctl` 运行需要 .NET 10 运行时；`mediactl` 以自包含方式发布，不依赖本机运行时
- 目标机器上的 VDD（Virtual Display Driver）已安装并保持启用

> VDD 设备的启用/禁用需要管理员，是**一次性**动作。`displayctl` 只切换显示拓扑，不碰设备节点。

## 构建

```powershell
dotnet build -c Release

# displayctl：框架依赖，约 190 KB
dotnet publish src\DisplayCtl -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o dist

# mediactl：自包含 + 裁剪 + 压缩，约 11 MB
dotnet publish src\MediaCtl -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:PublishTrimmed=true -p:TrimMode=full -p:EnableCompressionInSingleFile=true -o dist
```

产物：`dist\displayctl.exe`（~190 KB）、`dist\mediactl.exe`（~11 MB）。

`mediactl` 的体积主要来自 `Microsoft.Windows.SDK.NET.dll`（约 24 MB）。自包含 + 裁剪 + 单文件压缩把它压到约 11 MB；`--json` 输出改成了手写序列化，避免 trimming 禁用反射。

## displayctl

```text
displayctl status  [--json]
displayctl off     [--revert-after N] [--file PATH] [--lease PATH] [--json]
displayctl on      [--file PATH] [--lease PATH] [--json]
displayctl save    [--file PATH] [--json]
displayctl restore [--file PATH] [--json]
displayctl keepalive [--lease PATH] [--json]
```

- `off`：调用 `DisplaySwitch.exe /external`，然后**校验**活动拓扑是否只剩 VDD；不是就立刻 `/extend` 回滚并返回非 0。
- `on`：调用 `DisplaySwitch.exe /extend`，再用 `SetDisplayConfig` 去掉 VDD 路径，保留物理屏。
- `status`：打印活动路径（名称、target、source、分辨率、位置）。
- `save` / `restore`：保存/重放活动拓扑（二进制状态文件，默认 `%LOCALAPPDATA%\desk-gadgets\display-state.bin`）。
- `--revert-after N`：`off` 后写一个 lease 并启动 detached 看门狗；N 秒内没有 `keepalive` 刷新 lease 就自动恢复。
- `keepalive`：刷新 lease，告诉看门狗“流程还在跑，别恢复”。

退出码：`0` 成功 / `1` 操作失败 / `2` 用法错误。

### 黑屏安全

`displayctl off` 会让物理屏熄灭，务必在脚本里加 `--revert-after`，并在长流程中周期性调用 `keepalive`：

```powershell
displayctl off --revert-after 30
# 流程运行期间
displayctl keepalive
# 流程结束后
displayctl on
```

## mediactl

```text
mediactl list      [--json]
mediactl playpause [--app SUBSTRING] [--json]
mediactl next      [--app SUBSTRING] [--json]
mediactl prev      [--app SUBSTRING] [--json]
mediactl stop      [--app SUBSTRING] [--json]
```

- 默认操作当前媒体会话；`--app` 按 `SourceAppUserModelId` 过滤（例如 `Edge`、`Spotify`）。
- `playpause` 优先 `TryTogglePlayPauseAsync`，不支持的会话返回非 0。
- 不发送任何按键，不依赖前台窗口的完整性级别。

退出码：`0` 成功 / `1` 操作被拒绝 / `2` 用法错误 / `3` 找不到媒体会话。

## 控制台绑定

Stream Dock / Mirabox 之类的软件，把按钮动作从“发送媒体键/热键”改成“运行程序”：

```text
displayctl.exe on
displayctl.exe off --revert-after 30
mediactl.exe playpause --app Edge
mediactl.exe next --app Edge
```

两个 exe 都是 **GUI 子系统**（`WinExe`），由控制台软件调用时不会闪控制台窗口。
从终端调用时 `AttachConsole` 会恢复 stdout/stderr：PowerShell、WSL 直调和 `cmd > file` 都能拿到输出；`cmd /c` 本身不会等待 GUI 程序，脚本里用 PowerShell 或 `start /wait`。

## 已知行为（P0 验证结论）

- **`DisplaySwitch.exe /external` 是能到达“仅 VDD”的可靠路径**；自己用 `SetDisplayConfig` 构造 VDD-only 配置会返回 `87`（ERROR_INVALID_PARAMETER），不要走那条路。
- **`on` 方向**用 `/extend` + 去掉 VDD 路径，`SetDisplayConfig` 返回 `0`，已验证。
- **SMTC** 在提权全屏程序（例如 `ZenlessZoneZero`）前台时仍能暂停/播放 Edge，不需要注入、不需要管理员。
- `off` 的 `/external` 行为依赖系统对“外部显示器”的判定；`displayctl` 会校验结果，失败时回滚，不盲信。
- VDD 设备必须保持启用；禁用/启用设备仍是一次性管理员动作。

## 安全边界

- 两个工具都是 Medium IL、无 admin、无网络。
- `mediactl` 不注入输入，因此不会触发 UIPI，也不会被反作弊视为合成输入。
- `displayctl` 只改显示拓扑；不执行任意命令、不写系统目录。

## License

[MIT](LICENSE)
