# SoraMusic.Mcp.exe · stdio MCP 服务

本机 ACE Music 工作台的 MCP 入口。`Mcp/Program.cs`（namespace `Sora`，C# 5 / .NET Framework 4.8）实现完整的 stdio JSON-RPC 服务，业务逻辑全部委托给共享核心 `Sora.Music`。MCP 层不直接操作文件、进程或 ACE 服务。

## 构建与启动

- 源文件：`Mcp/Program.cs`；入口 `Sora.Program.Main`。
- 引用：`System.Web.Extensions.dll`（`System.Web.Script.Serialization.JavaScriptSerializer`）。
- 产物：`bin/SoraMusic.Mcp.exe`。

```
SoraMusic.Mcp.exe
```

- 无需命令行参数。默认取安装目录的上级目录作为 ACE 根目录，可用 `SORA_ACE_ROOT` 覆盖。`sora_status` 还提供 loaded_models、components、generating、waiting；组件中的 pid 为 0 表示无法确认进程号。
- 启动时**不**构造 `Sora.Music`、不访问服务、不打开浏览器；首次 `tools/call` 时才创建核心实例，并在进程生命周期内复用。
- 传输：stdin/stdout 上 UTF-8（无 BOM）逐行 JSON-RPC 2.0；每个请求占一行，响应同样一行一个 JSON。空行忽略；stdin 结束时退出码 0。
- **stdout 仅输出协议消息**。诊断只写 stderr（仅顶层致命错误）。核心 `Invoke` 也不得向 stdout 写任何东西。
- 兼容旧协议：一行内可以是 JSON-RPC 批量数组；批量中只有通知时无输出。

客户端配置示例：

```json
{
  "mcpServers": {
    "sora-music": {
      "command": "C:\\path\\to\\bin\\SoraMusic.Mcp.exe",
      "args": []
    }
  }
}
```

## 1.1.0 实时资源

`sora_status` 返回 `hardware`：`gpu_name`、`gpu_percent`（0–100）、`engine`、`vram_used_bytes`、`vram_total_bytes`、`ram_used_bytes`、`ram_total_bytes`。GPU 为整张卡最忙引擎，内存为整机物理内存，均非 ACE 独占。采不到的字段返回 null，可能附带 error。首次取速率需预热，建议每 1–3 秒查询一次。没有增加新的工具或修改参数。

## 协议

### 版本协商

支持的协议版本（新→旧）：`2025-11-25`、`2025-06-18`、`2025-03-26`、`2024-11-05`。

`initialize` 的 `params.protocolVersion` 命中上述列表时原样回显；缺失、非字符串（`-32602`）、或不在列表内时回退到最新支持的 `2025-11-25`。

```json
{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-11-25","capabilities":{},"clientInfo":{"name":"client","version":"1.0"}}}
{"jsonrpc":"2.0","id":1,"result":{"protocolVersion":"2025-11-25","capabilities":{"tools":{"listChanged":false}},"serverInfo":{"name":"sora-music","version":"1.0.0"},"instructions":"……"}}
```

### 方法与通知

| 方法 | 说明 |
| --- | --- |
| `initialize` | 协商版本并返回 `capabilities.tools`（`listChanged:false`）、`serverInfo`、`instructions` |
| `ping` | 返回 `{}` |
| `tools/list` | 返回全部 8 个工具；不翻页，非空 `cursor` 返回 `-32602` |
| `tools/call` | 校验参数后调用核心；见下文 |

- 没有 `id` 成员的消息是通知，**一律不回复**（`notifications/initialized`、`notifications/cancelled` 及其他未知通知均静默忽略）。
- 带 `id`（含 `"id":null`）的未知方法返回 `-32601`。
- `id` 原样回显（字符串、数字、null）。
- 仅提供 `tools` 能力：无 resources / prompts / logging / sampling / completions，无 `listChanged` 通知。
- 未实现初始化门禁：`initialize` 之前也可调用其他方法。

### 错误码

| 码 | 场景 |
| --- | --- |
| `-32700` | 行不是合法 JSON（`id` 为 null） |
| `-32600` | 非对象、`jsonrpc` 不是 `"2.0"`、`method` 非字符串、`id` 类型非法、空批量数组 |
| `-32601` | 未知方法（如 `resources/list`） |
| `-32602` | 非法参数：未知工具、`arguments` 非对象、参数缺失/类型错误/越界/枚举不匹配/出现未定义参数、`params` 形态错误 |
| `-32603` | 服务端内部错误 |

错误对象形如 `{"code":-32602,"message":"Invalid params: Argument 'duration' must be an integer between 5 and 600"}`。

工具执行失败（核心 `Invoke` 抛异常）**不是** JSON-RPC 错误：仍返回 `result`，其中 `isError:true`，`content[0].text` 为异常消息（空消息时用异常类型全名），服务继续运行。参数校验失败与未知工具才是 `-32602`。

## 工具

工具名固定为 `sora_` + operation，大小写敏感。`inputSchema` 为 `type:"object"`、显式 `properties` 与 `required`，且 `additionalProperties:false`。

| 工具 | operation | 参数（必填标记 *） | readOnlyHint | destructiveHint | idempotentHint | openWorldHint |
| --- | --- | --- | --- | --- | --- | --- |
| `sora_status` | `status` | 无 | true | false | true | false |
| `sora_start` | `start` | 无 | false | false | true | false |
| `sora_list` | `list` | `limit?: integer 1..100` | true | false | true | false |
| `sora_generate` | `generate` | `caption*: string`、`lyrics?: string`、`duration?: integer 5..600`、`seed?: integer 0..2147483647`、`abc?: boolean`、`instrumental?: boolean` | false | false | false | false |
| `sora_get` | `get` | `id*: string` | true | false | true | false |
| `sora_cancel` | `cancel` | `id*: string` | false | true | true | false |
| `sora_export` | `export` | `id*: string`、`format*: "wav"｜"flac"｜"mp3"｜"abc"` | false | false | false | false |
| `sora_stop` | `stop` | 无 | false | true | true | false |

每个工具含 `name`、`title`、`description`、`inputSchema`、`annotations`。列表按上表顺序返回，无 `nextCursor`。

语义（由核心实现，MCP 只转发）：

- `start`：启动由本应用管理的无浏览器 ACE Music 服务，不打开浏览器。
- `stop`：只停止本应用管理的**空闲**服务，不影响其他进程或运行中的任务。
- `export`：导出到应用的**固定目录**（由核心定义，当前为程序目录下的 `Exports`）；MCP 不接受任何输出路径参数。
- `generate` 的 `abc` 与 `instrumental` 为布尔开关，`duration` 单位为秒。

## 参数校验

- 只接受上表列出的键；任何多余键（例如 `export` 的 `path`/`output`）返回 `-32602` `Unknown argument`。
- 必填项缺失返回 `-32602` `Missing required argument`；`arguments` 可省略或为 `null`（视为空对象），其他非对象值报错。
- 字符串仅校验类型，不要求非空；`null` 不算合法字符串/布尔/整数。
- 整数必须是 JSON 整数（整数值的 `1.0` 也接受；`1.5`、字符串、布尔均拒绝），并满足范围；传给核心时统一为 `int`。
- `format` 严格小写枚举 `wav`、`flac`、`mp3`、`abc`。
- 只有调用中实际提供的可选参数才转交核心；默认值由核心决定。已校验参数按原名称放入新的字典传给 `Music.Invoke(operation, args)`。

## 返回结构

成功：`isError:false`，`content` 只有一项 text，其 `text` 是核心返回字典经 `JavaScriptSerializer.Serialize` 后的 JSON 字符串（不重排、不改键、不加字段）：

```json
{"jsonrpc":"2.0","id":3,"result":{"content":[{"type":"text","text":"{\"operation\":\"generate\",\"args\":{},\"n\":1}"}],"isError":false}}
```

核心返回 `null` 时 `text` 为 `"null"`。各操作字典的字段（如任务字段、导出路径）由共享核心定义，见 Core 文档；本服务不提供 `structuredContent` 或 `outputSchema`。

## 核心契约

```csharp
namespace Sora
{
    public sealed class Music
    {
        public Music();
        public Dictionary<string, object> Invoke(string operation, Dictionary<string, object> args);
    }
}
```

- `Invoke` 同步执行，失败抛异常；MCP 每调用捕获异常并转为 `isError:true` 结果。构造或调用失败不会终止进程。
- operation 实际取值：`status`、`start`、`list`、`generate`、`get`、`cancel`、`export`、`stop`。
- 服务在进程内单线程逐条处理请求；核心不得向 stdout 写任何内容。若核心与桌面端共享状态文件，跨进程同步由核心负责。

## 边界

- 不支持翻页、工具列表变更通知、资源/提示词、采样、日志等级设置。
- 不持久化任何状态；任务、服务与导出目录状态全部在核心/后端。
- 批量请求支持仅为兼容旧版客户端；新版协议推荐一行一条消息。

## 本机模型来源

此 MCP 服务通过本地 [ACE Music](https://acemusic.ai) 运行时访问 ACE Music V1 Flash。模型下载、社区协议及兼容版本见[安装与模型排障](install.md)。可用 `SoraMusic.Mcp.exe --help` 或 `SoraMusic.Mcp.exe --version` 查看命令行信息。
