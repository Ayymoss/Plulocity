"""Limits that the proxy, the agents and link.proto have to agree on. Reads the sources, and needs nothing that runs."""
import os, re, sys

ROOT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "src"); failed = 0
def find(file, pattern):
    with open(os.path.join(ROOT, *file.split("/")), encoding="utf-8") as f: found = re.findall(pattern, f.read())
    if len(found) != 1: sys.exit(f"{file} should have this once, and has it {len(found)} times: {pattern}")
    return eval(found[0], {"__builtins__": {}})  # such as 1 << 20

for what, *places in (
    ("the longest message", ("contract/link.proto", r"At most (\d+) MB", 1 << 20), ("Plulocity.Core/Links/Lane.cs", r"LongestMessage = ([\d <]+)", 1), ("agents/common/proxy_link.h", r"longest_message = ([\d <]+);", 1)),
    ("seconds of silence", ("contract/link.proto", r"whoever has not for (\d+)", 1), ("Plulocity.Core/Links/Lane.cs", r"Silence = TimeSpan\.FromSeconds\((\d+)\)", 1), ("agents/common/proxy_link.h", r"silence_limit = (\d+);", .001)),
    ("characters for scripts", ("contract/link.proto", r"one line of at most (\d+) characters", 1), ("Plulocity.Core/Servers/ScriptChannel.cs", r"MaxText = (\d+);", 1), ("agents/common/common.h", r"max_line = (\d+);", 1))):
    values = {file: find(file, pattern) * by for file, pattern, by in places}; same = len(set(values.values())) == 1; failed += not same
    print("PASS" if same else "FAIL", what, values)
print("PASS" if not failed else f"FAIL {failed}"); sys.exit(bool(failed))
