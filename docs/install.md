# Windows 安装与模型排障

## 兼容的运行时与模型

| 组件 | 本项目使用的配置 | 作者来源 |
| --- | --- | --- |
| ACE Music 运行时 | Windows x64 **v0.3.2** | [官方 v0.3.2 发布页](https://github.com/ACE-Music/ACE-Music-V1-Flash/releases/tag/v0.3.2) |
| 模型权重 | **ACE Music V1 Flash**，启动参数为 `--model flash` | [Hugging Face](https://huggingface.co/ACE-Music/ACE-Music-V1-Flash) · [ModelScope](https://modelscope.cn/models/acemusic/ACE-Music-V1-Flash) |
| 本机推理 | Windows x64 Vulkan C++ workers，DiT 和解码器使用 GGUF，语言模型使用 `Q4_K_M` | [v0.3.2 Vulkan 包](https://github.com/ACE-Music/ACE-Music-V1-Flash/releases/download/v0.3.2/acemusic-cpp-windows-x64-vulkan.zip) · [同版本转换指南](https://github.com/ACE-Music/ACE-Music-V1-Flash/blob/v0.3.2/acemusic/backend/README.md#run-the-c-backend) |

`v0.3.2` 是运行时版本。Flash 是模型名称，`--bits 4` 指语言模型精度。请先阅读权重作者的社区协议，再安装和使用模型。[模型社区协议](https://huggingface.co/ACE-Music/ACE-Music-V1-Flash/blob/main/LICENSE)

## 安装

1. 按上游指南安装 Windows x64 ACE Music v0.3.2 和配套环境，下载 **ACE Music V1 Flash** 权重。Sora Music 可直接连接同一台机器上已运行的 ACE 服务，默认地址是 `127.0.0.1:23765`。如果 ACE 官方界面已能加载 Flash，可以先从上游启动本地服务，再打开 Sora Music 验证连接。[上游安装指南](https://github.com/ACE-Music/ACE-Music-V1-Flash/blob/v0.3.2/docs/INSTALL.md)
2. 把 Sora Music 桌面程序、MCP 程序和 `Sora.Core.dll` 放在 ACE 根目录下的同一个子目录，例如 `ACE-Music\SoraMusicStudio`。也可将 `SORA_ACE_ROOT` 设为实际 ACE 根目录，再从同一终端启动 Sora Music。请使用可写的工作目录，草稿和导出文件会保存在程序旁。
3. 如果要在 Sora Music 内点击「加载模型」来启动服务，需要准备下方的 Vulkan C++ 布局。使用与 v0.3.2 匹配的 workers，并按上游指南从 Flash 的原始权重生成 GGUF。ACE 安装器可能为显卡选择其它后端，官方界面可以生成音乐时，仍需核对这套 GGUF 布局是否齐全。[C++ 后端与转换指南](https://github.com/ACE-Music/ACE-Music-V1-Flash/blob/v0.3.2/acemusic/backend/README.md#run-the-c-backend)
4. 打开 `SoraMusic.exe`。ACE 已在运行时，确认「模型监控」显示就绪。使用 Vulkan C++ 布局时，也可点击「加载模型」并等待预热。准备好后生成一段短曲，再在作品库试导出 WAV。

本项目的自启动部署使用以下目录结构。已有 ACE 部署使用虚拟环境或者不同目录时，可先走第 1 步的外部服务方式，或把实际布局交给下方的 AI 排障。

```text
ACE-Music/
  acemusic.exe
  acemusic-lm.exe
  acemusic-audio.exe
  env.cmd
  python/python.exe
  models/gguf/dit.gguf
  models/gguf/decoder.gguf
  models/gguf/lm-Q4_K_M.gguf
  SoraMusicStudio/
    SoraMusic.exe
    SoraMusic.Mcp.exe
    Sora.Core.dll
```

`env.cmd` 需为本机运行时提供正确的 Python 环境、ACE 包路径及 C++ workers 路径。自启动参数可在 [Core/Music.cs](../Core/Music.cs) 核对。启动失败时先看 ACE 根目录的 `tmp/sora-backend.log`。

## 复制给本地 AI 的排障提示词

```text
我在 Windows x64 安装空の音 Sora Music。目标是用本机 ACE Music v0.3.2 运行 ACE Music V1 Flash。我的症状是【填完整报错或表现】。ACE 根目录是【填路径】，Sora Music 目录是【填路径】，GPU 是【填型号】。请检查这台机器，帮我让模型真正加载成功。

先做只读检查。核对 acemusic.exe --version、ACE 根目录与 SORA_ACE_ROOT、模型实际位置和文件大小、tmp/sora-backend.log 最先出现的错误，以及 127.0.0.1:23765 上服务的运行状态。区分服务未启动、已经在另一个端口运行、模型版本不匹配、权重下载不完整、模型文件格式与后端不匹配、启动环境缺依赖和 GPU 驱动问题。

Sora Music 的自启动参数是 serve --port 23765 --model flash --backend cpp --lm-backend cpp --bits 4 --models models --out output。检查 env.cmd 是否指向真实的 Python、ACE 包和同版本 C++ workers，并核对 models/gguf 下的 dit.gguf、decoder.gguf、lm-Q4_K_M.gguf。用上游文档判断文件格式。不要把 safetensors 改名成 GGUF，也不要用 ACE-Step 权重替代 Flash。已有 ACE 官方服务能在 127.0.0.1:23765 加载 Flash 时，优先验证 Sora Music 能否直接连接它。

上游版本：https://github.com/ACE-Music/ACE-Music-V1-Flash/releases/tag/v0.3.2
权重：https://huggingface.co/ACE-Music/ACE-Music-V1-Flash
镜像：https://modelscope.cn/models/acemusic/ACE-Music-V1-Flash
转换：https://github.com/ACE-Music/ACE-Music-V1-Flash/blob/v0.3.2/acemusic/backend/README.md#run-the-c-backend

请指出最先失败的环节，并给出可验证的最小修复。下载大文件、覆盖配置或停止现有服务前先告诉我影响并确认。保留已有草稿、作品与权重。修复后检查服务就绪和模型状态，再由我决定是否提交一小段测试生成并导出 WAV。
```
