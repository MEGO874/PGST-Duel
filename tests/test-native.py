"""python -I -B test-native.py [coop-anything root] [source dir]. Uses local sockets only."""
import os
from pathlib import Path
import subprocess
import sys
import time
import uuid

here = Path(__file__).resolve().parent
hub = Path(sys.argv[1]).resolve() if len(sys.argv) > 1 else here.parents[1] / "coop-anything"
src = Path(sys.argv[2]).resolve() if len(sys.argv) > 2 else here.parent / "src"
sys.path.insert(0, str(hub / "tools" / "chaos"))
from relay import Relay

compiler = Path(os.environ["WINDIR"]) / "Microsoft.NET/Framework64/v4.0.30319/csc.exe"
build = here / "build"
build.mkdir(exist_ok=True)


def compile_for_test(name, main):
    path = build / (name + ".exe")
    sources = [src / name for name in ("Link.cs", "Bridge.cs", "CampaignCoordinator.cs",
               "CampaignStore.cs", "ProgressionRules.cs")]
    subprocess.run([compiler, "/nologo", "/platform:x64", "/warnaserror", "/define:TEST",
                    "/r:System.Runtime.Serialization.dll", "/out:" + str(path),
                    *sources, main], check=True)
    return path


def until(done, timeout):
    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline:
        if done():
            return
        time.sleep(.02)
    raise AssertionError("timed out waiting for exchange")


class Client:
    def __init__(self, folder, role, clipboard):
        self.path = folder / str(role)
        self.path.mkdir(parents=True)
        self.token = uuid.uuid4().hex
        self.role = role
        self.latest = 0
        self.process = subprocess.Popen([exe, "--bridge", self.path, self.token],
                                        creationflags=subprocess.CREATE_NO_WINDOW,
                                        env={**os.environ, "PGST_TEST_CODE_FILE": str(clipboard)})

    def write(self, n):
        action = "local" if self.role == 1 else "join"
        path = self.path / "out.txt"
        path.write_text(f"{self.token}|1|{action}|{self.role},{n}", encoding="ascii")

    def read(self, status=3):
        assert self.process.poll() is None, "bridge terminated unexpectedly"
        path = self.path / "in.txt"
        # File.Replace may briefly deny an open on Windows. The game retries
        # on its next tick and only considers missing heartbeats a disconnect.
        for attempt in range(5):
            try:
                line = path.read_text(encoding="ascii")
                break
            except (PermissionError, FileNotFoundError):
                if attempt == 4:
                    return False
                time.sleep(.005)
        token, beat, role, phase, payload = line.split("|")
        assert token == self.token and int(beat) > 0
        if int(phase) != status:
            return False
        assert int(role) == self.role
        if status == 3:
            sender, n = map(int, payload.split(","))
            assert sender == 3 - self.role and self.latest <= n <= 60
            self.latest = n
        return True

    def close(self):
        (self.path / "bridge.stop").touch()
        assert self.process.wait(timeout=3) == 0


def run(profile):
    root = build / uuid.uuid4().hex
    clipboard = root / "fake-clipboard.txt"
    host = Client(root, 1, clipboard)
    guest = relay = None
    try:
        host.write(0)
        until(lambda: host.read(1), 3)
        prefix, target, key = clipboard.read_text(encoding="ascii").split(".")
        assert prefix == "N6-27430232-PGSTL1"
        relay = Relay(("127.0.0.1", int(target)), profile=profile, seed=37).start()
        clipboard.write_text(f"{prefix}.{relay.port}.{key}", encoding="ascii")
        guest = Client(root, 2, clipboard)
        guest.write(0)
        until(lambda: host.read() and guest.read(), 12)
        for n in range(1, 61):
            if n == 15:
                relay.partition("c2s", duration_ms=650)
            if n == 40:
                relay.disconnect(450)
            host.write(n)
            guest.write(n)
            time.sleep(.05)
            assert host.read() and guest.read(), "lost link during short partition"
        until(lambda: host.read() and guest.read() and host.latest == guest.latest == 60, 12)
        stats = relay.get_stats()
        dropped = sum(d["dropped"] for d in stats.values())
        assert dropped > 0
        print(f"PASS {profile} final state 60 both directions, dropped {dropped}", flush=True)
    finally:
        if guest:
            guest.close()
        host.close()
        if relay:
            relay.close()
        if clipboard.is_file():
            clipboard.unlink()


exe = compile_for_test("NativeBridge", src / "Program.cs")
tests = compile_for_test("BridgeTests", here / "BridgeTests.cs")
subprocess.run([tests, build], check=True, timeout=20)
for scenario in ["bad_wifi", "hell"]:
    run(scenario)
