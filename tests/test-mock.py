"""Test the flat API with a local DLL and two processes. Requires MSVC x64, Windows 10 SDK."""
from pathlib import Path
import hashlib
import os
import re
import subprocess

here = Path(__file__).resolve().parent
build = here / "build"
build.mkdir(exist_ok=True)
os.chdir(build)
pf = Path(os.environ["ProgramFiles(x86)"])
vswhere = pf / "Microsoft Visual Studio/Installer/vswhere.exe"
vs = Path(subprocess.check_output([vswhere, "-latest", "-products", "*", "-requires",
                                  "Microsoft.VisualStudio.Component.VC.Tools.x86.x64", "-property",
                                  "installationPath"], text=True).strip())
vc = sorted((vs / "VC/Tools/MSVC").glob("*"))[-1]
sdk = pf / "Windows Kits/10"
version = sorted((sdk / "Include").glob("10.*"))[-1].name
inc = sdk / "Include" / version
lib = sdk / "Lib" / version
includes = [vc / "include", inc / "um", inc / "ucrt", inc / "shared"]
libs = [vc / "lib/x64", lib / "um/x64", lib / "ucrt/x64"]
mock = build / "MockSteam.dll"
subprocess.run([vc / "bin/Hostx64/x64/cl.exe", "/nologo", "/MT", "/LD", "/W3",
                "/D_CRT_SECURE_NO_WARNINGS", *("/I" + str(p) for p in includes),
                here / "MockSteam.c", "/link", *("/LIBPATH:" + str(p) for p in libs)], check=True)

# Substitute only the mock's hash in an isolated test build. The product binary
# cannot load the mock and has no runtime switch that bypasses verification.
mock_hash = hashlib.sha256(mock.read_bytes()).hexdigest().upper()
source = (here.parent / "src/Link.cs").read_text()
test_source = re.sub(r'const string DllSha256 = "[A-F0-9]{64}"',
                     f'const string DllSha256 = "{mock_hash}"', source)
assert test_source != source
(build / "TestMockLink.cs").write_text(test_source)
compiler = Path(os.environ["WINDIR"]) / "Microsoft.NET/Framework64/v4.0.30319/csc.exe"
exe = build / "MockTests.exe"
subprocess.run([compiler, "/nologo", "/platform:x64", "/warnaserror", "/out:" + str(exe),
                "TestMockLink.cs", here / "LinkTests.cs"], check=True)

for poll_only in [False, True]:
    env = dict(os.environ, SteamAppId="1234", SteamGameId="5678")
    if poll_only:
        env["PGST_MOCK_POLL"] = "1"
    with subprocess.Popen([exe, "--mock", mock, "host"], text=True, stdout=subprocess.PIPE,
                          env=env) as host:
        try:
            invite = host.stdout.readline()
            assert invite.startswith("PGST1.")
            guest = subprocess.run([exe, "--mock", mock, "guest"], text=True, input=invite,
                                   stdout=subprocess.PIPE, env=env, check=True, timeout=14)
            status = host.communicate(timeout=3)[0]
            assert host.returncode == 0 and "RESULT: PASS" in status and "RESULT: PASS" in guest.stdout
            print("RESULT: PASS native ABI mock", "poll" if poll_only else "callback")
        finally:
            if host.poll() is None:
                host.kill()
