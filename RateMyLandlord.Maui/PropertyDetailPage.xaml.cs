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

    private async void OnWriteReviewClicked(object? sender, EventArgs e) =>
        await Navigation.PushAsync(new AddReviewPage(_property));

    private void RenderDetails()
    {
        AddressLabel.Text = _property.PropertyAddress;
        LandlordLabel.Text = $"Landlord / Management: {_property.LandlordOrManager}";

        RenderSummary();
        RenderReviews();
        RenderOtherProperties();
    }

    private void RenderSummary()
    {
        var summary = _property.GetSummary();
        OverallBadgeHost.Content = RatingUi.Badge(summary.OverallAverage, 28);
        BreakdownContainer.Children.Clear();

        if (summary.ReviewCount == 0)
        {
            OverallScoreLabel.Text = "No reviews yet";
            TenancyMixLabel.Text = "Be the first renter to rate this property.";
            return;
        }

        OverallScoreLabel.Text =
            $"{RatingUi.Stars(summary.OverallAverage)}  {RatingUi.Format(summary.OverallAverage)} / 5.0  " +
            $"({summary.ReviewCount} review{(summary.ReviewCount == 1 ? "" : "s")})";

        var current = _property.Reviews.Count(r => r.TenancyStatus.StartsWith("Current", StringComparison.OrdinalIgnoreCase));
        var former = _property.Reviews.Count(r => r.TenancyStatus.StartsWith("Former", StringComparison.OrdinalIgnoreCase));
        TenancyMixLabel.Text = $"From {current} current and {former} former tenant{(former == 1 ? "" : "s")}";

        BreakdownContainer.Add(RatingUi.CategoryBar("Maintenance", summary.MaintenanceAvg));
        BreakdownContainer.Add(RatingUi.CategoryBar("Communication", summary.CommunicationAvg));
        BreakdownContainer.Add(RatingUi.CategoryBar("Habitability", summary.HabitabilityAvg));
        BreakdownContainer.Add(RatingUi.CategoryBar("Lease Fairness", summary.LeaseFairnessAvg));
    }

    private void RenderReviews()
    {
        ReviewsContainer.Children.Clear();
        if (_property.Reviews.Count == 0)
        {
            ReviewsContainer.Add(new Border
            {
                Padding = 18,
                StrokeThickness = 1,
                Stroke = Colors.Gray,
                Content = new Label { Text = "No tenant reviews submitted yet.", FontSize = 16 }
            });
            return;
        }

        // Reviews saved before dates were tracked have no date; keep them at the end in original order.
        var ordered = _property.Reviews
            .Select((review, index) => (review, index))
            .OrderByDescending(x => x.review.SubmittedOn ?? DateTime.MinValue)
            .ThenByDescending(x => x.index);

        foreach (var (r, _) in ordered)
        {
            var stack = new VerticalStackLayout { Spacing = 8 };

            var header = new Grid { ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star)], ColumnSpacing = 12 };
            header.Add(RatingUi.Badge(r.OverallScore), 0);
            var meta = new List<string>();
            if (!string.IsNullOrWhiteSpace(r.TenancyStatus) && r.TenancyStatus != "Unspecified")
                meta.Add(r.TenancyStatus);
            if (r.SubmittedOn is { } date)
                meta.Add(date.ToString("MMM d, yyyy"));
            header.Add(new Label
            {
                Text = meta.Count > 0 ? string.Join("  •  ", meta) : "Tenant review",
                FontSize = 16,
                FontAttributes = FontAttributes.Bold,
                VerticalOptions = LayoutOptions.Center
            }, 1);
            stack.Add(header);

            stack.Add(new Label
            {
                Text = $"Maint: {r.Maintenance}/5  |  Comm: {r.Communication}/5  |  Habit: {r.Habitability}/5  |  Lease: {r.LeaseFairness}/5",
                FontSize = 15,
                Opacity = 0.85
            });

            if (!string.IsNullOrWhiteSpace(r.Pros))
                stack.Add(new Label { Text = $"👍 Pros: {r.Pros}", FontSize = 16 });

            if (!string.IsNullOrWhiteSpace(r.Cons))
                stack.Add(new Label { Text = $"⚠️ Watch out: {r.Cons}", FontSize = 16 });

            ReviewsContainer.Add(new Border
            {
                Padding = 18,
                StrokeThickness = 1.5,
                Stroke = Colors.SlateGray,
                Content = stack
            });
        }
    }

    private void RenderOtherProperties()
    {
        OtherPropertiesContainer.Children.Clear();
        var others = PropertyStore.OtherPropertiesBy(_property);
        OtherPropertiesHeader.IsVisible = others.Count > 0;
        OtherPropertiesHeader.Text = $"Other Properties by {_property.LandlordOrManager}";

        foreach (var other in others)
        {
            var summary = other.GetSummary();
            var row = new Grid { ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star)], ColumnSpacing = 12 };
            row.Add(RatingUi.Badge(summary.OverallAverage, 16), 0);
            row.Add(new Label
            {
                Text = $"{other.PropertyAddress}  ({summary.ReviewCount} review{(summary.ReviewCount == 1 ? "" : "s")})",
                FontSize = 16,
                VerticalOptions = LayoutOptions.Center
            }, 1);

            var card = new Border { Padding = 12, StrokeThickness = 1, Stroke = Colors.Gray, Content = row };
            var tap = new TapGestureRecognizer();
            tap.Tapped += async (_, _) => await Navigation.PushAsync(new PropertyDetailPage(other));
            card.GestureRecognizers.Add(tap);
            OtherPropertiesContainer.Add(card);
        }
    }
}
