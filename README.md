# 空の音 · Sora Music

ACE Music V1 Flash 本地 Windows 原生工作台与 stdio MCP 服务。使用 Windows 自带 .NET Framework 4.8、C# 5 和 WPF，不需要浏览器。只连接本机 ACE 服务。客户端和 MCP 共享同一套业务逻辑。

音乐生成由 [ACE Music](https://acemusic.ai) 提供。[下载 Windows x64 ZIP](https://github.com/ASwang2205/sora-music/releases/latest) · [安装与模型排障](docs/install.md)

## 使用

运行安装目录中的 `SoraMusic.exe`。默认访问 `127.0.0.1:23765`，复用已有 ACE 服务；启动时只查询状态，不自动启动或唤醒模型。离线时可编辑草稿，在左侧「模型与资源」中点击「加载模型」启动 Flash / cpp / 4-bit 模型。开发版可设置 `SORA_ACE_ROOT` 指向已有 ACE 目录，安装版默认使用程序的上级目录。需要现有部署中的 env.cmd、模型、独立 Python 和可执行文件。启动日志在 ACE 根目录的 tmp/sora-backend.log。

1. 选择曲风或输入描述，填歌词或勾选纯音乐。种子可留空。按 Ctrl+Enter 提交；取消仅针对该窗口提交、正在跟踪的任务。等待阶段为活动条，有音频时按音频秒数与目标时长估计进度，并非精确推理进度。
2. 右栏监控每约 3 秒更新：在线空闲代表服务已就绪但没有生成任务。语言模型、DiT、解码器各算一个模型；后两者共用进程，分词器单列不计入模型。数字来自本机 ACE 的加载报告和可获取的进程信息，不代表运行了三套 ACE，也不代表 GPU 利用率。无法访问 PID 时仅使用加载报告。
3. 作品库展示最近 60 项。双击试听会导出 WAV 至程序旁的 Exports，当前窗口再次试听会复用该文件。也可单独导出 WAV、FLAC、MP3 或 ABC；同名文件按序号另存。没有现成乐谱时，ABC 导出可能触发后台转谱。复用参数会替换当前草稿；关闭窗口时把当前草稿保存到 Data/draft.json，请注意其中含歌词。
4. 关闭窗口保留后台任务，便于 MCP 继续使用。仅当服务由本安装启动且空闲时才可从面板关闭；外部启动的服务须用原启动器关闭。不会自动停止已有服务或替换原网页。

## 桌面版 1.2.0 · 导航与资源管理

- 用 Alt+1、Alt+2、Alt+3 切换创作台、模型与资源、MCP 接入。Ctrl+B 折叠或展开导航。按 Tab 移动焦点，Enter 或空格操作按钮。确认新建草稿或释放模型时可按 Esc 返回。
- 离线时可以在创作台直接点「加载模型」。加载与生成分两步，Ctrl+Enter 仅在创作台且模型就绪时提交。聚焦作品列表后按 Enter 试听。
- 「导出」旁的文件夹按钮随时可打开导出目录。MCP 接入页可查看和复制配置。右侧监控和底部播放器在切页时保留。
- 双击标题栏最大化或还原，拖动边缘缩放。按钮、开关、选中标记与页面过渡遵循系统动画偏好。实现与参考见[设计记录](docs/design.md)。
- 桌面程序与 MCP 服务独立标记版本。本次 MCP 仍为 1.1.0，工具参数和 stdio 协议保持不变。

导航收起时，悬停在图标上可查看名称。右侧「模型管理」也可进入资源页。

- 「释放模型与显存」经确认后关闭本安装管理的空闲 ACE 服务，释放模型内存和显存。服务关闭后作品库暂时离线，重新加载即可访问。外部服务需使用原启动器管理。
- 「清理内存」仅回收桌面程序闲置对象并请求 Windows 缩减驻留内存。底栏显示前后数值，继续操作时内存可能回升。其他程序占用的内存和显存不受影响。
- 预览可追加 `--resources` 或 `--mcp` 选择页面，`--fold` 收起导航。

## 1.1 · 实时监控与创作编辑

顶部每约 1.5 秒在后台采集一次整机物理内存、专用显存和 GPU 使用率。悬停看剩余容量及设备名；内存或显存达到 90% 变橙色。不可用时显示破折号，不按 0% 处理。这些数值包含其他程序，不代表 ACE 单独占用。使用 DXGI 选专用显存最大的硬件适配器，按 LUID 匹配 Windows PDH GPU 计数器；同一引擎跨进程汇总，再取最忙引擎。与任务管理器的采样时间不同，数字会波动。参见[微软 GPU 统计说明](https://devblogs.microsoft.com/directx/gpus-in-the-task-manager/)。

按[Windows 操作按钮设计建议](https://learn.microsoft.com/en-us/windows/apps/develop/ui/controls/buttons)把格式选项合并到「导出」菜单。点击主歌、副歌或桥段把标签插入光标位置。切换纯音乐会折叠歌词但不会清空；「新建草稿」会在清空非空文本前确认。使用 `--preview --compact` 可渲染最小尺寸预览。

## MCP 与扩展

点击“**MCP 接入**”复制 JSON，或将安装目录 mcp-config.json 中的 `sora-music` 条目合并到客户端的 `mcpServers`。传输为本机 stdio，命令指向 `SoraMusic.Mcp.exe`，无需参数，不要把 ACE 的 HTTP 地址当成 MCP 地址。重连客户端后先调用 `sora_status`，离线时调用 `sora_start` 并等到 ready，再用 `sora_generate` 返回的 id 查询 `sora_get`，完成后用 `sora_export` 取本机路径。仅向可信客户端提供该配置：它能访问曲库、消耗计算资源和取消任务。见 [协议与工具](docs/mcp.md)。

共享边界为 `IMusicOperations.Invoke`。新增分轨、MIDI 或 DAW 适配时，在 Core 中实现并由 Music 分派，再向 Mcp/Program.cs 的 BuildTools 注册参数和副作用，桌面端只通过 Send 调用。当前未安装 DAW、歌姬软件或自动分轨工具。

## 构建和验证

Windows x64，在项目目录执行（安装前先关闭本程序及 MCP 子进程）：

```powershell
# SORA_ACE_ROOT 指向现有 ACE 安装目录
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1 -Install "$env:SORA_ACE_ROOT\SoraMusicStudio"
# 仅本地构建与桌面回归，使用模拟曲目，不请求 ACE
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File .\tests\desktop.ps1
# 生成本机预览图并退出，支持离线状态
& .\bin\SoraMusic.exe --preview | Out-Null
# 默认只读；另加 -Generate 会实际创建一个 6 秒作品并导出 WAV
powershell -NoProfile -ExecutionPolicy Bypass -File .\tests\sdk.ps1
```

构建不下载 SDK。只有测试用到 uv、Python 与官方 MCP Python SDK。开发版输出位于忽略的 bin 目录，不提交模型、可执行文件、导出音频和本机配置。

## 许可证

Sora Music 源码采用 Apache-2.0，与上游运行时源码采用的许可证一致。[Sora Music LICENSE](LICENSE) · [上游源码 LICENSE](https://github.com/ACE-Music/ACE-Music-V1-Flash/blob/v0.3.2/LICENSE)

ACE Music V1 Flash 权重及其转换版本适用作者 TimeDomain, Inc. 的社区协议。请从作者提供的渠道获取权重，并查阅协议中的署名要求、商业使用条件和可接受使用政策。[模型社区协议](https://huggingface.co/ACE-Music/ACE-Music-V1-Flash/blob/main/LICENSE)
