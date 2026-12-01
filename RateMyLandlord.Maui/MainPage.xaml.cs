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
            ResultsContainer.Add(BuildNoMatchesCard(query));
            return;
        }

        foreach (var prop in matches)
            ResultsContainer.Add(BuildCard(prop));
    }

    /// <summary>
    /// No reviews for this address yet. If it looks like a street address, offer to pull NYC public
    /// records so the renter still leaves with something useful.
    /// </summary>
    private View BuildNoMatchesCard(string query)
    {
        var looksLikeAddress = query.Length > 0 && char.IsDigit(query[0]);

        var stack = new VerticalStackLayout { Spacing = 10, Padding = new Thickness(10, 20) };
        stack.Add(new Label { Text = looksLikeAddress ? "🏛️" : "🔎", FontSize = 44, HorizontalOptions = LayoutOptions.Center });
        stack.Add(new Label
        {
            Text = "No tenant reviews for this address yet",
            FontSize = 18,
            FontFamily = "OpenSansSemibold",
            HorizontalOptions = LayoutOptions.Center
        });
        stack.Add(new Label
        {
            Text = looksLikeAddress
                ? "We can still check official NYC records: HPD violations, 311 complaints, and who's registered as the owner."
                : "Try searching a street address (e.g. \"1520 Sedgwick Ave, Bronx\") to see NYC public records, or add the property yourself.",
            Style = RatingUi.Style("Muted"),
            HorizontalTextAlignment = TextAlignment.Center,
            HorizontalOptions = LayoutOptions.Center,
            MaximumWidthRequest = 560
        });

        var buttons = new HorizontalStackLayout { Spacing = 10, HorizontalOptions = LayoutOptions.Center, Margin = new Thickness(0, 8, 0, 0) };
        var status = new HorizontalStackLayout { Spacing = 10, HorizontalOptions = LayoutOptions.Center, IsVisible = false };

        if (looksLikeAddress)
        {
            var lookup = new Button { Text = "🏛️  Check NYC public records", Style = RatingUi.Style("PrimaryButton") };
            lookup.Clicked += async (_, _) => await LookUpPublicRecordsAsync(query, buttons, status);
            buttons.Add(lookup);
        }

        var add = new Button
        {
            Text = "+ Add this property",
            Style = RatingUi.Style(looksLikeAddress ? "SecondaryButton" : "PrimaryButton")
        };
        add.Clicked += async (_, _) =>
        {
            AddReviewPage.PendingAddress = query;
            await Shell.Current.GoToAsync("//AddReviewPage");
        };
        buttons.Add(add);

        stack.Add(buttons);
        stack.Add(status);
        return RatingUi.Card(stack);
    }

    private async Task LookUpPublicRecordsAsync(string query, View buttons, HorizontalStackLayout status)
    {
        buttons.IsVisible = false;
        status.Children.Clear();
        status.Add(new ActivityIndicator { IsRunning = true, WidthRequest = 22, HeightRequest = 22, Color = RatingUi.Res("Primary") });
        status.Add(RatingUi.Muted("Searching NYC housing records… this can take a few seconds."));
        status.IsVisible = true;

        try
        {
            var report = await NycPublicRecords.GetReportAsync(query);
            if (report is null)
            {
                await DisplayAlertAsync("No NYC match",
                    "We couldn't match that to a New York City building. Check the street number and add the borough, " +
                    "e.g. \"89-14 Parsons Blvd, Queens\".", "OK");
                return;
            }

            // Reuse the listing if this building is already in the app under a slightly different spelling.
            var property = PropertyStore.FindByAddress(report.Building.Address)
                           ?? new LandlordProperty(report.Registration?.DisplayLandlord ?? "Landlord not registered", report.Building.Address);
            await Navigation.PushAsync(new PropertyDetailPage(property, report));
        }
        catch (Exception)
        {
            await DisplayAlertAsync("Couldn't reach NYC Open Data", "Check your internet connection and try again.", "OK");
        }
        finally
        {
            status.IsVisible = false;
            buttons.IsVisible = true;
        }
    }

    /// <summary>
    /// Small public-records line under each card, filled in when the (cached) lookup finishes:
    ///   "⚠️ 71 immediately hazardous · 33 hazardous HPD violations open"   (red / amber)
    ///   "17 minor HPD violations open"                                    (muted)
    ///   "✓ No open HPD violations"                                        (green)
    /// Non-NYC addresses and network errors just show nothing.
    /// </summary>
    private static View BuildViolationWarning(LandlordProperty prop)
    {
        var label = new Label { FontSize = 12, FontFamily = "OpenSansSemibold", VerticalOptions = LayoutOptions.Center };
        var pill = new Border
        {
            StrokeThickness = 0,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 8 },
            Padding = new Thickness(10, 3),
            Margin = new Thickness(0, 4, 0, 0),
            HorizontalOptions = LayoutOptions.Start,
            IsVisible = false,
            Content = label
        };

        void Show(OpenViolationCounts? counts)
        {
            if (counts is null)
                return;

            if (counts.C > 0 || counts.B > 0)
            {
                var parts = new List<string>();
                if (counts.C > 0) parts.Add($"{counts.C} immediately hazardous");
                if (counts.B > 0) parts.Add($"{counts.B} hazardous");
                label.Text = $"⚠️  {string.Join(" · ", parts)} HPD violation{(counts.B + counts.C == 1 ? "" : "s")} open";
                var severe = counts.C > 0;
                label.TextColor = severe ? RatingUi.Poor : RatingUi.Okay;
                pill.Themed(VisualElement.BackgroundColorProperty,
                    severe ? "PoorTintLight" : "OkayTintLight", severe ? "PoorTintDark" : "OkayTintDark");
            }
            else if (counts.A > 0)
            {
                label.Text = $"🏛️  {counts.A} minor HPD violation{(counts.A == 1 ? "" : "s")} open";
                label.Themed(Label.TextColorProperty, "MutedLight", "MutedDark");
                pill.Themed(VisualElement.BackgroundColorProperty, "InputLight", "InputDark");
            }
            else
            {
                label.Text = "✓  No open HPD violations";
                label.TextColor = RatingUi.Good;
                pill.Themed(VisualElement.BackgroundColorProperty, "GoodTintLight", "GoodTintDark");
            }
            pill.IsVisible = true;
        }

        var task = NycPublicRecords.GetOpenViolationsAsync(prop.PropertyAddress);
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

        return pill;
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
        info.Add(BuildViolationWarning(prop));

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
