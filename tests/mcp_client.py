#!/usr/bin/env python3
"""Acceptance tests for the SoraMusic stdio MCP server.

Uses the official Python MCP SDK (``mcp.ClientSession``) to launch
``bin/SoraMusic.Mcp.exe`` over stdio.  The default run is read-only: it never
calls start/stop/cancel and never submits a generation task.  ``--generate``
opts into one real 6-second instrumental submission, polling ``sora_get`` until
``complete`` and exporting a WAV that is then checked on disk.

Every tool is expected to return one text content item whose text is a JSON
object (dictionary); schema/argument violations are JSON-RPC ``-32602``
errors, while core failures are ``isError: true`` text results.

Usage (normally via tests/sdk.ps1):
    python tests/mcp_client.py [--exe PATH] [--generate] [--timeout SECONDS]
"""

from __future__ import annotations

import argparse
import asyncio
import importlib.metadata
import json
import random
import sys
import time
from datetime import timedelta
from pathlib import Path
from typing import Any, Awaitable, Callable

from mcp import ClientSession
from mcp.client.stdio import StdioServerParameters, stdio_client
from mcp.shared.exceptions import McpError
from mcp.types import CallToolResult, TextContent

PROJECT_ROOT = Path(__file__).resolve().parent.parent
DEFAULT_EXE = PROJECT_ROOT / "bin" / "SoraMusic.Mcp.exe"

EXPECTED_TOOLS = {
    "sora_status",
    "sora_start",
    "sora_stop",
    "sora_list",
    "sora_generate",
    "sora_get",
    "sora_cancel",
    "sora_export",
}

# Tool -> required argument names and readOnlyHint (docs/mcp.md).
EXPECTED_SCHEMA = {
    "sora_status": ([], True),
    "sora_start": ([], False),
    "sora_stop": ([], False),
    "sora_list": ([], True),
    "sora_generate": (["caption"], False),
    "sora_get": (["id"], True),
    "sora_cancel": (["id"], False),
    "sora_export": (["id", "format"], False),
}

TERMINAL_FAILURE = {"failed", "stopped", "cancelled", "canceled", "error"}


class CheckFailed(AssertionError):
    pass


def check(condition: bool, message: str) -> None:
    if not condition:
        raise CheckFailed(message)


class Report:
    def __init__(self) -> None:
        self.items: list[tuple[str, bool, str]] = []

    def add(self, name: str, ok: bool, detail: str = "") -> None:
        self.items.append((name, ok, detail))
        line = f"[{'PASS' if ok else 'FAIL'}] {name}"
        if detail and not ok:
            line += f": {detail}"
        print(line, flush=True)

    @property
    def failed(self) -> int:
        return sum(1 for _, ok, _ in self.items if not ok)

    @property
    def passed(self) -> int:
        return sum(1 for _, ok, _ in self.items if ok)


async def run_step(report: Report, name: str, fn: Callable[[], Awaitable[None]]) -> None:
    try:
        await fn()
    except CheckFailed as exc:
        report.add(name, False, str(exc))
    except McpError as exc:
        report.add(name, False, f"unexpected MCP error {exc.error.code}: {exc.error.message}")
    except Exception as exc:  # noqa: BLE001 - keep the remaining steps running
        report.add(name, False, f"{type(exc).__name__}: {exc}")
    else:
        report.add(name, True)


def result_text(result: CallToolResult, tool: str) -> str:
    check(
        isinstance(result.content, list) and len(result.content) == 1,
        f"{tool}: expected exactly one content item, got {len(result.content) if isinstance(result.content, list) else type(result.content).__name__}",
    )
    item = result.content[0]
    check(isinstance(item, TextContent), f"{tool}: content[0] is {type(item).__name__}, not text")
    return item.text


async def call_json(session: ClientSession, tool: str, arguments: dict[str, Any] | None = None) -> dict[str, Any]:
    """Call a tool, require isError=false and parse its text as a JSON dict."""
    result = await session.call_tool(tool, arguments or {})
    text = result_text(result, tool)
    if result.isError:
        raise CheckFailed(f"{tool}: core rejected the call: {text!r}")
    try:
        data = json.loads(text)
    except json.JSONDecodeError as exc:
        raise CheckFailed(f"{tool}: text is not JSON ({exc}): {text[:300]!r}") from None
    check(isinstance(data, dict), f"{tool}: expected JSON object, got {type(data).__name__}: {text[:300]!r}")
    return data


async def expect_invalid_params(
    session: ClientSession,
    tool: str,
    arguments: dict[str, Any] | None,
    must_contain: str | None = None,
) -> None:
    """MCP-level invalid params must be JSON-RPC -32602, not a tool result."""
    try:
        result = await session.call_tool(tool, arguments if arguments is not None else {})
    except McpError as exc:
        check(
            exc.error.code == -32602,
            f"{tool} {arguments!r}: expected -32602, got {exc.error.code}: {exc.error.message}",
        )
        check(bool(exc.error.message), f"{tool} {arguments!r}: empty error message")
        if must_contain:
            check(
                must_contain.lower() in exc.error.message.lower(),
                f"{tool} {arguments!r}: message {exc.error.message!r} lacks {must_contain!r}",
            )
        return
    text = result_text(result, tool)
    raise CheckFailed(
        f"{tool} {arguments!r}: expected -32602 invalid params, got a tool result "
        f"(isError={result.isError}): {text[:200]!r}"
    )


async def require_initialize(session: ClientSession) -> None:
    init = await session.initialize()
    check(bool(init.protocolVersion), "initialize: empty protocolVersion")
    check(init.serverInfo.name == "sora-music", f"initialize: serverInfo.name={init.serverInfo.name!r}")
    check(bool(init.serverInfo.version), "initialize: empty serverInfo.version")
    check(init.capabilities.tools is not None, "initialize: capabilities.tools missing")
    print(
        f"      server={init.serverInfo.name} {init.serverInfo.version} "
        f"protocol={init.protocolVersion} sdk={importlib.metadata.version('mcp')}",
        flush=True,
    )


async def require_ping(session: ClientSession) -> None:
    await session.send_ping()


async def require_tools(session: ClientSession) -> list[str]:
    result = await session.list_tools()
    names = [tool.name for tool in result.tools]
    check(len(names) == len(set(names)), f"tools/list: duplicate names {names}")
    check(set(names) == EXPECTED_TOOLS, f"tools/list: expected {sorted(EXPECTED_TOOLS)}, got {sorted(names)}")
    for tool in result.tools:
        schema = tool.inputSchema
        check(isinstance(schema, dict), f"{tool.name}: inputSchema is not an object")
        check(schema.get("type") == "object", f"{tool.name}: inputSchema.type={schema.get('type')!r}")
        check(schema.get("additionalProperties") is False, f"{tool.name}: additionalProperties must be false")
        check(isinstance(schema.get("properties"), dict), f"{tool.name}: inputSchema.properties missing")
        required, read_only = EXPECTED_SCHEMA[tool.name]
        check(
            sorted(schema.get("required", [])) == sorted(required),
            f"{tool.name}: required={schema.get('required')!r}, expected {required!r}",
        )
        check(bool(tool.description), f"{tool.name}: missing description")
        annotations = tool.annotations
        check(annotations is not None, f"{tool.name}: missing annotations")
        check(
            annotations.readOnlyHint is read_only,
            f"{tool.name}: readOnlyHint={annotations.readOnlyHint!r}, expected {read_only}",
        )
        check(annotations.destructiveHint is False or tool.name in {"sora_stop", "sora_cancel"},
              f"{tool.name}: unexpected destructiveHint={annotations.destructiveHint!r}")
    return names


async def require_schema_constraints(session: ClientSession) -> None:
    tools = {tool.name: tool for tool in (await session.list_tools()).tools}
    props = tools["sora_list"].inputSchema["properties"]
    limit = props["limit"]
    check(limit.get("type") == "integer", f"sora_list.limit type={limit.get('type')!r}")
    check(limit.get("minimum") == 1 and limit.get("maximum") == 100, f"sora_list.limit bounds={limit}")

    gen = tools["sora_generate"].inputSchema["properties"]
    check(set(gen) == {"caption", "lyrics", "duration", "seed", "abc", "instrumental"}, f"sora_generate props={sorted(gen)}")
    check(gen["duration"].get("minimum") == 5 and gen["duration"].get("maximum") == 600, "sora_generate.duration bounds")
    check(gen["seed"].get("minimum") == 0 and gen["seed"].get("maximum") == 2147483647, "sora_generate.seed bounds")
    check(gen["abc"].get("type") == "boolean" and gen["instrumental"].get("type") == "boolean", "sora_generate bool props")
    check(gen["caption"].get("type") == "string" and gen["lyrics"].get("type") == "string", "sora_generate string props")

    export = tools["sora_export"].inputSchema["properties"]
    check(set(export) == {"id", "format"}, f"sora_export props={sorted(export)} (must not accept a path)")
    check(export["format"].get("enum") == ["wav", "flac", "mp3", "abc"], f"sora_export.format enum={export['format'].get('enum')!r}")


async def require_status(session: ClientSession) -> dict[str, Any] | None:
    status = await call_json(session, "sora_status", {})
    check(isinstance(status.get("state"), str) and status["state"], f"sora_status: state={status.get('state')!r}")
    check(isinstance(status.get("busy"), bool), f"sora_status: busy={status.get('busy')!r}")
    hw = status.get("hardware")
    check(isinstance(hw, dict), "sora_status: missing hardware snapshot")
    for key in ("gpu_name", "gpu_percent", "engine", "vram_used_bytes", "vram_total_bytes", "ram_used_bytes", "ram_total_bytes"):
        check(key in hw, f"hardware: missing {key}")
    check(hw["gpu_percent"] is None or 0 <= hw["gpu_percent"] <= 100, "invalid GPU utilization")
    for kind in ("ram", "vram"):
        used, total = hw[kind+"_used_bytes"], hw[kind+"_total_bytes"]
        check(used is None or 0 <= used <= total, f"invalid {kind} reading")
    print(f"      hardware={json.dumps(hw, ensure_ascii=False)}", flush=True)
    return status


async def require_list_and_get(session: ClientSession) -> dict[str, Any]:
    listing = await call_json(session, "sora_list", {"limit": 3})
    check("sessions" in listing, f"sora_list: missing 'sessions' key: {list(listing)}")
    sessions = listing["sessions"]
    check(isinstance(sessions, list), f"sora_list: sessions is {type(sessions).__name__}")
    check(len(sessions) <= 3, f"sora_list: limit=3 returned {len(sessions)} sessions")
    for i, item in enumerate(sessions):
        check(isinstance(item, dict), f"sora_list: sessions[{i}] is not an object")
        check(isinstance(item.get("id"), str) and item["id"], f"sora_list: sessions[{i}].id={item.get('id')!r}")
        check(isinstance(item.get("status"), str) and item["status"], f"sora_list: sessions[{i}].status={item.get('status')!r}")

    result: dict[str, Any] = {"sessions": sessions, "checked_ids": []}
    for item in sessions[:1]:
        detail = await call_json(session, "sora_get", {"id": item["id"]})
        check(detail.get("id") == item["id"], f"sora_get({item['id']}): id={detail.get('id')!r}")
        check(isinstance(detail.get("status"), str) and detail["status"], f"sora_get({item['id']}): status={detail.get('status')!r}")
        print(
            f"      get({item['id']}): status={detail.get('status')} "
            f"title={detail.get('title', '')!r} seconds={detail.get('seconds')!r}",
            flush=True,
        )
        result["checked_ids"].append(item["id"])
    return result


async def require_invalid_arguments(session: ClientSession) -> None:
    """Schema violations and attempted path injection must be rejected by MCP (-32602)."""
    cases: list[tuple[str, dict[str, Any] | None, str | None]] = [
        ("sora_unknown", {}, None),
        ("sora_list", {"limit": 0}, "integer"),
        ("sora_list", {"limit": 101}, "integer"),
        ("sora_list", {"limit": "3"}, "integer"),
        ("sora_list", {"limit": 3.5}, "integer"),
        ("sora_list", {"limit": 3, "extra": True}, "unknown argument"),
        ("sora_get", {}, "missing required"),
        ("sora_get", {"id": 123}, "string"),
        ("sora_get", {"id": "x", "path": "../escape"}, "unknown argument"),
        ("sora_generate", {}, "missing required"),
        ("sora_generate", {"caption": "x", "duration": 1}, "between"),
        ("sora_generate", {"caption": "x", "duration": 601}, "between"),
        ("sora_generate", {"caption": "x", "seed": -1}, "between"),
        ("sora_generate", {"caption": "x", "instrumental": "yes"}, "boolean"),
        ("sora_export", {"id": "x"}, "missing required"),
        ("sora_export", {"id": "x", "format": "WAV"}, "one of"),
        ("sora_export", {"id": "x", "format": "../escape.wav"}, "one of"),
        ("sora_export", {"id": "x", "format": "wav", "path": "../escape.wav"}, "unknown argument"),
        ("sora_export", {"id": "x", "format": "wav", "output": "escape.wav"}, "unknown argument"),
        ("sora_export", {"id": "x", "format": "wav", "outputPath": "C:/tmp/escape.wav"}, "unknown argument"),
        ("sora_export", {"id": "x", "format": "wav", "format_": "mp3"}, "unknown argument"),
    ]
    for tool, arguments, expected in cases:
        await expect_invalid_params(session, tool, arguments, expected)


def parse_generate_job(payload: dict[str, Any]) -> str:
    job_id = payload.get("id")
    check(isinstance(job_id, str) and job_id, f"sora_generate: id={job_id!r} in {payload!r}")
    batch = payload.get("batch")
    if isinstance(batch, list) and batch:
        check(all(isinstance(x, str) and x for x in batch), f"sora_generate: bad batch={batch!r}")
    return job_id


def check_wav_export(payload: dict[str, Any], exe: Path, job_id: str) -> Path:
    raw = payload.get("path")
    check(isinstance(raw, str) and raw, f"sora_export: path={raw!r} in {payload!r}")
    path = Path(raw)
    check(path.is_absolute(), f"sora_export: path is not absolute: {raw!r}")
    resolved = path.resolve()
    exports_dir = (exe.parent / "Exports").resolve()
    check(
        resolved == exports_dir or exports_dir in resolved.parents,
        f"sora_export: {resolved} is outside the fixed export directory {exports_dir}",
    )
    check(resolved.is_file(), f"sora_export: file does not exist: {resolved}")
    size = resolved.stat().st_size
    check(size >= 44, f"sora_export: wav is only {size} bytes")
    with resolved.open("rb") as fh:
        header = fh.read(12)
    check(header[:4] == b"RIFF" and header[8:12] == b"WAVE", f"sora_export: not a RIFF/WAVE file: {header!r}")
    print(f"      export {job_id}: {resolved} ({size} bytes, RIFF/WAVE header ok)", flush=True)
    return resolved


async def run_generate(session: ClientSession, exe: Path, report: Report, timeout: float, interval: float) -> None:
    seed = random.SystemRandom().randint(0, 2147483647)
    caption = "soft ambient piano loop, gentle pad, calm 6 second MCP acceptance test"
    job: dict[str, Any] = {}

    async def submit() -> None:
        payload = await call_json(
            session,
            "sora_generate",
            {"caption": caption, "duration": 6, "instrumental": True, "seed": seed},
        )
        job_id = parse_generate_job(payload)
        job.update({"id": job_id, "caption": caption, "seed": seed})
        print(
            f"      generate submitted: id={job_id} seed={seed} duration=6 instrumental=true "
            f"status={payload.get('status')!r}",
            flush=True,
        )

    await run_step(report, "generate: submit 6s instrumental (duration=6, seed, caption)", submit)
    if "id" not in job:
        return

    job_id = job["id"]

    async def wait_complete() -> None:
        deadline = time.monotonic() + timeout
        last = None
        while True:
            detail = await call_json(session, "sora_get", {"id": job_id})
            status = str(detail.get("status", "")).lower()
            if status != last:
                print(
                    f"      get({job_id}): status={status!r} seconds={detail.get('seconds')!r} "
                    f"elapsed={timeout - max(0.0, deadline - time.monotonic()):.0f}s",
                    flush=True,
                )
                last = status
            if status == "complete":
                if "error" in detail and detail["error"]:
                    print(f"      note: complete job carries error={detail['error']!r}", flush=True)
                job["detail"] = detail
                return
            if status in TERMINAL_FAILURE:
                raise CheckFailed(f"sora_get({job_id}): job ended with status={status!r}: {json.dumps(detail, ensure_ascii=False)[:500]}")
            if not status:
                raise CheckFailed(f"sora_get({job_id}): missing status field: {list(detail)}")
            remaining = deadline - time.monotonic()
            if remaining <= 0:
                raise CheckFailed(f"sora_get({job_id}): still {status!r} after {timeout:.0f}s; last={json.dumps(detail, ensure_ascii=False)[:500]}")
            await asyncio.sleep(min(interval, remaining))

    await run_step(report, f"generate: poll sora_get until complete (timeout {timeout:.0f}s)", wait_complete)
    if "detail" not in job:
        return

    async def export_wav() -> None:
        payload = await call_json(session, "sora_export", {"id": job_id, "format": "wav"})
        check_wav_export(payload, exe, job_id)

    await run_step(report, "export: sora_export(id, format='wav') -> absolute path in Exports", export_wav)


async def amain(argv: list[str]) -> int:
    parser = argparse.ArgumentParser(description="SoraMusic stdio MCP acceptance tests (official Python MCP SDK)")
    parser.add_argument(
        "--exe",
        default=None,
        help=f"path to SoraMusic.Mcp.exe (default: {DEFAULT_EXE})",
    )
    parser.add_argument(
        "--generate",
        action="store_true",
        help="also submit a real 6-second instrumental task, poll until complete and export a wav",
    )
    parser.add_argument("--timeout", type=float, default=600.0, help="generation poll timeout in seconds (default 600)")
    parser.add_argument("--poll-interval", type=float, default=3.0, help="seconds between sora_get polls (default 3)")
    parser.add_argument("--call-timeout", type=float, default=120.0, help="per tool call read timeout in seconds (default 120)")
    args = parser.parse_args(argv)

    exe = Path(args.exe).expanduser() if args.exe else DEFAULT_EXE
    exe = exe.resolve() if exe.is_absolute() else (Path.cwd() / exe).resolve()
    print(f"SoraMusic MCP acceptance tests", flush=True)
    print(f"  exe={exe}", flush=True)
    print(f"  mode={'read-only + generate + export' if args.generate else 'read-only'}", flush=True)
    if not exe.is_file():
        print(f"FAIL: MCP executable not found: {exe}", flush=True)
        return 2

    report = Report()
    server = StdioServerParameters(command=str(exe), args=[], cwd=str(exe.parent))
    async with stdio_client(server) as (read, write):
        async with ClientSession(
            read,
            write,
            read_timeout_seconds=timedelta(seconds=max(args.call_timeout, 60.0)),
        ) as session:
            await run_step(report, "initialize (protocol/version/capabilities)", lambda: require_initialize(session))
            await run_step(report, "ping", lambda: require_ping(session))
            await run_step(report, "tools/list: 8 sora_* tools with strict schemas/annotations", lambda: require_tools(session))
            await run_step(report, "tools/list: input ranges, enums, export has no path arg", lambda: require_schema_constraints(session))
            await run_step(report, "sora_status -> JSON dict with state/busy (service untouched)", lambda: require_status(session))
            await run_step(
                report,
                "sora_list(limit=3) -> sessions[{id,status}] and sora_get(id)",
                lambda: require_list_and_get(session),
            )
            await run_step(
                report,
                "invalid arguments & path injection rejected with -32602",
                lambda: require_invalid_arguments(session),
            )
            if args.generate:
                await run_generate(session, exe, report, args.timeout, args.poll_interval)
            await run_step(report, "server still responsive after errors (ping)", lambda: require_ping(session))
            await run_step(report, "sora_status still answers after errors", lambda: require_status(session))

    print(
        f"SUMMARY: {report.passed} passed, {report.failed} failed, {len(report.items)} total",
        flush=True,
    )
    return 1 if report.failed else 0


def main() -> int:
    try:
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")
        sys.stderr.reconfigure(encoding="utf-8", errors="replace")
    except (AttributeError, ValueError):
        pass
    try:
        return asyncio.run(amain(sys.argv[1:]))
    except KeyboardInterrupt:
        return 130


if __name__ == "__main__":
    raise SystemExit(main())
