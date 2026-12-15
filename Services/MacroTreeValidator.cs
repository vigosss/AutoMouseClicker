using System.IO;
using System.Text.RegularExpressions;
using Ming_AutoClicker.Models;

namespace Ming_AutoClicker.Services;

/// <summary>Structural checks are also used when loading editable drafts. References are
/// checked separately, before the first input is sent.</summary>
public static class MacroTreeValidator
{
    private const int MaxLevels = 60; // Two JSON containers per level, plus the profile and leaf data.
    private static LocalizationService Strings => LocalizationService.Current;

    internal static bool TryValidateStructure(MacroProfile profile, out string error)
    {
        if (profile.SchemaVersion is < 1 or > MacroProfile.CurrentSchemaVersion)
        {
            error = Strings.Format("NodeVersion", profile.SchemaVersion);
            return false;
        }
        if (string.IsNullOrWhiteSpace(profile.Id) || profile.Id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            error = Strings.Format("MacroInvalidIdentifier", profile.Id);
            return false;
        }
        var ids = new HashSet<string>(StringComparer.Ordinal);
        string? Check(IEnumerable<MacroAction>? actions, int level)
        {
            if (actions == null || level > MaxLevels) return Strings.GetString("NodeStructure");
            foreach (var node in actions)
            {
                if (node == null || node.Children == null || node.ElseChildren == null)
                    return Strings.GetString("NodeStructure");
                if (string.IsNullOrWhiteSpace(node.Id) || !ids.Add(node.Id)) return Strings.GetString("NodeIdentity");
                if (node.ElseChildren.Count > 0 && node is not FlowAction { Kind: FlowKind.If } ||
                    node.Children.Count > 0 && node is not FlowAction
                        { Kind: FlowKind.If or FlowKind.Loop or FlowKind.FileLoop or FlowKind.DefineBlock })
                    return Strings.GetString("NodeStructure");
                if (node.Children.Count > 0 && Check(node.Children, level + 1) is { } children) return children;
                if (node.ElseChildren.Count > 0 && Check(node.ElseChildren, level + 1) is { } other) return other;
            }
            return null;
        }
        error = Check(profile.Actions, 1) ?? string.Empty;
        return error.Length == 0;
    }

    public static bool TryValidate(MacroProfile profile, out string error)
    {
        if (!TryValidateStructure(profile, out error)) return false;
        var blocks = new Dictionary<string, FlowAction>(StringComparer.Ordinal);
        var nodes = MacroTree.Flatten(profile.Actions).Select((node, index) => (node, index))
            .ToDictionary(item => item.node, item => item.index + 1);
        string At(MacroAction action, string reason) => Strings.Format("NodeStepError", nodes[action], reason);
        foreach (var node in profile.Actions.OfType<FlowAction>().Where(x => x.Enabled && x.Kind == FlowKind.DefineBlock))
        {
            if (!string.IsNullOrWhiteSpace(node.Name) && !blocks.TryAdd(node.Name, node))
            {
                error = At(node, Strings.Format("NodeBlockDuplicate", node.Name));
                return false;
            }
        }
        // Legacy SavePosition clicks are resolved at runtime within one call/round.
        var strictPositions = nodes.Keys.Any(node => node is FlowAction or FindImageAction { SavesResult: true });
        string? Visit(IEnumerable<MacroAction> actions, Scope scope, bool root, bool inLoop)
        {
            foreach (var node in actions)
            {
                if (!node.Enabled) continue;
                if (!MacroActionValidator.TryValidate(node, out var reason)) return At(node, reason);
                if (profile.Script != null) continue; // The retained tree supplies host bindings, not control flow.
                if (node is FindColorAction { Operation: ColorOperation.SavePosition } color)
                    scope.Variables[color.VariableName.Trim()] = VariableKind.Position;
                if (node is FindImageAction { SavesResult: true } find)
                {
                    if (!ValidName(find.VariableName)) return At(node, Strings.Format("NodeVariableName", find.VariableName));
                    scope.Variables[find.VariableName] = VariableKind.Match;
                }
                if (node is MouseClickAction { PositionSource: ClickPositionSource.Variable } click &&
                    (strictPositions || click.VariableName.EndsWith(".position", StringComparison.Ordinal)))
                {
                    var value = click.VariableName.Trim();
                    var name = value.EndsWith(".position", StringComparison.Ordinal) ? value[..^9] : value;
                    if (!scope.Variables.TryGetValue(name, out var kind))
                        return At(node, Strings.Format("NodeVariableMissing", name));
                    if (kind is not (VariableKind.Match or VariableKind.Position) ||
                        kind == VariableKind.Position && name != value)
                        return At(node, Strings.Format("NodePositionExpected", name));
                }
                if (node is not FlowAction flow) continue;
                if (flow.Kind is FlowKind.If or FlowKind.Loop or FlowKind.SetVariable &&
                    CheckReferences(flow.Expression, scope) is { } problem) return At(node, problem);
                if (flow.Kind is FlowKind.SetVariable or FlowKind.FileLoop or FlowKind.Ocr or FlowKind.Elapsed &&
                    !ValidName(flow.Name)) return At(node, Strings.Format("NodeVariableName", flow.Name));

                switch (flow.Kind)
                {
                    case FlowKind.Script:
                        // Code nodes may create globals dynamically. Only later expressions in
                        // this scope or its descendants can see them. Clicks still need a
                        // validated host-side point and never accept arbitrary script objects.
                        scope.HasCustomCode = true;
                        break;
                    case FlowKind.Break when !inLoop:
                        return At(node, Strings.GetString("NodeBreakScope"));
                    case FlowKind.CallBlock when !blocks.ContainsKey(flow.Name):
                        return At(node, Strings.Format("NodeBlockMissing", flow.Name));
                    case FlowKind.DefineBlock:
                        if (!root) return At(node, Strings.GetString("NodeBlockScope"));
                        if (Visit(flow.Children, new Scope(), false, false) is { } body) return body;
                        break;
                    case FlowKind.Loop:
                    case FlowKind.FileLoop:
                        var local = new Scope(scope);
                        if (flow.Kind == FlowKind.FileLoop) local.Variables[flow.Name] = VariableKind.Scalar;
                        if (Visit(flow.Children, local, false, true) is { } loop) return loop;
                        break;
                    case FlowKind.If:
                        if (Visit(flow.Children, new Scope(scope), false, inLoop) is { } yes) return yes;
                        if (Visit(flow.ElseChildren, new Scope(scope), false, inLoop) is { } no) return no;
                        break;
                    case FlowKind.StartTimer:
                        scope.Timers.Add(flow.Name);
                        break;
                    case FlowKind.Elapsed when !scope.Timers.Contains(flow.Text):
                        return At(node, Strings.Format("NodeTimerMissing", flow.Text));
                    case FlowKind.Elapsed:
                    case FlowKind.Ocr:
                        scope.Variables[flow.Name] = VariableKind.Scalar;
                        break;
                    case FlowKind.SetVariable:
                        scope.Variables[flow.Name] = VariableKind.Expression;
                        break;
                }
            }
            return null;
        }

        error = Visit(profile.Actions, new Scope(), true, false) ?? string.Empty;
        if (error.Length != 0) return false;
        if (profile.Script == null && CyclicBlock(blocks) is { } cycle)
        {
            error = At(cycle, Strings.Format("NodeBlockCycle", cycle.Name));
            return false;
        }
        return true;
    }

    // Peel blocks with no incoming calls; a remainder contains a cycle.
    private static FlowAction? CyclicBlock(Dictionary<string, FlowAction> blocks)
    {
        if (blocks.Count == 0) return null;
        var edges = blocks.ToDictionary(pair => pair.Key, pair => MacroTree.EnabledNodes(pair.Value.Children)
            .OfType<FlowAction>().Where(c => c.Kind == FlowKind.CallBlock).Select(c => c.Name).ToList());
        var incoming = blocks.Keys.ToDictionary(name => name, _ => 0);
        foreach (var target in edges.Values.SelectMany(x => x)) incoming[target]++;
        var ready = new Queue<string>(incoming.Where(pair => pair.Value == 0).Select(pair => pair.Key));
        while (ready.TryDequeue(out var name))
            foreach (var target in edges[name])
                if (--incoming[target] == 0) ready.Enqueue(target);
        return blocks.Values.FirstOrDefault(block => incoming[block.Name] != 0);
    }

    private enum VariableKind { Match, Position, Scalar, Expression }
    private sealed class Scope(Scope? parent = null)
    {
        public bool HasCustomCode { get; set; } = parent?.HasCustomCode ?? false;
        public Dictionary<string, VariableKind> Variables { get; } = parent == null ? new() : new(parent.Variables);
        public HashSet<string> Timers { get; } = parent == null ? new() : new(parent.Timers);
    }

    private static readonly HashSet<string> Builtins = new(StringComparer.Ordinal)
    {
        "and", "or", "not", "true", "false", "nil", "math", "string", "table", "tonumber", "tostring",
        "type", "select", "pairs", "ipairs", "next", "assert", "error", "unpack", "rawget", "rawset",
        "rawequal", "rawlen", "_G", "_VERSION"
    };
    private static readonly HashSet<string> Reserved = new(StringComparer.Ordinal)
    {
        "break", "do", "else", "elseif", "end", "for", "function", "goto", "if", "in", "local",
        "repeat", "return", "then", "until", "while", "action", "wait", "move", "click", "key",
        "input", "log", "__blocks", "__n", "__i", "__line", "_ENV"
    };
    private static bool ValidName(string value) => !string.IsNullOrWhiteSpace(value) &&
        !Builtins.Contains(value) && !Reserved.Contains(value) && !char.IsDigit(value[0]) &&
        value.All(c => char.IsLetterOrDigit(c) || c == '_');

    // Only resolve identifiers here. The script compiler handles syntax errors.
    private static readonly Regex Tokens = new(
        """--[^\r\n]*|'(?:\\.|[^'\\])*'|"(?:\\.|[^"\\])*"|\[\[.*?\]\]|0[xX][a-fA-F\d]+|\d+(?:\.\d*)?(?:[Ee][+-]?\d+)?|[\p{L}_][\p{L}\d_]*|\.\.|\S""",
        RegexOptions.Singleline | RegexOptions.NonBacktracking);

    private static string? CheckReferences(string expression, Scope scope)
    {
        var previous = "";
        var owner = "";
        foreach (Match token in Tokens.Matches(expression))
        {
            var value = token.Value;
            if (char.IsLetter(value[0]) || value[0] == '_')
            {
                if (previous is "." or ":")
                {
                    if (scope.Variables.TryGetValue(owner, out var kind) && kind == VariableKind.Match &&
                        value is not ("found" or "count" or "position" or "score" or "x" or "y" or "matches"))
                        return Strings.Format("NodeVariableProperty", $"{owner}.{value}");
                }
                else if (!scope.HasCustomCode && !Builtins.Contains(value) && !scope.Variables.ContainsKey(value))
                    return Strings.Format("NodeVariableMissing", value);
            }
            owner = previous;
            previous = value;
        }
        return null;
    }
}
