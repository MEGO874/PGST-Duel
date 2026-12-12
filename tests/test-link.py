"""Run with python -I test-link.py [path/to/coop-anything]. No Steam or game required."""
from pathlib import Path
import os
import subprocess
import sys

here = Path(__file__).resolve().parent
hub = Path(sys.argv[1]).resolve() if len(sys.argv) > 1 else here.parents[1] / "coop-anything"
sys.path.insert(0, str(hub / "tools" / "chaos"))
from relay import Relay

os.chdir(here)
build = here / "build"
build.mkdir(exist_ok=True)
compiler = Path(os.environ["WINDIR"]) / "Microsoft.NET/Framework64/v4.0.30319/csc.exe"


def compile_tests(name, source):
    exe = build / (name + ".exe")
    subprocess.run([compiler, "/nologo", "/platform:x64", "/warnaserror", "/out:" + str(exe),
                    source, "LinkTests.cs"], check=True)
    return exe


def check_relay(exe, profile):
    with subprocess.Popen([exe, "--relay"], text=True, stdout=subprocess.PIPE,
                          stdin=subprocess.PIPE) as client:
        target = int(client.stdout.readline().strip())
        relay = Relay(("127.0.0.1", target), profile=profile, seed=37).start()
        try:
            output, _ = client.communicate(str(relay.port) + "\n", timeout=40)
            print(profile, output.strip(), flush=True)
            print(relay.stats, flush=True)
            assert client.returncode == 0 and "RESULT: PASS" in output
            assert sum(s["dropped"] for s in relay.stats.values()) > 0, "loss test saw no loss"
        finally:
            if client.poll() is None:
                client.kill()
            relay.close()


exe = compile_tests("LinkTests", here.parent / "src/Link.cs")
subprocess.run([exe], check=True, timeout=10)
for profile in ["bad_wifi", "hell"]:
    check_relay(exe, profile)

# Mutation twin: the wrong-key test must actually detect a broken authenticator.
source = (here.parent / "src/Link.cs").read_text()
mutant = build / "Unauthenticated.cs"
mutant.write_text(source.replace("if (mismatch != 0) return;", "if (mismatch < 0) return;"))
run = subprocess.run([compile_tests("Unauthenticated", mutant)], text=True, capture_output=True, timeout=10)
assert run.returncode != 0 and "wrong key admitted" in run.stderr
print("RESULT: PASS authentication mutation detected")
