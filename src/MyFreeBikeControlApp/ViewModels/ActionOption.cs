using MyFreeBikeControlApp.Obc;

namespace MyFreeBikeControlApp.ViewModels;

/// <summary>A selectable OBC action for the mapping dropdown (US-203).</summary>
public sealed class ActionOption
{
    public ObcAction Action { get; }
    public string DisplayName { get; }
    public string Category { get; }

    public ActionOption(ObcAction action)
    {
        Action = action;
        DisplayName = action.DisplayName();
        Category = action.Category();
    }

    /// <summary>The full, ordered set of options shown in every action dropdown.</summary>
    public static IReadOnlyList<ActionOption> All { get; } =
        ObcActions.Selectable.Select(a => new ActionOption(a)).ToArray();

    public static ActionOption For(ObcAction action)
        => All.FirstOrDefault(o => o.Action == action) ?? All[0];

    public override string ToString() => DisplayName;
}
