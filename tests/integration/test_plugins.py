"""Plugins as .cs files, in the proxy itself. Needs no game servers, so it runs anywhere with .NET: test_plugins.py FOLDER_OF_THE_PROXY

Uses a copy of that folder, so its own plugins stay as they are.
"""
import json, os, re, shutil, subprocess, sys, tempfile, time

failures = []; SOURCE = sys.argv[1] if len(sys.argv) > 1 else "artifacts/proxy"
place = tempfile.mkdtemp(prefix="plulocity-plugins-"); proxy, plugins = os.path.join(place, "proxy"), os.path.join(place, "proxy", "plugins"); config = os.path.join(place, "config")
shutil.copytree(SOURCE, proxy); os.makedirs(config); os.makedirs(plugins, exist_ok=True)
server = lambda n: {"game": f"127.0.0.1:{4700 + n}", "agent": f"127.0.0.1:{4710 + n}"}
json.dump({"game": "t4mp", "listen": "127.0.0.1:47001", "admin": "127.0.0.1:47002", "default": "alpha", "servers": {"alpha": server(1)}}, open(os.path.join(config, "proxy.json"), "w"))
COMPILED = os.path.join(config, "state", "compiled")


def check(ok, what): print("PASS" if ok else "FAIL", what, flush=True); ok or failures.append(what)
def write(path, text): path = os.path.join(plugins, path); os.makedirs(os.path.dirname(path), exist_ok=True); open(path, "w", encoding="utf-8").write(text)


def plugin(name, body='context.Logger.LogInformation("{Text}", "started " + Name);', more="", head=""):
    return f'''{head}using Microsoft.Extensions.Logging;
using Plulocity.Api.Plugins;

public sealed class {name}Plugin : Plugin
{{
    public override string Name => "{name}";
    public override ValueTask StartAsync(IPluginContext context, CancellationToken stopping)
    {{
        {body}
        return ValueTask.CompletedTask;
    }}
}}
{more}'''


def run():
    """Starts the proxy, and returns what it said until it listened, and how long that took."""
    began = time.time(); p = subprocess.Popen(["dotnet", os.path.join(proxy, "Plulocity.Proxy.dll"), os.path.join(config, "proxy.json")], stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, encoding="utf-8", env={**os.environ, "PLULOCITY_SECRET": "test"}); said = ""
    for line in p.stdout:
        said += line
        if "listening on" in line: break
    took = time.time() - began; p.kill(); p.wait(); return said, took


try:
    shutil.rmtree(plugins); os.makedirs(plugins); said, plain = run(); check("listening" in said, f"no plugins: {plain:.2f} s to start")
    write("Single.cs", plugin("Single", head="#!/usr/bin/env dotnet\n#:package Plulocity.Api@1.0.0\n#:property OutputType=Library\n"))
    write("Several/Main.cs", plugin("Several", 'context.Logger.LogInformation("{Text}", Greeting.Text + new[] { 1, 2, 3 }.Sum());')); write("Several/Greeting.cs", 'internal static class Greeting { public const string Text = "sum "; }\n')
    said, first = run(); check("started Single" in said and "loaded plugin Single" in said, "a file on its own, with lines for editors"); check("sum 6" in said, "a folder of files")
    kept = sorted(os.listdir(COMPILED)); check(len(kept) == 2, f"both kept {kept}")
    said, second = run(); check("started Single" in said and "sum 6" in said and second < plain + .4 and sorted(os.listdir(COMPILED)) == kept, f"not compiled again: {first:.2f} s, then {second:.2f} s")
    write("Single.cs", plugin("Single", 'context.Logger.LogInformation("{Text}", "changed");')); said, _ = run(); check("changed" in said and len(os.listdir(COMPILED)) == 2, "but it is after a change, and the old one goes")

    write("Broken.cs", plugin("Broken", "context.Nonsense();\n        int x = \"text\";")); said, _ = run()
    check(re.search(r"Broken\.cs does not compile:\s+Broken\.cs\(9,17\): CS1061.*\n\s+Broken\.cs\(10,17\): CS0029", said) and "changed" in said and "sum 6" in said and "   at " not in said, "mistakes are shown by line, and the others go on")
    os.remove(os.path.join(plugins, "Broken.cs"))
    write("Crash.cs", plugin("Crash", 'throw new InvalidOperationException("on purpose");')); said, _ = run(); check(re.search(r"on purpose[\s\S]*Crash\.cs:line 9", said) and "changed" in said, "an error while starting says the line"); os.remove(os.path.join(plugins, "Crash.cs"))
    write("Core.cs", plugin("Core", "_ = typeof(Plulocity.Core.ProxyHost);")); said, _ = run(); check("Core.cs(9," in said, "plugins cannot use the proxy's insides"); os.remove(os.path.join(plugins, "Core.cs"))
    write("Generated.cs", plugin("Generated", 'LogFound(context.Logger, Words.Count("three little words"), JsonSerializer.Serialize(new Box(7), Known.Default.Box));', head="using System.Text.Json;\nusing System.Text.Json.Serialization;\nusing System.Text.RegularExpressions;\n",
        more="public sealed record Box(int Size);\n[JsonSerializable(typeof(Box))] internal sealed partial class Known : JsonSerializerContext;\n").replace("sealed class GeneratedPlugin", "sealed partial class GeneratedPlugin").replace("    public override string", """    [GeneratedRegex("[a-z]+")] private static partial Regex Words { get; }
    [LoggerMessage(LogLevel.Information, "found {Number} and {Text}")] private static partial void LogFound(ILogger log, int number, string text);
    public override string"""))
    said, _ = run(); check('found 3 and {"Size":7}' in said, "code generators run, as in a build"); os.remove(os.path.join(plugins, "Generated.cs"))
    write("Part.cs", plugin("Part", head="#:include other.cs\n")); said, _ = run(); check("includes other.cs. Files that belong together go in a folder" in said, "a file that is somewhere else is named"); os.remove(os.path.join(plugins, "Part.cs"))
    write("Needy.cs", plugin("Needy", head="#:package Some.Library@2.*\n")); said, _ = run(); check("needs the package Some.Library" in said and "CS" not in said.split("Needy.cs does not compile")[1][:200], "a package that is not there is named"); os.remove(os.path.join(plugins, "Needy.cs"))
    write("Several.cs", plugin("Twice")); os.makedirs(os.path.join(plugins, "Empty")); write("Nothing.cs", "public class Nothing;\n"); said, _ = run()
    check("ignoring" in said and "Twice" not in said and "no plugin in" in said and "Nothing has no public class" in said and "sum 6" in said, "a file beside a folder of its name, an empty folder, and one without a plugin are pointed out")
    for name in ("Several.cs", "Nothing.cs"): os.remove(os.path.join(plugins, name))
    os.rmdir(os.path.join(plugins, "Empty"))

    # A library: the plugin above, compiled, is as good as any.
    library = [f for f in os.listdir(COMPILED) if f.startswith("Lib-")]
    write("Lib.cs", "namespace Lib; public static class Words { public static string Say() => \"from the library\"; }\n"); run(); library = [f for f in os.listdir(COMPILED) if f.startswith("Lib-")]
    os.remove(os.path.join(plugins, "Lib.cs")); write("User/User.cs", plugin("User", 'context.Logger.LogInformation("{Text}", Lib.Words.Say());', head="#:package Lib@1.0\n")); shutil.copy(os.path.join(COMPILED, library[0]), os.path.join(plugins, "User", "Lib.dll"))
    said, _ = run(); check("from the library" in said, "a library in its folder"); shutil.rmtree(os.path.join(plugins, "User"))

    shutil.rmtree(os.path.join(config, "state")); open(os.path.join(config, "state"), "w").close(); said, _ = run(); check("changed" in said and "listening" in said, "it also works where nothing can be kept")
finally: shutil.rmtree(place, ignore_errors=True)
print("PASS" if not failures else f"FAIL {len(failures)}")
