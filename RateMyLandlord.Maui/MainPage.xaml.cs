namespace RateMyLandlord.Maui;

public partial class MainPage : ContentPage
{
    private static readonly string[] SortOptions = ["Top rated", "Lowest rated", "Most reviewed", "A–Z"];
    private readonly List<Button> _sortButtons = [];
    private int _sortIndex;

    public MainPage()
    {
        InitializeComponent();
        BuildSortChips();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        RenderProperties();
    }

    private void BuildSortChips()
    {
        for (int i = 0; i < SortOptions.Length; i++)
        {
            var index = i;
            var chip = new Button { Text = SortOptions[i] };
            chip.Clicked += (_, _) =>
            {
                _sortIndex = index;
                RenderProperties();
            };
            _sortButtons.Add(chip);
            SortChips.Add(chip);
        }
    }

    private void OnSearchTextChanged(object? sender, TextChangedEventArgs e) => RenderProperties();

    private void OnClearSearchClicked(object? sender, EventArgs e) => SearchEntry.Text = string.Empty;

    private IEnumerable<LandlordProperty> ApplySort(IEnumerable<LandlordProperty> items) => _sortIndex switch
    {
        // Unreviewed properties always sink to the bottom when sorting by rating.
        1 => items.OrderBy(p => p.Reviews.Count == 0).ThenBy(p => p.GetSummary().OverallAverage),
        2 => items.OrderByDescending(p => p.Reviews.Count),
        3 => items.OrderBy(p => p.PropertyAddress, StringComparer.OrdinalIgnoreCase),
        _ => items.OrderByDescending(p => p.GetSummary().OverallAverage).ThenByDescending(p => p.Reviews.Count)
    };

    private void RenderProperties()
    {
        for (int i = 0; i < _sortButtons.Count; i++)
            _sortButtons[i].Style = RatingUi.Style(i == _sortIndex ? "ChipSelected" : "Chip");

        var query = SearchEntry.Text?.Trim() ?? "";
        ClearButton.IsVisible = query.Length > 0;

        var all = PropertyStore.Properties;
        StatsLabel.Text = $"{all.Count} propert{(all.Count == 1 ? "y" : "ies")}  •  " +
                          $"{RatingUi.Plural(all.Sum(p => p.Reviews.Count), "review")} from renters";

        var matches = ApplySort(PropertyStore.Search(query)).ToList();
        ResultCountLabel.Text = query.Length == 0
            ? "All properties"
            : $"{matches.Count} result{(matches.Count == 1 ? "" : "s")} for “{query}”";

        ResultsContainer.Children.Clear();

        if (matches.Count == 0)
        {
            ResultsContainer.Add(RatingUi.EmptyState(
                "🔎",
                "No matching properties",
                "Nobody has reviewed this address yet. Add it and be the first!",
                "+ Add this property",
                async () =>
                {
                    AddReviewPage.PendingAddress = query;
                    await Shell.Current.GoToAsync("//AddReviewPage");
                }));
            return;
        }

        foreach (var prop in matches)
            ResultsContainer.Add(BuildCard(prop));
    }

    private View BuildCard(LandlordProperty prop)
    {
        var summary = prop.GetSummary();

        var info = new VerticalStackLayout { Spacing = 4, VerticalOptions = LayoutOptions.Center };
        info.Add(new Label { Text = prop.PropertyAddress, FontSize = 17, FontFamily = "OpenSansSemibold", LineBreakMode = LineBreakMode.TailTruncation });
        info.Add(RatingUi.Muted($"🏢  {prop.LandlordOrManager}"));

        var ratingRow = new HorizontalStackLayout { Spacing = 8 };
        if (summary.ReviewCount == 0)
        {
            ratingRow.Add(RatingUi.Muted("No reviews yet. Be the first!", 13));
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
        info.Add(ratingRow);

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

        var card = RatingUi.Card(grid, new Thickness(18, 16));

        var tap = new TapGestureRecognizer();
        tap.Tapped += async (_, _) => await Navigation.PushAsync(new PropertyDetailPage(prop));
        card.GestureRecognizers.Add(tap);

        // Highlight on hover (desktop) so the card feels clickable.
        var hover = new PointerGestureRecognizer();
        hover.PointerEntered += (_, _) => card.ThemedBrush(Border.StrokeProperty, "Primary", "PrimaryDark");
        hover.PointerExited += (_, _) => card.ThemedBrush(Border.StrokeProperty, "BorderLight", "BorderDark");
        card.GestureRecognizers.Add(hover);

        return card;
    }
}
