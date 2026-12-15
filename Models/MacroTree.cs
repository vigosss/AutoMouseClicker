namespace Ming_AutoClicker.Models;

public static class MacroTree
{
    /// <summary>Stable pre-order for script bindings, including disabled nodes and both branches.</summary>
    public static IEnumerable<MacroAction> Flatten(IEnumerable<MacroAction> actions) =>
        Traverse(actions, enabledOnly: false);

    public static IEnumerable<MacroAction> EnabledNodes(IEnumerable<MacroAction> actions) =>
        Traverse(actions, enabledOnly: true);

    private static IEnumerable<MacroAction> Traverse(IEnumerable<MacroAction> actions, bool enabledOnly)
    {
        var pending = new Stack<MacroAction>(actions.Reverse());
        while (pending.TryPop(out var node))
        {
            if (enabledOnly && !node.Enabled) continue;
            yield return node;
            for (var i = node.ElseChildren.Count - 1; i >= 0; i--) pending.Push(node.ElseChildren[i]);
            for (var i = node.Children.Count - 1; i >= 0; i--) pending.Push(node.Children[i]);
        }
    }

    public static void RenewIds(MacroAction node)
    {
        foreach (var item in Flatten([node])) item.Id = Guid.NewGuid().ToString();
    }
}
