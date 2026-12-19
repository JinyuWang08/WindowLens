"""Run local MCP and process cleanup tests using only a private WPF document."""

import asyncio
import json
import subprocess
import sys
from pathlib import Path
from unittest.mock import patch

from mcp import ClientSession, StdioServerParameters
from mcp.client.stdio import stdio_client

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
import server  # noqa: E402

EXPECTED = {
    "list_windows", "inspect_window", "window_changes", "read_document",
    "read_incremental", "wait_for_element", "watch_window", "wait_for_completion",
    "collect_response",
}
SECTION = dict(anchor="LocalQuestion", marker="DONE")


async def protocol(target):
    params = StdioServerParameters(
        command=sys.executable, args=["-I", str(ROOT / "server.py")]
    )
    async with stdio_client(params) as (reader, writer):
        async with ClientSession(reader, writer) as client:
            await client.initialize()
            tools = (await client.list_tools()).tools
            assert {t.name for t in tools} == EXPECTED
            assert all(t.annotations.readOnlyHint for t in tools)

            async def call(name, **options):
                result = await client.call_tool(name, {**target, **options})
                assert not result.isError, name
                return json.loads(result.content[0].text)

            summary = await call("inspect_window")
            assert summary["stats"]["roles"]["Document"] == 1 and "nodes" not in summary
            capped = await call("inspect_window", limit=1)
            assert capped["stats"]["coverage"] == "partial"
            delta = await call("window_changes", ms=150, role="NoSuchRole")
            assert not any(delta[k] for k in ("added", "changed", "removed"))
            for invalid in ({"hwnd": 0}, {"pid": target["pid"] + 1}, {"depth": 65},
                            {"limit": 0}, {"find": "--summary"}):
                result = await client.call_tool("inspect_window", {**target, **invalid})
                assert result.isError
            pair = await asyncio.gather(
                call("inspect_window", role="NoSuchRole", summary=False),
                call("inspect_window", role="NoSuchRole", summary=False),
            )
            assert all(item["nodes"] == [] for item in pair)
            hit = await call("wait_for_element", role="Document", timeout_ms=4000)
            assert hit["status"] == "found"
            watch = await call("watch_window", timeout_ms=600)
            assert watch["status"] in {"changed", "timeout"}
            complete = await call("wait_for_completion", **SECTION, stable_ms=400, timeout_ms=5000)
            assert complete["status"] == "completed" and complete["markerFound"]
            full = await call("read_document", **SECTION)
            assert full["text"] == "Sample response" and not full["more"]
            reply = await call("collect_response", **SECTION, stable_ms=400, timeout_ms=5000,
                               max_chars=6)
            assert reply["status"] == "completed" and reply["verified"]
            first = reply["result"]
            assert first["more"] and first["text"] == "Sample"
            rest = await call("read_incremental", **SECTION, cursor=first["cursor"])
            assert first["text"] + rest["text"] == full["text"]
            same = await call("read_incremental", **SECTION, cursor=rest["cursor"])
            assert same["text"] == ""
            invalid = await call("read_incremental", **SECTION, cursor="invalid")
            assert invalid["status"] == "reset_required" and "text" not in invalid
            print("PASS: 9 read-only tools discovered, 8 scoped calls tested")


async def cleanup(target):
    workers = []
    spawn = asyncio.create_subprocess_exec

    async def capture(*args, **kwargs):
        child = await spawn(*args, **kwargs)
        workers.append(child)
        return child

    absent = dict(anchor="MissingQuestion", marker="DONE", stable_ms=400)
    with patch("asyncio.create_subprocess_exec", capture):
        await asyncio.sleep(0.3)
        assert not workers
        for coroutine in (server.wait_for_element(**target, find="missing", timeout_ms=30000),
                          server.collect_response(**target, **absent, timeout_ms=30000)):
            count = len(workers)
            task = asyncio.create_task(coroutine)
            try:
                await asyncio.sleep(1)
                assert len(workers) == count + 1 and workers[-1].returncode is None
            finally:
                task.cancel()
                try:
                    await task
                except asyncio.CancelledError:
                    pass
            assert workers[-1].returncode is not None
        result = json.loads(await server.collect_response(**target, **absent, timeout_ms=1300))
        assert result["status"] == "timeout" and not result["verified"] and result["result"] is None
        assert len(workers) == 3 and workers[-1].returncode == 0
        try:
            await server.wait_for_element(target["hwnd"], target["pid"] + 1, find="missing")
        except ValueError:
            pass
        assert len(workers) == 4 and workers[-1].returncode == 1

    # Simulate an MCP owner exiting while a worker is still waiting.
    owner = await spawn(sys.executable, "-I", "-c", "import sys; sys.stdin.read()",
                        stdin=asyncio.subprocess.PIPE, creationflags=subprocess.CREATE_NO_WINDOW)
    child = None
    try:
        child = await spawn(str(server.exe), "wait", "--owner", str(owner.pid),
                            "--hwnd", str(target["hwnd"]), "--pid", str(target["pid"]),
                            "--find", "missing", "--timeout", "30000",
                            creationflags=subprocess.CREATE_NO_WINDOW)
        await asyncio.sleep(1)
        assert child.returncode is None
        owner.stdin.close()
        assert await asyncio.wait_for(owner.wait(), 5) == 0
        assert await asyncio.wait_for(child.wait(), 5) == 4
    finally:
        for proc in (owner, child):
            if proc and proc.returncode is None:
                proc.kill()
                await proc.wait()
    print("PASS: idle, cancellation, timeout, PID mismatch and owner exit")


async def main():
    if not __debug__:
        raise RuntimeError("Run this smoke test with Python assertions enabled.")
    proc = await asyncio.create_subprocess_exec(
        "powershell.exe", "-NoProfile", "-STA", "-File", str(ROOT / "tests" / "fixture.ps1"),
        stdin=asyncio.subprocess.PIPE, stdout=asyncio.subprocess.PIPE,
        creationflags=subprocess.CREATE_NO_WINDOW,
    )
    try:
        line = await asyncio.wait_for(proc.stdout.readline(), 15)
        if not line.strip().isdigit():
            raise RuntimeError("WPF test window failed to start.")
        target = {"hwnd": int(line), "pid": proc.pid}
        await protocol(target)
        await cleanup(target)
    finally:
        proc.stdin.close()
        try:
            await asyncio.wait_for(proc.wait(), 4)
        except asyncio.TimeoutError:
            proc.kill()
            await proc.wait()


if __name__ == "__main__":
    asyncio.run(asyncio.wait_for(main(), timeout=80))
