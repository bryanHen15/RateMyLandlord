using Microsoft.Maui.Controls.Shapes;

namespace RateMyLandlord.Maui;

public partial class PropertyDetailPage : ContentPage
{
    private readonly LandlordProperty _property;

    public PropertyDetailPage(LandlordProperty property)
    {
        InitializeComponent();
        _property = property;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        RenderDetails();
    }

    private async void OnBackClicked(object? sender, EventArgs e) => await Navigation.PopAsync();

    private async void OnWriteReviewClicked(object? sender, EventArgs e) =>
        await Navigation.PushAsync(new AddReviewPage(_property));

    private void RenderDetails()
    {
        AddressLabel.Text = _property.PropertyAddress;
        LandlordLabel.Text = $"🏢  Managed by {_property.LandlordOrManager}";

        RenderSummary();
        RenderReviews();
        RenderOtherProperties();
    }

    private void RenderSummary()
    {
        var summary = _property.GetSummary();
        var color = RatingUi.ColorFor(summary.OverallAverage);

        ScoreLabel.Text = summary.ReviewCount == 0 ? "—" : RatingUi.Format(summary.OverallAverage);
        ScoreLabel.TextColor = color;
        VerdictLabel.Text = RatingUi.Verdict(summary.OverallAverage);
        VerdictLabel.TextColor = color;
        ReviewCountLabel.Text = summary.ReviewCount == 0 ? "No reviews yet" : $"out of 5 • {RatingUi.Plural(summary.ReviewCount, "review")}";

        BreakdownContainer.Children.Clear();
        if (summary.ReviewCount == 0)
        {
            TenancyMixLabel.Text = "Be the first renter to rate this property.";
            return;
        }

        var current = _property.Reviews.Count(r => r.TenancyStatus.StartsWith("Current", StringComparison.OrdinalIgnoreCase));
        var former = _property.Reviews.Count(r => r.TenancyStatus.StartsWith("Former", StringComparison.OrdinalIgnoreCase));
        var parts = new List<string>();
        if (current > 0) parts.Add($"{current} current");
        if (former > 0) parts.Add($"{former} former");
        TenancyMixLabel.Text = parts.Count == 0
            ? $"Based on {RatingUi.Plural(summary.ReviewCount, "tenant review")}"
            : $"Based on {string.Join(" and ", parts)} tenant{(current + former == 1 ? "" : "s")}" +
              (current + former < summary.ReviewCount ? $" (+{summary.ReviewCount - current - former} more)" : "");

        BreakdownContainer.Add(RatingUi.CategoryBar("🔧  Maintenance", summary.MaintenanceAvg));
        BreakdownContainer.Add(RatingUi.CategoryBar("💬  Communication", summary.CommunicationAvg));
        BreakdownContainer.Add(RatingUi.CategoryBar("🏠  Habitability", summary.HabitabilityAvg));
        BreakdownContainer.Add(RatingUi.CategoryBar("📄  Lease fairness", summary.LeaseFairnessAvg));
    }

    private void RenderReviews()
    {
        ReviewsContainer.Children.Clear();
        ReviewsHeader.Text = _property.Reviews.Count == 0 ? "Tenant reviews" : $"Tenant reviews ({_property.Reviews.Count})";

        if (_property.Reviews.Count == 0)
        {
            ReviewsContainer.Add(RatingUi.EmptyState(
                "📝", "No reviews yet",
                "Lived here? Your experience helps the next renter.",
                "Write the first review",
                () => Navigation.PushAsync(new AddReviewPage(_property))));
            return;
        }

        // Reviews saved before dates were tracked have no date; keep them at the end in original order.
        var ordered = _property.Reviews
            .Select((review, index) => (review, index))
            .OrderByDescending(x => x.review.SubmittedOn ?? DateTime.MinValue)
            .ThenByDescending(x => x.index);

        foreach (var (review, _) in ordered)
            ReviewsContainer.Add(BuildReviewCard(review));
    }

    private static View BuildReviewCard(TenantReview r)
    {
        var stack = new VerticalStackLayout { Spacing = 12 };

        // Header: avatar · tenancy + date · score badge
        var isCurrent = r.TenancyStatus.StartsWith("Current", StringComparison.OrdinalIgnoreCase);
        var isFormer = r.TenancyStatus.StartsWith("Former", StringComparison.OrdinalIgnoreCase);

        var avatar = new Border
        {
            WidthRequest = 42,
            HeightRequest = 42,
            StrokeThickness = 0,
            StrokeShape = new Ellipse(),
            VerticalOptions = LayoutOptions.Center,
            Content = new Label { Text = "👤", FontSize = 18, HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center }
        }.Themed(VisualElement.BackgroundColorProperty, "PrimaryTint", "PrimaryTintDark");

        var who = new VerticalStackLayout { Spacing = 4, VerticalOptions = LayoutOptions.Center };
        who.Add(isCurrent
            ? RatingUi.Pill("Current tenant", RatingUi.Good, "GoodTintLight", "GoodTintDark")
            : isFormer
                ? RatingUi.Pill("Former tenant", RatingUi.Res("Primary"), "PrimaryTint", "PrimaryTintDark")
                : RatingUi.Pill("Tenant", RatingUi.Res("MutedLight"), "InputLight", "InputDark"));

        var starsRow = new HorizontalStackLayout { Spacing = 8 };
        starsRow.Add(RatingUi.StarsLabel(r.OverallScore, 14));
        if (r.SubmittedOn is { } date)
            starsRow.Add(RatingUi.Muted(date.ToString("MMM d, yyyy"), 13));
        who.Add(starsRow);

        var header = new Grid
        {
            ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto)],
            ColumnSpacing = 14
        };
        header.Add(avatar, 0);
        header.Add(who, 1);
        header.Add(RatingUi.Badge(r.OverallScore, 46), 2);
        stack.Add(header);

        // Category scores as small chips
        var chips = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        foreach (var (name, score) in new[]
                 {
                     ("Maintenance", r.Maintenance), ("Communication", r.Communication),
                     ("Habitability", r.Habitability), ("Lease", r.LeaseFairness)
                 })
        {
            var chipText = new FormattedString();
            chipText.Spans.Add(new Span { Text = $"{name}  " });
            chipText.Spans.Add(new Span { Text = $"{score}", FontFamily = "OpenSansSemibold", TextColor = RatingUi.ColorFor(score) });
            chips.Add(new Border
            {
                StrokeThickness = 0,
                StrokeShape = new RoundRectangle { CornerRadius = 8 },
                Padding = new Thickness(10, 4),
                Margin = new Thickness(0, 0, 8, 6),
                Content = new Label { FormattedText = chipText, FontSize = 12 }
            }.Themed(VisualElement.BackgroundColorProperty, "InputLight", "InputDark"));
        }
        stack.Add(chips);

        if (!string.IsNullOrWhiteSpace(r.Pros))
            stack.Add(Callout("👍  What's good", r.Pros, RatingUi.Good, "GoodTintLight", "GoodTintDark"));

        if (!string.IsNullOrWhiteSpace(r.Cons))
            stack.Add(Callout("⚠️  Watch out for", r.Cons, RatingUi.Poor, "PoorTintLight", "PoorTintDark"));

        return RatingUi.Card(stack);
    }

    private static View Callout(string title, string body, Color accent, string bgLight, string bgDark)
    {
        var content = new VerticalStackLayout { Spacing = 4 };
        content.Add(new Label { Text = title, FontSize = 13, FontFamily = "OpenSansSemibold", TextColor = accent });
        content.Add(new Label { Text = body, FontSize = 15 });

        // Colored accent strip on the left
        var grid = new Grid { ColumnDefinitions = [new(new GridLength(4)), new(GridLength.Star)], ColumnSpacing = 12 };
        grid.Add(new BoxView { Color = accent, CornerRadius = 2 }, 0);
        grid.Add(content, 1);

        return new Border
        {
            StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = 12 },
            Padding = new Thickness(10, 12, 14, 12),
            Content = grid
        }.Themed(VisualElement.BackgroundColorProperty, bgLight, bgDark);
    }

    private void RenderOtherProperties()
    {
        OtherPropertiesContainer.Children.Clear();
        var others = PropertyStore.OtherPropertiesBy(_property);
        OtherPropertiesHeader.IsVisible = others.Count > 0;
        OtherPropertiesHeader.Text = $"More from {_property.LandlordOrManager}";

        foreach (var other in others)
        {
            var summary = other.GetSummary();
            var info = new VerticalStackLayout { Spacing = 2, VerticalOptions = LayoutOptions.Center };
            info.Add(new Label { Text = other.PropertyAddress, FontSize = 15, FontFamily = "OpenSansSemibold" });
            info.Add(RatingUi.Muted(summary.ReviewCount == 0 ? "No reviews yet" : RatingUi.Plural(summary.ReviewCount, "review"), 13));

            var row = new Grid { ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto)], ColumnSpacing = 14 };
            row.Add(RatingUi.Badge(summary.OverallAverage, 40), 0);
            row.Add(info, 1);
            row.Add(new Label { Text = "›", FontSize = 26, VerticalOptions = LayoutOptions.Center }
                .Themed(Label.TextColorProperty, "MutedLight", "MutedDark"), 2);

            var card = RatingUi.Card(row, new Thickness(14, 12));
            var tap = new TapGestureRecognizer();
            tap.Tapped += async (_, _) => await Navigation.PushAsync(new PropertyDetailPage(other));
            card.GestureRecognizers.Add(tap);
            OtherPropertiesContainer.Add(card);
        }
    }
}
