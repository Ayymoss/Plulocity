"""Runs the tests that need no game servers, several parts at a time: run_simulated.py [FOLDER_OF_THE_PROXY [part of a name ...]]

JOBS in the environment says how many at a time. Fails if a part fails, does not end, or checks nothing, and shows all that it said.
"""
import ast, concurrent.futures, os, signal, subprocess, sys, time

HERE = os.path.dirname(os.path.abspath(__file__))
FILES = ["test_networks.py", "test_plugin_api.py", "test_plugins.py", "test_registration.py", "test_hostile.py", "test_limits.py", "test_control.py", "test_party.py", "test_queue.py", "test_maintenance.py", "test_scaler.py", "test_given_scripts.py"]
# They take minutes, and would otherwise be left at the end, alone.
FIRST = ["borrowed", "counted", "beside", "patient", "downloads"]
# They send as much as this computer can, and measure what still gets through. So they come last, one after the other.
ALONE = [("test_hostile.py", part) for part in ("answers", "browsers", "many", "scarce", "pieces")]
# Most parts wait for most of their time, but some count tenths of a second, and must not wait for a processor.
JOBS = int(os.environ.get("JOBS") or min(16, 2 * (os.cpu_count() or 2)))
LONGEST = 600  # seconds for one part
KEEP = os.environ.get("KEEP")  # a folder for all that each part said. With SHOW=1, that is also what its proxy did


def parts(file):
    """What a test lists as PARTS. One that is written but not in the list would never run, so that is an error."""
    tree = ast.parse(open(os.path.join(HERE, file), encoding="utf-8").read()); listed = None
    for line in tree.body:
        if isinstance(line, ast.Assign) and getattr(line.targets[0], "id", None) == "PARTS": listed = ast.literal_eval(line.value)
    written = {f.name for f in tree.body if isinstance(f, ast.FunctionDef) and [a.arg for a in f.args.args] == ["proxy", "P"]}
    if missing := written - set(listed or []): sys.exit(f"{file} does not have in PARTS: {', '.join(sorted(missing))}")
    return listed or [None]


def end(process):
    """With its proxy, which would go on without it. As Ctrl+C does, on Linux."""
    if os.name == "nt": subprocess.run(["taskkill", "/T", "/F", "/PID", str(process.pid)], capture_output=True)
    else: process.send_signal(signal.SIGINT)
    try: return process.communicate(timeout=20)[0]
    except subprocess.TimeoutExpired: process.kill(); return process.communicate()[0]


def run(file, part):
    began = time.time()
    process = subprocess.Popen([sys.executable, "-u", os.path.join(HERE, file), PROXY, *([part] if part else [])], stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                               text=True, encoding="utf-8", errors="replace", env={**os.environ, "PYTHONIOENCODING": "utf-8:backslashreplace"})
    try: said, late = process.communicate(timeout=LONGEST)[0], False
    except subprocess.TimeoutExpired: said, late = end(process), True
    lines = said.splitlines(); checks = sum(l.startswith("PASS ") for l in lines); good = process.returncode == 0 and not late and checks > 0 and not any(l.startswith("FAIL") for l in lines)
    if KEEP: open(os.path.join(KEEP, f"{file.removesuffix('.py')}-{part or 'all'}.txt"), "w", encoding="utf-8").write(said)
    print("PASS" if good else "FAIL", file.removesuffix(".py"), *([part] if part else []), f"- {checks} checks, {time.time() - began:.0f}s", *([f"\n{said.rstrip()}\n" + (f"stopped after {LONGEST} s" if late else f"ended with {process.returncode}")] if not good else []), flush=True)
    return good, checks


PROXY = os.path.abspath(sys.argv[1] if len(sys.argv) > 1 else "artifacts/proxy"); wanted = sys.argv[2:]
if not os.path.exists(os.path.join(PROXY, "Plulocity.Proxy.dll")): sys.exit(f"no proxy in {PROXY}: run scripts/build.sh first")
everything = [(file, part) for file in FILES for part in parts(file)]; tests = [t for t in everything if not wanted or any(w in f"{t[0]} {t[1] or ''}" for w in wanted)]
tests.sort(key=lambda t: (t in ALONE, t[1] not in FIRST))
if not tests: sys.exit("no part has such a name")
print(f"{len(tests)} of {len(everything)} parts, {JOBS} at a time", flush=True); began = time.time()
with concurrent.futures.ThreadPoolExecutor(JOBS) as pool:
    try: results = list(pool.map(lambda t: run(*t), [t for t in tests if t not in ALONE])); results += [run(*t) for t in tests if t in ALONE]
    except KeyboardInterrupt: pool.shutdown(cancel_futures=True); sys.exit("stopped")
failed = [" ".join(filter(None, t)) for t, (good, _) in zip(tests, results, strict=True) if not good]
print(f"{len(tests) - len(failed)} of {len(tests)} parts passed, {sum(c for _, c in results)} checks, in {time.time() - began:.0f}s", *(f"\nFAIL {f}" for f in failed)); sys.exit(bool(failed))
