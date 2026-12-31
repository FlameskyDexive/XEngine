"""Run with python3 Tools/validate_headless_editor.py <path-to-XEngine.Editor>."""
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import threading
from contextlib import contextmanager


@contextmanager
def session(command, env):
    """Run MCP over its actual pipes and require clean shutdown on stdin EOF."""
    with subprocess.Popen([*command, "--serve"], stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                          text=True, encoding="utf-8", env=env) as child:
        timer = threading.Timer(120, child.kill)
        timer.start()
        sequence = 0

        def rpc(method, params, notify=False):
            nonlocal sequence
            sequence += 1
            message = dict(jsonrpc="2.0", method=method, params=params)
            if not notify:
                message["id"] = sequence
            print(json.dumps(message), file=child.stdin, flush=True)
            if notify:
                return
            for line in child.stdout:
                reply = json.loads(line)
                if "id" not in reply:
                    continue
                assert reply["id"] == sequence and "result" in reply, reply
                return reply["result"]
            raise RuntimeError(f"Server disconnected during {method} {params}")

        def call(name, /, *, fails=False, **arguments):
            result = rpc("tools/call", dict(name="runtime_" + name, arguments=arguments))
            assert not result.get("isError"), result
            data = result.get("structuredContent") or json.loads(result["content"][0]["text"])
            assert data.get("succeeded", True) != fails, (name, arguments, data)
            return data

        try:
            rpc("initialize", dict(protocolVersion="2025-06-18", capabilities={},
                                   clientInfo=dict(name="headless-test", version="1")))
            rpc("notifications/initialized", {}, notify=True)
            tools = {tool["name"] for tool in rpc("tools/list", {})["tools"]}
            assert "runtime_prefab_file" in tools
            assert {"runtime_playmode", "runtime_screenshot"} <= tools
            assert not tools.intersection({"runtime_panel_screenshot",
                                           "runtime_eval", "runtime_input", "runtime_scene_view"})
            assert call("health")["status"] == "healthy"
            assert call("state")["isHeadless"]
            yield call
        finally:
            child.stdin.close()
            try:
                child.wait(timeout=15)
            except subprocess.TimeoutExpired:
                child.kill()
                raise
            finally:
                timer.cancel()
        assert child.returncode == 0, child.returncode


def check(editor, root):
    project = root / "Test Project"
    for folder in ("Assets", "Packages", "ProjectSettings"):
        (project / folder).mkdir(parents=True)
    marker = project / "Probe.xengine"
    marker.write_text('{"name":"Probe","engine":"XEngine","version":"0.0.1"}', encoding="utf-8")
    script = project / "Assets/HeadlessProbe.cs"
    script.write_text("public sealed class HeadlessProbe : XEngine.Runtime.MonoBehaviour "
                      "{ public int Score = 1; }", encoding="utf-8")
    home = root / "home"
    (home / "Library/Application Support").mkdir(parents=True)
    env = dict(os.environ, HOME=str(home), CFFIXED_USER_HOME=str(home), XENGINE_NPM_DISABLE="1")
    env.setdefault("NUGET_PACKAGES", str(Path.home() / ".nuget/packages"))
    env.setdefault("DOTNET_CLI_HOME", str(Path.home()))
    command = [editor, "--headless", "--project", str(marker)]
    for invalid in ([editor, "--headless"], [*command, "--play-on-load"]):
        usage = subprocess.run(invalid, env=env, capture_output=True, timeout=15)
        assert usage.returncode == 2 and not usage.stdout, usage
    startup = subprocess.run(command, env=env, stdout=subprocess.PIPE, timeout=180, check=True)
    info = json.loads(startup.stdout)
    assert info["headless"] and not any(info[key] for key in
        ("window", "graphicsDevice", "renderThread", "audio", "presents")), info
    print("PASS startup", info, flush=True)

    scene, prefab = "Scenes/Check.scene", "Prefabs/Lamp.prefab"
    with session(command, env) as call:
        lock = subprocess.run(command, env=env, capture_output=True, timeout=15)
        assert lock.returncode != 0 and b"lock" in lock.stderr.lower(), lock.stderr
        call("scene_file", action="new")
        call("object_create", name="Lamp", position=[1, 2, 3])
        call("component_add", target="Lamp", component="DirectionalLight")
        call("component_set", target="Lamp", component="DirectionalLight", values={"Intensity": 2.5})
        call("component_add", target="Lamp", component="HeadlessProbe", values={"Score": 42})
        call("scene_file", action="new", fails=True)
        call("scene_file", action="save_as", path="../outside.scene", fails=True)
        call("prefab_file", action="create", target="Lamp", path="../outside.prefab", fails=True)
        call("prefab_file", action="create", target="Lamp", path=prefab)
        call("prefab_file", action="create", target="Lamp", path=prefab, fails=True)
        call("prefab_file", action="open", path=prefab, fails=True)
        call("scene_file", action="save_as", path=scene)
        call("prefab_file", action="open", path=prefab)
        call("object_create", name="InvalidRoot")
        call("prefab_file", action="save", fails=True)
        call("undo", action="undo")
        call("object_create", name="Nested", parent="Lamp")
        call("prefab_file", action="close", fails=True)
        call("prefab_file", action="save")
        call("prefab_file", action="close")
        call("object_create", name="Copy", prefab=prefab)
        call("scene_file", action="save")
        print("PASS scene and prefab editing, lock and unsaved changes", flush=True)

    with session(command, env) as call:
        call("scene_file", action="open", path=scene)
        assert call("scene_query", name="Copy")["total"] == 1
        assert call("scene_query", name="Nested")["total"] >= 1
        lamp = call("object_get", target="Lamp")["object"]
        fields = {c["type"]: c.get("values") for c in lamp["components"]}
        assert fields["DirectionalLight"]["Intensity"] == 2.5, lamp
        assert fields["HeadlessProbe"]["Score"] == 42, lamp
        call("refresh")
        call("object_create", name="Temporary")
        call("undo", action="undo")
        assert call("scene_query", name="Temporary")["total"] == 0
        print("PASS restart, readback and undo", flush=True)

    script.write_text("public class Invalid {", encoding="utf-8")
    broken = subprocess.run(command, env=env, capture_output=True, timeout=120)
    assert broken.returncode == 1 and not broken.stdout and b"error CS" in broken.stderr, broken
    print("PASS script compile failure stops startup")


if __name__ == "__main__":
    with tempfile.TemporaryDirectory(prefix="xengine-headless-") as temp:
        check(str(Path(sys.argv[1]).resolve()), Path(temp))
