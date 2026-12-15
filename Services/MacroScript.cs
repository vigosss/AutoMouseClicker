using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Ming_AutoClicker.Models;
using MoonSharp.Interpreter;

namespace Ming_AutoClicker.Services;

/// <summary>Node numbers are stable within an execution snapshot, including disabled nodes.
/// No file names, notes or UI strings are interpolated into executable source.</summary>
internal sealed class MacroScript
{
    public MacroAction[] Nodes { get; }
    public string Source { get; }
    private readonly Dictionary<int, int> _lines = new();
    private readonly Dictionary<MacroAction, int> _ids;
    private readonly StringBuilder _source = new();
    private int _line = 1;

    public MacroScript(MacroProfile profile)
    {
        Nodes = MacroTree.Flatten(profile.Actions).ToArray();
        _ids = Nodes.Select((node, i) => (node, i)).ToDictionary(p => p.node, p => p.i + 1);
        if (profile.Script != null)
        {
            Source = profile.Script;
            return;
        }

        var blocks = profile.Actions.OfType<FlowAction>()
            .Where(f => f.Enabled && f.Kind == FlowKind.DefineBlock).ToArray();
        if (blocks.Length > 0) Write("local __blocks = {}", 0);
        foreach (var block in blocks)
        {
            Write($"__blocks[{Quote(block.Name)}] = function()", _ids[block]);
            Write($"  action({_ids[block]})", _ids[block]);
            Emit(block.Children, "  ");
            Write("end", _ids[block]);
        }
        Emit(profile.Actions, "");
        Source = _source.ToString();
    }

    private void Write(string text, int id)
    {
        _source.Append(text).Append('\n');
        for (int i = 0; i <= text.Count(c => c == '\n'); i++) _lines[_line++] = id;
    }

    private static string Quote(string value) => "\"" + value.Replace("\\","\\\\").Replace("\"","\\\"")
        .Replace("\r", "\\r").Replace("\n", "\\n") + "\"";

    private void Emit(IEnumerable<MacroAction> actions, string indent)
    {
        foreach (var node in actions.Where(n => n.Enabled))
        {
            int i = _ids[node];
            void Line(string s) => Write(indent + s, i);
            var invoke = $"action({i})";
            if (node is FindImageAction { Operation: "SaveResult" or "SaveAll" } img)
                Line($"{img.VariableName} = {invoke} -- FindImage");
            else if (node is not FlowAction f)
                Line($"{invoke} -- {node.Type}");
            else switch (f.Kind)
            {
                case FlowKind.DefineBlock: break;
                case FlowKind.CallBlock:
                    Line(invoke);
                    Line($"__blocks[{Quote(f.Name)}]()");
                    break;
                case FlowKind.If:
                    Line(invoke);
                    Line($"if ({f.Expression}) then");
                    Emit(f.Children, indent + "  ");
                    if (f.ElseChildren.Count != 0)
                    {
                        Line("else");
                        Emit(f.ElseChildren, indent + "  ");
                    }
                    Line("end");
                    break;
                case FlowKind.Loop:
                    var count = string.IsNullOrWhiteSpace(f.Expression)
                        ? f.Count.ToString(CultureInfo.InvariantCulture) : f.Expression;
                    Line("do");
                    Line($"  local __n = action({i}, ({count}))");
                    Line("  local __i = 0");
                    Line("  while __n == 0 or __i < __n do");
                    if (f.IntervalMs > 0) Line($"    if __i > 0 then wait({f.IntervalMs}) end");
                    Line("    __i = __i + 1");
                    Emit(f.Children, indent + "    ");
                    Line("  end");
                    Line("end");
                    break;
                case FlowKind.FileLoop:
                    Line($"for __i, __line in ipairs({invoke}) do");
                    Line($"  {f.Name} = __line");
                    Emit(f.Children, indent + "  ");
                    Line("end");
                    break;
                case FlowKind.Break:
                    Line($"do {invoke} break end");
                    break;
                case FlowKind.SetVariable:
                    Line(invoke);
                    Line($"{f.Name} = ({f.Expression})");
                    break;
                case FlowKind.Elapsed:
                case FlowKind.Ocr:
                    Line($"{f.Name} = {invoke}");
                    break;
                case FlowKind.Script:
                    Line(invoke);
                    Line("do");
                    Write(f.Text, i);
                    Line("end");
                    break;
                default:
                    Line($"{invoke} -- {f.Kind}");
                    break;
            }
        }
    }

    public int? NodeForError(string message)
    {
        var m = Regex.Match(message, @"\((\d+)[,:)]");
        return m.Success && int.TryParse(m.Groups[1].Value, out int line) ? NodeAt(line) : null;
    }

    public int? NodeAt(int line) => _lines.TryGetValue(line, out int id) && id > 0 ? id - 1 : null;
}

/// <summary>Every host call suspends Lua. The executor can await the operation and still
/// cancel tight computation loops at the next instruction budget boundary.</summary>
internal sealed class ScriptFiber
{
    private readonly Coroutine _coroutine;
    private (int Index, MacroAction Action, DynValue[] Args)? _pending;
    public Func<string, DynValue[], (int Index, MacroAction Action)> Resolve { private get; set; } = null!;
    private readonly HashSet<string> _builtins;
    public Script Vm { get; }
    public DynValue Result { get; set; } = DynValue.Nil;
    public MacroScript Program { get; }
    public bool Done { get; set; }

    public ScriptFiber(MacroScript program)
    {
        Program = program;
        Vm = new Script(CoreModules.Basic | CoreModules.Math | CoreModules.Table |
            CoreModules.TableIterators | CoreModules.String);
        Vm.Options.CheckThreadAccess = false; // Resumes are serialized, but can change worker threads.
        // Basic can also register chunk loaders. Never let scripts request host files
        // or additional modules, even if the runtime's module defaults change.
        foreach (var name in new[] { "print", "collectgarbage", "load", "loadfile", "loadstring", "dofile",
            "require", "package", "os", "io", "debug", "dynamic" })
            Vm.Globals.Remove(name);
        foreach (string name in new[] { "action", "wait", "click", "move", "key", "input", "log" })
        {
            Vm.Globals[name] = DynValue.NewCallback((_, arguments) =>
            {
                // Resolve and validate inside the callback so MoonSharp can attach
                // the actual source location before the coroutine yields to C#.
                var args = arguments.GetArray();
                try
                {
                    var (index, action) = Resolve(name, args);
                    _pending = (index, action, args);
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
                {
                    throw new ScriptRuntimeException(ex.Message);
                }
                return DynValue.NewYieldReq([]);
            });
        }
        _builtins = Vm.Globals.Keys.Where(k => k.Type == DataType.String).Select(k => k.String).ToHashSet();
        var chunk = Vm.LoadString(program.Source, null, "macro");
        _coroutine = Vm.CreateCoroutine(chunk).Coroutine;
        _coroutine.AutoYieldCounter = 4096;
    }

    public (int Index, MacroAction Action, DynValue[] Args)? Next(CancellationToken token)
    {
        if (Done) return null;
        token.ThrowIfCancellationRequested();
        _pending = null;
        if (_coroutine.State == CoroutineState.Suspended)
            _coroutine.Resume(Result);
        else _coroutine.Resume();
        Result = DynValue.Nil;
        Done = _coroutine.State == CoroutineState.Dead;
        return _pending;
    }

    public string Variables => string.Join("\n", Vm.Globals.Pairs
        .Where(p => p.Key.Type == DataType.String && !_builtins.Contains(p.Key.String))
        .Take(100).Select(p => $"{p.Key.String} = {Describe(p.Value)}"));

    private static string Describe(DynValue value)
    {
        var text = value.Type == DataType.Table
            ? "{ " + string.Join(", ", value.Table.Pairs.Take(12).Select(p => $"{p.Key} = {p.Value}")) + " }"
            : value.ToPrintString();
        return text.Length > 512 ? text[..512] + "…" : text;
    }
}
