using System.Runtime.CompilerServices;

namespace RateMyLandlord.Maui;

/// <summary>
/// Accessibility helpers for things that act like buttons but aren't Buttons (cards, pills, links).
///
/// A tap gesture alone works for touch and mouse, but keyboard users can't reach it and screen
/// readers may not announce it as something you can activate. <see cref="MakeActivatable{T}"/>
/// registers the action so that, on Windows, the element becomes a Tab stop that Enter/Space
/// activates (see MauiProgram), and gives it a spoken description and hint everywhere.
/// </summary>
public static class A11y
{
    private static readonly ConditionalWeakTable<View, Func<Task>> Actions = new();

    public static T MakeActivatable<T>(T view, Func<Task> action, string? description = null, string? hint = null) where T : View
    {
        var tap = new TapGestureRecognizer();
        tap.Tapped += async (_, _) => await action();
        view.GestureRecognizers.Add(tap);
        Actions.AddOrUpdate(view, action);

        if (description is not null)
            SemanticProperties.SetDescription(view, description);
        if (hint is not null)
            SemanticProperties.SetHint(view, hint);
        return view;
    }

    public static bool TryGetAction(View view, out Func<Task>? action) => Actions.TryGetValue(view, out action);
}
