using Microsoft.Maui.Controls.Shapes;

namespace RateMyLandlord.Maui;

/// <summary>Property summary cards shared by the search page and landlord pages.</summary>
public static class PropertyCards
{
    /// <summary>
    /// Makes a card tappable (touch, mouse, and Enter/Space when focused with Tab) and highlights its
    /// border on hover so it feels clickable. <paramref name="description"/> is what screen readers say.
    /// </summary>
    public static Border MakeClickable(Border card, Func<Task> onTap, string? description = null, string hint = "Opens details")
    {
        A11y.MakeActivatable(card, onTap, description, hint);

        var hover = new PointerGestureRecognizer();
        hover.PointerEntered += (_, _) => card.ThemedBrush(Border.StrokeProperty, "Primary", "PrimaryDark");
        hover.PointerExited += (_, _) => card.ThemedBrush(Border.StrokeProperty, "BorderLight", "BorderDark");
        card.GestureRecognizers.Add(hover);
        return card;
    }

    public static View Build(LandlordProperty prop, INavigation navigation, bool showLandlord = true)
    {
        var summary = prop.GetSummary();

        var info = new VerticalStackLayout { Spacing = 4, VerticalOptions = LayoutOptions.Center };
        info.Add(new Label { Text = prop.PropertyAddress, FontSize = 17, FontFamily = "OpenSansSemibold", LineBreakMode = LineBreakMode.TailTruncation });
        if (showLandlord)
            info.Add(RatingUi.Muted($"🏢  {prop.LandlordOrManager}"));

        var ratingRow = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap, AlignItems = Microsoft.Maui.Layouts.FlexAlignItems.Center };
        if (summary.ReviewCount == 0)
        {
            ratingRow.Add(RatingUi.Muted("No reviews yet. Be the first!", 13));
        }
        else if (!summary.HasScore)
        {
            ratingRow.Add(RatingUi.Muted(
                $"{RatingUi.Plural(summary.ReviewCount, "review")} · score after {RatingSummary.MinReviewsForScore}", 13));
        }
        else
        {
            ratingRow.Add(RatingUi.StarsLabel(summary.OverallAverage, 15));
            ratingRow.Add(new Label
            {
                Text = RatingUi.Verdict(summary.OverallAverage),
                FontSize = 13,
                FontFamily = "OpenSansSemibold",
                TextColor = RatingUi.ColorFor(summary.OverallAverage),
                VerticalOptions = LayoutOptions.Center
            });
            ratingRow.Add(RatingUi.Muted($"•  {RatingUi.Plural(summary.ReviewCount, "review")}", 13));
            if (summary.WouldRentAgainShare is { } share)
                ratingRow.Add(RatingUi.Muted($"•  {share:P0} would rent again", 13));
            if (summary.VerifiedCount > 0)
                ratingRow.Add(new Label
                {
                    Text = $"✓ {summary.VerifiedCount} verified",
                    FontSize = 13,
                    FontFamily = "OpenSansSemibold",
                    TextColor = RatingUi.Good,
                    VerticalOptions = LayoutOptions.Center
                });
        }
        // Wraps on narrow phones instead of running off the card.
        foreach (var part in ratingRow.Children.OfType<View>())
            part.Margin = new Thickness(0, 0, 8, 2);
        info.Add(ratingRow);
        info.Add(ViolationWarning(prop));

        var grid = new Grid
        {
            ColumnDefinitions =
            [
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto)
            ],
            ColumnSpacing = 18
        };
        grid.Add(RatingUi.Badge(summary.OverallAverage, 58), 0);
        grid.Add(info, 1);
        grid.Add(new Label { Text = "›", FontSize = 30, VerticalOptions = LayoutOptions.Center }
            .Themed(Label.TextColorProperty, "MutedLight", "MutedDark"), 2);

        var spoken = $"{prop.PropertyAddress}. " +
                     (showLandlord ? $"Managed by {prop.LandlordOrManager}. " : "") +
                     RatingUi.Spoken(summary.OverallAverage, summary.ReviewCount) + "." +
                     (UserLists.IsSaved(prop.PropertyAddress) ? " Saved." : "");
        return MakeClickable(RatingUi.Card(grid, new Thickness(18, 16)),
            () => navigation.PushAsync(new PropertyDetailPage(prop)), spoken, "Opens building details");
    }

    /// <summary>Pill describing open HPD violations, e.g. "⚠️ 71 immediately hazardous · 33 hazardous HPD violations open".</summary>
    public static Border ViolationPill(int a, int b, int c, int orders = 0)
    {
        var label = new Label { FontSize = 12, FontFamily = "OpenSansSemibold", VerticalOptions = LayoutOptions.Center };
        var pill = new Border
        {
            StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = 8 },
            Padding = new Thickness(10, 3),
            HorizontalOptions = LayoutOptions.Start,
            Content = label
        };

        if (c > 0 || b > 0)
        {
            var parts = new List<string>();
            if (c > 0) parts.Add($"{c:N0} immediately hazardous");
            if (b > 0) parts.Add($"{b:N0} hazardous");
            label.Text = $"⚠️  {string.Join(" · ", parts)} HPD violation{(b + c == 1 ? "" : "s")} open";
            var severe = c > 0;
            label.TextColor = severe ? RatingUi.Poor : RatingUi.Okay;
            pill.Themed(VisualElement.BackgroundColorProperty,
                severe ? "PoorTintLight" : "OkayTintLight", severe ? "PoorTintDark" : "OkayTintDark");
        }
        else if (orders > 0)
        {
            label.Text = a > 0
                ? $"🏛️  {a} minor HPD violation{(a == 1 ? "" : "s")} and a city order or notice open"
                : $"🏛️  {orders} HPD order{(orders == 1 ? "" : "s")} or notice{(orders == 1 ? "" : "s")} open";
            label.Themed(Label.TextColorProperty, "MutedLight", "MutedDark");
            pill.Themed(VisualElement.BackgroundColorProperty, "InputLight", "InputDark");
        }
        else if (a > 0)
        {
            label.Text = $"🏛️  {a:N0} minor HPD violation{(a == 1 ? "" : "s")} open";
            label.Themed(Label.TextColorProperty, "MutedLight", "MutedDark");
            pill.Themed(VisualElement.BackgroundColorProperty, "InputLight", "InputDark");
        }
        else
        {
            label.Text = "✓  No open HPD violations";
            label.TextColor = RatingUi.Good;
            pill.Themed(VisualElement.BackgroundColorProperty, "GoodTintLight", "GoodTintDark");
        }
        return pill;
    }

    /// <summary>
    /// Public-records line under a card, filled in when the (cached) lookup finishes.
    /// Non-NYC addresses and network errors just show nothing.
    /// </summary>
    private static View ViolationWarning(LandlordProperty prop)
    {
        var host = new ContentView { IsVisible = false, Margin = new Thickness(0, 4, 0, 0) };

        void Show(OpenViolationCounts? counts)
        {
            if (counts is null)
                return;
            host.Content = ViolationPill(counts.A, counts.B, counts.C, counts.Orders);
            host.IsVisible = true;
        }

        var task = PublicRecordLookup.GetOpenViolationsAsync(prop.PropertyAddress);
        if (task.IsCompletedSuccessfully)
        {
            Show(task.Result); // cached: no flicker when re-rendering on each keystroke
        }
        else
        {
            _ = task.ContinueWith(t =>
            {
                if (t.IsCompletedSuccessfully)
                    MainThread.BeginInvokeOnMainThread(() => Show(t.Result));
            }, TaskScheduler.Default);
        }

        return host;
    }
}
