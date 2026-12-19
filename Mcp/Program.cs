using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace Sora
{
    internal static class Program
    {
        public static int Main(string[] args)
        {
            try
            {
                if (args.Length == 1 && (args[0] == "--help" || args[0] == "-h" || args[0] == "--version"))
                {
                    Console.WriteLine("SoraMusic.Mcp " + McpServer.ServerVersion + " | ACE Music: https://acemusic.ai");
                    if (args[0] != "--version")
                    {
                        Console.WriteLine("Usage: SoraMusic.Mcp.exe [--help | --version]");
                        Console.WriteLine("Run without arguments to serve MCP over standard input and output.");
                    }
                    return 0;
                }
                return Run();
            }
            catch (Exception ex)
            {
                try
                {
                    Console.Error.WriteLine("SoraMusic.Mcp fatal: " + ex.ToString());
                }
                catch (Exception)
                {
                }
                return 1;
            }
        }

        private static int Run()
        {
            McpServer server = new McpServer();
            using (StreamReader reader = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false), true))
            using (StreamWriter writer = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)))
            {
                writer.AutoFlush = true;
                writer.NewLine = "\n";
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    if (line.Trim().Length == 0)
                    {
                        continue;
                    }
                    string response = server.HandleLine(line);
                    if (response != null)
                    {
                        writer.WriteLine(response);
                    }
                }
            }
            return 0;
        }
    }

    internal sealed class McpServer
    {
        private const string LatestProtocolVersion = "2025-11-25";
        private const string ServerName = "sora-music";
        internal const string ServerVersion = "1.1.0";

        private static readonly string[] SupportedProtocolVersions = new string[]
        {
            "2025-11-25",
            "2025-06-18",
            "2025-03-26",
            "2024-11-05"
        };

        private readonly JavaScriptSerializer _json;
        private readonly List<ToolDefinition> _tools;
        private readonly List<object> _toolList;
        private Music _music;

        public McpServer()
        {
            _json = new JavaScriptSerializer();
            _json.MaxJsonLength = int.MaxValue;
            _tools = BuildTools();
            _toolList = new List<object>();
            for (int i = 0; i < _tools.Count; i++)
            {
                _toolList.Add(BuildToolDescriptor(_tools[i]));
            }
        }

        private sealed class ArgSpec
        {
            public string Name;
            public string Kind;
            public bool Required;
            public bool HasRange;
            public long Min;
            public long Max;
            public string[] Enum;
            public string Description;
        }

        private sealed class ToolDefinition
        {
            public string Name;
            public string Operation;
            public string Title;
            public string Description;
            public ArgSpec[] Arguments;
            public bool ReadOnly;
            public bool Destructive;
            public bool Idempotent;
        }

        // ------------------------------------------------------------------
        // Tool catalog. Name = "sora_" + operation, argument names are strict.
        // ------------------------------------------------------------------

        private static List<ToolDefinition> BuildTools()
        {
            List<ToolDefinition> tools = new List<ToolDefinition>();

            AddTool(tools, "sora_status", "status", "查看状态",
                "查看 ACE 状态、模型和任务数，以及 hardware 中的整卡 GPU 占用、专用显存和系统内存（字节）。",
                new ArgSpec[0], true, false, true);

            AddTool(tools, "sora_start", "start", "启动 ACE 服务",
                "启动由本应用管理的无浏览器 ACE Music 服务；不会打开浏览器。",
                new ArgSpec[0], false, false, true);

            AddTool(tools, "sora_list", "list", "列出音乐任务",
                "列出音乐任务，可用 limit 限制返回数量。",
                new ArgSpec[]
                {
                    IntegerArg("limit", false, 1, 100, "最多返回的任务数量，范围 1..100。")
                }, true, false, true);

            AddTool(tools, "sora_generate", "generate", "生成音乐",
                "根据文字描述生成音乐；可选歌词、时长、随机种子、ABC 记谱与纯音乐选项。",
                new ArgSpec[]
                {
                    StringArg("caption", true, "音乐的文字描述（必填）。"),
                    StringArg("lyrics", false, "歌词文本。"),
                    IntegerArg("duration", false, 5, 600, "时长（秒），范围 5..600。"),
                    IntegerArg("seed", false, 0, 2147483647L, "随机种子，范围 0..2147483647。"),
                    BoolArg("abc", false, "是否启用 ABC 记谱输出。"),
                    BoolArg("instrumental", false, "是否生成纯音乐。")
                }, false, false, false);

            AddTool(tools, "sora_get", "get", "查看任务",
                "按 id 获取一个音乐任务的详细信息。",
                new ArgSpec[]
                {
                    StringArg("id", true, "音乐任务 id。")
                }, true, false, true);

            AddTool(tools, "sora_cancel", "cancel", "取消任务",
                "取消指定 id 的音乐任务。",
                new ArgSpec[]
                {
                    StringArg("id", true, "音乐任务 id。")
                }, false, true, true);

            AddTool(tools, "sora_export", "export", "导出音乐",
                "把指定 id 的音乐任务导出到应用的固定导出目录，支持 wav、flac、mp3、abc。",
                new ArgSpec[]
                {
                    StringArg("id", true, "音乐任务 id。"),
                    StringArg("format", true, "导出格式：wav、flac、mp3 或 abc。", "wav", "flac", "mp3", "abc")
                }, false, false, false);

            AddTool(tools, "sora_stop", "stop", "停止空闲服务",
                "仅停止由本应用管理的空闲 ACE 服务，不影响其他进程或其他任务。",
                new ArgSpec[0], false, true, true);

            return tools;
        }

        private static void AddTool(List<ToolDefinition> tools, string name, string operation, string title, string description, ArgSpec[] arguments, bool readOnly, bool destructive, bool idempotent)
        {
            ToolDefinition tool = new ToolDefinition();
            tool.Name = name;
            tool.Operation = operation;
            tool.Title = title;
            tool.Description = description;
            tool.Arguments = arguments == null ? new ArgSpec[0] : arguments;
            tool.ReadOnly = readOnly;
            tool.Destructive = destructive;
            tool.Idempotent = idempotent;
            tools.Add(tool);
        }

        private static ArgSpec StringArg(string name, bool required, string description, params string[] allowed)
        {
            ArgSpec spec = new ArgSpec();
            spec.Name = name;
            spec.Kind = "string";
            spec.Required = required;
            spec.Description = description;
            if (allowed != null && allowed.Length > 0)
            {
                spec.Enum = allowed;
            }
            return spec;
        }

        private static ArgSpec IntegerArg(string name, bool required, long minimum, long maximum, string description)
        {
            ArgSpec spec = new ArgSpec();
            spec.Name = name;
            spec.Kind = "integer";
            spec.Required = required;
            spec.HasRange = true;
            spec.Min = minimum;
            spec.Max = maximum;
            spec.Description = description;
            return spec;
        }

        private static ArgSpec BoolArg(string name, bool required, string description)
        {
            ArgSpec spec = new ArgSpec();
            spec.Name = name;
            spec.Kind = "boolean";
            spec.Required = required;
            spec.Description = description;
            return spec;
        }

        private static Dictionary<string, object> BuildToolDescriptor(ToolDefinition tool)
        {
            Dictionary<string, object> properties = new Dictionary<string, object>();
            List<string> required = new List<string>();
            for (int i = 0; i < tool.Arguments.Length; i++)
            {
                ArgSpec spec = tool.Arguments[i];
                Dictionary<string, object> property = new Dictionary<string, object>();
                property["type"] = spec.Kind;
                property["description"] = spec.Description;
                if (spec.Kind == "integer" && spec.HasRange)
                {
                    property["minimum"] = spec.Min;
                    property["maximum"] = spec.Max;
                }
                if (spec.Enum != null)
                {
                    property["enum"] = spec.Enum;
                }
                properties[spec.Name] = property;
                if (spec.Required)
                {
                    required.Add(spec.Name);
                }
            }

            Dictionary<string, object> schema = new Dictionary<string, object>();
            schema["type"] = "object";
            schema["properties"] = properties;
            if (required.Count > 0)
            {
                schema["required"] = required;
            }
            schema["additionalProperties"] = false;

            Dictionary<string, object> annotations = new Dictionary<string, object>();
            annotations["readOnlyHint"] = tool.ReadOnly;
            annotations["destructiveHint"] = tool.Destructive;
            annotations["idempotentHint"] = tool.Idempotent;
            annotations["openWorldHint"] = false;

            Dictionary<string, object> descriptor = new Dictionary<string, object>();
            descriptor["name"] = tool.Name;
            descriptor["title"] = tool.Title;
            descriptor["description"] = tool.Description;
            descriptor["inputSchema"] = schema;
            descriptor["annotations"] = annotations;
            return descriptor;
        }

        // ------------------------------------------------------------------
        // Transport: one JSON-RPC message per line (batch arrays also accepted).
        // ------------------------------------------------------------------

        public string HandleLine(string line)
        {
            object parsed;
            try
            {
                parsed = _json.DeserializeObject(line);
            }
            catch (Exception)
            {
                return SerializeSafe(ErrorResponse(null, -32700, "Parse error"));
            }

            object[] batch = parsed as object[];
            if (batch != null)
            {
                if (batch.Length == 0)
                {
                    return SerializeSafe(ErrorResponse(null, -32600, "Invalid Request"));
                }
                List<object> responses = new List<object>();
                for (int i = 0; i < batch.Length; i++)
                {
                    Dictionary<string, object> response;
                    try
                    {
                        response = ProcessMessage(batch[i]);
                    }
                    catch (Exception ex)
                    {
                        response = ErrorResponse(null, -32603, "Internal error: " + ex.Message);
                    }
                    if (response != null)
                    {
                        responses.Add(response);
                    }
                }
                if (responses.Count == 0)
                {
                    return null;
                }
                return SerializeSafe(responses);
            }

            Dictionary<string, object> single;
            try
            {
                single = ProcessMessage(parsed);
            }
            catch (Exception ex)
            {
                single = ErrorResponse(null, -32603, "Internal error: " + ex.Message);
            }
            if (single == null)
            {
                return null;
            }
            return SerializeSafe(single);
        }

        private Dictionary<string, object> ProcessMessage(object message)
        {
            Dictionary<string, object> request = message as Dictionary<string, object>;
            if (request == null)
            {
                return ErrorResponse(null, -32600, "Invalid Request");
            }

            object rawId;
            bool hasId = request.TryGetValue("id", out rawId);
            object id = null;
            if (hasId)
            {
                if (!IsValidId(rawId))
                {
                    return ErrorResponse(null, -32600, "Invalid Request");
                }
                id = rawId;
            }

            string method = null;
            object jsonrpcValue;
            if (request.TryGetValue("jsonrpc", out jsonrpcValue)
                && jsonrpcValue is string
                && string.Equals((string)jsonrpcValue, "2.0", StringComparison.Ordinal))
            {
                object methodValue;
                if (request.TryGetValue("method", out methodValue) && methodValue is string)
                {
                    method = (string)methodValue;
                }
            }
            if (method == null)
            {
                return ErrorResponse(id, -32600, "Invalid Request");
            }
            if (!hasId)
            {
                // Notifications (notifications/initialized, notifications/cancelled, ...)
                // never receive a response.
                return null;
            }

            object rawParams;
            if (!request.TryGetValue("params", out rawParams))
            {
                rawParams = null;
            }

            try
            {
                if (string.Equals(method, "initialize", StringComparison.Ordinal))
                {
                    return HandleInitialize(id, rawParams);
                }
                if (string.Equals(method, "ping", StringComparison.Ordinal))
                {
                    return ResultResponse(id, new Dictionary<string, object>());
                }
                if (string.Equals(method, "tools/list", StringComparison.Ordinal))
                {
                    return HandleToolsList(id, rawParams);
                }
                if (string.Equals(method, "tools/call", StringComparison.Ordinal))
                {
                    return HandleToolsCall(id, rawParams);
                }
                return ErrorResponse(id, -32601, "Method not found: " + method);
            }
            catch (Exception ex)
            {
                return ErrorResponse(id, -32603, "Internal error: " + ex.Message);
            }
        }

        private Dictionary<string, object> HandleInitialize(object id, object rawParams)
        {
            string requestedVersion = null;
            if (rawParams != null)
            {
                Dictionary<string, object> p = rawParams as Dictionary<string, object>;
                if (p == null)
                {
                    return InvalidParams(id, "params must be an object");
                }
                object versionValue;
                if (p.TryGetValue("protocolVersion", out versionValue))
                {
                    if (!(versionValue is string))
                    {
                        return InvalidParams(id, "protocolVersion must be a string");
                    }
                    requestedVersion = (string)versionValue;
                }
            }

            string negotiatedVersion = LatestProtocolVersion;
            if (requestedVersion != null)
            {
                for (int i = 0; i < SupportedProtocolVersions.Length; i++)
                {
                    if (string.Equals(SupportedProtocolVersions[i], requestedVersion, StringComparison.Ordinal))
                    {
                        negotiatedVersion = requestedVersion;
                        break;
                    }
                }
            }

            Dictionary<string, object> toolsCapability = new Dictionary<string, object>();
            toolsCapability["listChanged"] = false;
            Dictionary<string, object> capabilities = new Dictionary<string, object>();
            capabilities["tools"] = toolsCapability;
            Dictionary<string, object> serverInfo = new Dictionary<string, object>();
            serverInfo["name"] = ServerName;
            serverInfo["version"] = ServerVersion;

            Dictionary<string, object> result = new Dictionary<string, object>();
            result["protocolVersion"] = negotiatedVersion;
            result["capabilities"] = capabilities;
            result["serverInfo"] = serverInfo;
            result["instructions"] = "Sora Music 本地音乐服务。使用 sora_* 工具查看状态、生成和管理音乐；start 启动无浏览器 ACE 服务，stop 只停止本应用管理的空闲服务。";
            return ResultResponse(id, result);
        }

        private Dictionary<string, object> HandleToolsList(object id, object rawParams)
        {
            if (rawParams != null)
            {
                Dictionary<string, object> p = rawParams as Dictionary<string, object>;
                if (p == null)
                {
                    return InvalidParams(id, "params must be an object");
                }
                object cursorValue;
                if (p.TryGetValue("cursor", out cursorValue) && cursorValue != null)
                {
                    string cursor = cursorValue as string;
                    if (cursor == null)
                    {
                        return InvalidParams(id, "cursor must be a string");
                    }
                    if (cursor.Length > 0)
                    {
                        return InvalidParams(id, "Invalid cursor: tools are not paginated");
                    }
                }
            }
            Dictionary<string, object> result = new Dictionary<string, object>();
            result["tools"] = _toolList;
            return ResultResponse(id, result);
        }

        private Dictionary<string, object> HandleToolsCall(object id, object rawParams)
        {
            Dictionary<string, object> p = rawParams as Dictionary<string, object>;
            if (p == null)
            {
                return InvalidParams(id, "tools/call params must be an object with name and arguments");
            }
            object nameValue;
            if (!p.TryGetValue("name", out nameValue) || !(nameValue is string))
            {
                return InvalidParams(id, "name must be a string");
            }
            string toolName = (string)nameValue;
            ToolDefinition tool = FindTool(toolName);
            if (tool == null)
            {
                return InvalidParams(id, "Unknown tool: " + toolName);
            }

            Dictionary<string, object> arguments = new Dictionary<string, object>();
            object argumentsValue;
            if (p.TryGetValue("arguments", out argumentsValue) && argumentsValue != null)
            {
                Dictionary<string, object> argumentsObject = argumentsValue as Dictionary<string, object>;
                if (argumentsObject == null)
                {
                    return InvalidParams(id, "arguments must be an object");
                }
                arguments = argumentsObject;
            }

            string validationError;
            Dictionary<string, object> validated = ValidateArguments(tool, arguments, out validationError);
            if (validated == null)
            {
                return InvalidParams(id, validationError);
            }

            List<object> content = new List<object>();
            Dictionary<string, object> textBlock = new Dictionary<string, object>();
            textBlock["type"] = "text";
            bool isError = false;
            try
            {
                if (_music == null)
                {
                    _music = new Music();
                }
                Dictionary<string, object> coreResult = _music.Invoke(tool.Operation, validated);
                textBlock["text"] = _json.Serialize(coreResult);
            }
            catch (Exception ex)
            {
                isError = true;
                string message = ex.Message;
                if (string.IsNullOrEmpty(message))
                {
                    message = ex.GetType().FullName;
                }
                textBlock["text"] = message;
            }
            content.Add(textBlock);

            Dictionary<string, object> toolResult = new Dictionary<string, object>();
            toolResult["content"] = content;
            toolResult["isError"] = isError;
            return ResultResponse(id, toolResult);
        }

        // ------------------------------------------------------------------
        // Argument validation (strict: unknown keys, types, ranges, enums).
        // ------------------------------------------------------------------

        private ToolDefinition FindTool(string name)
        {
            for (int i = 0; i < _tools.Count; i++)
            {
                if (string.Equals(_tools[i].Name, name, StringComparison.Ordinal))
                {
                    return _tools[i];
                }
            }
            return null;
        }

        private static ArgSpec FindArgument(ToolDefinition tool, string name)
        {
            for (int i = 0; i < tool.Arguments.Length; i++)
            {
                if (string.Equals(tool.Arguments[i].Name, name, StringComparison.Ordinal))
                {
                    return tool.Arguments[i];
                }
            }
            return null;
        }

        private static Dictionary<string, object> ValidateArguments(ToolDefinition tool, Dictionary<string, object> provided, out string error)
        {
            error = null;
            Dictionary<string, object> validated = new Dictionary<string, object>();
            foreach (KeyValuePair<string, object> pair in provided)
            {
                ArgSpec spec = FindArgument(tool, pair.Key);
                if (spec == null)
                {
                    error = "Unknown argument: " + pair.Key;
                    return null;
                }
                object value;
                if (!ConvertArgument(spec, pair.Value, out value, out error))
                {
                    return null;
                }
                validated[spec.Name] = value;
            }
            for (int i = 0; i < tool.Arguments.Length; i++)
            {
                ArgSpec spec = tool.Arguments[i];
                if (spec.Required && !validated.ContainsKey(spec.Name))
                {
                    error = "Missing required argument: " + spec.Name;
                    return null;
                }
            }
            return validated;
        }

        private static bool ConvertArgument(ArgSpec spec, object rawValue, out object value, out string error)
        {
            value = null;
            error = null;

            if (spec.Kind == "string")
            {
                string text = rawValue as string;
                if (text == null)
                {
                    if (spec.Enum != null)
                    {
                        error = "Argument '" + spec.Name + "' must be a string (one of: " + string.Join(", ", spec.Enum) + ")";
                    }
                    else
                    {
                        error = "Argument '" + spec.Name + "' must be a string";
                    }
                    return false;
                }
                if (spec.Enum != null)
                {
                    bool allowed = false;
                    for (int i = 0; i < spec.Enum.Length; i++)
                    {
                        if (string.Equals(spec.Enum[i], text, StringComparison.Ordinal))
                        {
                            allowed = true;
                            break;
                        }
                    }
                    if (!allowed)
                    {
                        error = "Argument '" + spec.Name + "' must be one of: " + string.Join(", ", spec.Enum);
                        return false;
                    }
                }
                value = text;
                return true;
            }

            if (spec.Kind == "boolean")
            {
                if (!(rawValue is bool))
                {
                    error = "Argument '" + spec.Name + "' must be a boolean";
                    return false;
                }
                value = rawValue;
                return true;
            }

            if (spec.Kind == "integer")
            {
                long number;
                bool isInteger = TryGetInteger(rawValue, out number);
                if (!isInteger || (spec.HasRange && (number < spec.Min || number > spec.Max)))
                {
                    if (spec.HasRange)
                    {
                        error = "Argument '" + spec.Name + "' must be an integer between "
                            + spec.Min.ToString(CultureInfo.InvariantCulture) + " and "
                            + spec.Max.ToString(CultureInfo.InvariantCulture);
                    }
                    else
                    {
                        error = "Argument '" + spec.Name + "' must be an integer";
                    }
                    return false;
                }
                if (number < int.MinValue || number > int.MaxValue)
                {
                    error = "Argument '" + spec.Name + "' is out of range";
                    return false;
                }
                value = (int)number;
                return true;
            }

            error = "Unsupported argument type for '" + spec.Name + "'";
            return false;
        }

        private static bool TryGetInteger(object rawValue, out long number)
        {
            number = 0;
            if (rawValue == null || rawValue is bool)
            {
                return false;
            }
            if (rawValue is int)
            {
                number = (int)rawValue;
                return true;
            }
            if (rawValue is long)
            {
                number = (long)rawValue;
                return true;
            }
            if (rawValue is decimal)
            {
                decimal d = (decimal)rawValue;
                if (decimal.Truncate(d) != d)
                {
                    return false;
                }
                if (d < long.MinValue || d > long.MaxValue)
                {
                    return false;
                }
                number = (long)d;
                return true;
            }
            if (rawValue is double)
            {
                double d = (double)rawValue;
                if (double.IsNaN(d) || double.IsInfinity(d))
                {
                    return false;
                }
                if (Math.Truncate(d) != d)
                {
                    return false;
                }
                if (d < -9.0e18 || d > 9.0e18)
                {
                    return false;
                }
                number = (long)d;
                return true;
            }
            return false;
        }

        // ------------------------------------------------------------------
        // JSON-RPC helpers
        // ------------------------------------------------------------------

        private static bool IsValidId(object value)
        {
            if (value == null)
            {
                return true;
            }
            if (value is string)
            {
                return true;
            }
            if (value is int || value is long || value is decimal || value is double)
            {
                return true;
            }
            return false;
        }

        private static Dictionary<string, object> ResultResponse(object id, object result)
        {
            Dictionary<string, object> response = new Dictionary<string, object>();
            response["jsonrpc"] = "2.0";
            response["id"] = id;
            response["result"] = result;
            return response;
        }

        private static Dictionary<string, object> ErrorResponse(object id, int code, string message)
        {
            Dictionary<string, object> error = new Dictionary<string, object>();
            error["code"] = code;
            error["message"] = message;
            Dictionary<string, object> response = new Dictionary<string, object>();
            response["jsonrpc"] = "2.0";
            response["id"] = id;
            response["error"] = error;
            return response;
        }

        private static Dictionary<string, object> InvalidParams(object id, string message)
        {
            return ErrorResponse(id, -32602, "Invalid params: " + message);
        }

        private string SerializeSafe(object value)
        {
            try
            {
                return _json.Serialize(value);
            }
            catch (Exception)
            {
                return "{\"jsonrpc\":\"2.0\",\"id\":null,\"error\":{\"code\":-32603,\"message\":\"Internal error\"}}";
            }
        }
    }
}
