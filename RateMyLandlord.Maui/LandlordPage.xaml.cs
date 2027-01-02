using Microsoft.Maui.Controls.Shapes;

namespace RateMyLandlord.Maui;

/// <summary>
/// Everything we know about one landlord / management company:
///   • combined tenant ratings across all their properties in the app
///   • their NYC portfolio from HPD registrations, with open violations per building
/// </summary>
public partial class LandlordPage : ContentPage
{
    private const int PageSize = 15;

    private readonly string _name;
    private readonly HashSet<string> _selectedNames = new(StringComparer.OrdinalIgnoreCase);
    private List<RegisteredName> _suggestions = [];
    private LandlordPortfolio? _portfolio;
    private string? _boroughFilter;
    private int _shown = PageSize;
    private bool _loaded;

    /// <param name="name">Landlord name as shown in the app.</param>
    /// <param name="registeredNames">HPD registration names known to belong to this landlord (pre-selected).</param>
    public LandlordPage(string name, IEnumerable<string>? registeredNames = null)
    {
        InitializeComponent();
        SizeChanged += (_, _) => RatingUi.StackWhenNarrow(HeroGrid, ScoreCard, Width);
        _name = name.Trim();
        foreach (var n in registeredNames ?? [])
            _selectedNames.Add(n.ToUpperInvariant());

        NameLabel.Text = _name;
        RenderTenantSide();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        RenderTenantSide(); // reviews may have been added on a building page
        if (!_loaded)
        {
            _loaded = true;
            _ = LoadPortfolioAsync(findNames: true);
        }
    }

    private async void OnBackClicked(object? sender, EventArgs e) => await Navigation.PopAsync();

    // ======================= Tenant reviews =======================

    /// <summary>Properties in the app run by this landlord: by name, or because the address is in their HPD portfolio.</summary>
    private List<LandlordProperty> ListedProperties()
    {
        var names = new List<string> { _name };
        names.AddRange(_selectedNames);
        var byName = PropertyStore.PropertiesByLandlord(names);

        var byAddress = _portfolio?.Buildings
            .Select(b => PropertyStore.FindByAddress(b.Address))
            .OfType<LandlordProperty>() ?? [];

        return byName.Concat(byAddress).Distinct().ToList();
    }

    private void RenderTenantSide()
    {
        var listed = ListedProperties();
        var combined = new LandlordProperty(_name, "") { Reviews = listed.SelectMany(p => p.Reviews).ToList() };
        var summary = combined.GetSummary();

        // Hero score card
        ScoreLabel.Text = summary.HasScore ? RatingUi.Format(summary.OverallAverage) : "—";
        ScoreLabel.TextColor = RatingUi.ColorFor(summary.OverallAverage);
        VerdictLabel.Text = RatingUi.Verdict(summary.OverallAverage);
        VerdictLabel.TextColor = RatingUi.ColorFor(summary.OverallAverage);
        var reviewedCount = listed.Count(p => p.Reviews.Count > 0);
        ScoreCaptionLabel.Text = summary.ReviewCount == 0
            ? "No tenant reviews yet"
            : summary.HasScore
            ? $"{RatingUi.Plural(summary.ReviewCount, "review")} · {reviewedCount} propert{(reviewedCount == 1 ? "y" : "ies")}"
            : $"{RatingUi.Plural(summary.ReviewCount, "review")} · score after {RatingSummary.MinReviewsForScore}";

        // "What tenants say" card
        TenantContainer.Children.Clear();
        var header = new VerticalStackLayout { Spacing = 2 };
        header.Add(new Label { Text = "💬  What tenants say", Style = RatingUi.Style("SectionTitle") });
        TenantContainer.Add(header);

        if (summary.ReviewCount == 0)
        {
            header.Add(RatingUi.Muted("No reviews for this landlord yet.", 13));
            TenantContainer.Add(RatingUi.Muted(
                "Rented from them? Find your building in the list below and be the first to leave a review. " +
                "Until then, the NYC records below show how their buildings are maintained.", 14));
        }
        else
        {
            var reviewed = listed.Count(p => p.Reviews.Count > 0);
            var sub = $"Combined from {RatingUi.Plural(summary.ReviewCount, "review")} across {reviewed} propert{(reviewed == 1 ? "y" : "ies")}";
            if (summary.HasScore && summary.VerifiedCount > 0)
                sub += $"  ·  ✓ {summary.VerifiedCount} verified (count double)";
            header.Add(RatingUi.Muted(sub, 13));

            if (summary.HasScore)
            {
                TenantContainer.Add(RatingUi.CategoryBar("🔧  Maintenance", summary.MaintenanceAvg));
                TenantContainer.Add(RatingUi.CategoryBar("💬  Communication", summary.CommunicationAvg));
                TenantContainer.Add(RatingUi.CategoryBar("🏠  Habitability", summary.HabitabilityAvg));
                TenantContainer.Add(RatingUi.CategoryBar("📄  Lease fairness", summary.LeaseFairnessAvg));
            }

            // Most recent "watch out" from any of their buildings
            var latestCon = listed
                .SelectMany(p => p.Reviews.Select(r => (p, r)))
                .Where(x => !string.IsNullOrWhiteSpace(x.r.Cons))
                .OrderByDescending(x => x.r.IsVerified)
                .ThenByDescending(x => x.r.SubmittedOn ?? DateTime.MinValue)
                .FirstOrDefault();
            if (latestCon.r is not null)
            {
                var who = latestCon.r.TenancyStatus is "" or "Unspecified" ? "Tenant" : latestCon.r.TenancyStatus;
                if (latestCon.r.IsVerified) who = "✓ Verified " + who.ToLowerInvariant();
                TenantContainer.Add(new Label { Text = "Latest watch-out", FontSize = 13, FontFamily = "OpenSansSemibold" });
                TenantContainer.Add(Quote($"“{latestCon.r.Cons}”", $"{who} at {latestCon.p.PropertyAddress}",
                    RatingUi.Poor, "PoorTintLight", "PoorTintDark"));
            }
        }

        // Listed properties
        ListedContainer.Children.Clear();
        ListedHeader.IsVisible = listed.Count > 0;
        ListedHeader.Text = $"On Building Rater ({listed.Count})";
        foreach (var p in listed.OrderByDescending(p => p.Reviews.Count))
            ListedContainer.Add(PropertyCards.Build(p, Navigation, showLandlord: false));

        RenderHeroStats();
    }

    private static View Quote(string text, string attribution, Color accent, string bgLight, string bgDark)
    {
        var content = new VerticalStackLayout { Spacing = 4 };
        content.Add(new Label { Text = text, FontSize = 15, FontAttributes = FontAttributes.Italic });
        content.Add(RatingUi.Muted($"— {attribution}", 12));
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

    private void RenderHeroStats()
    {
        HeroStats.Children.Clear();
        var listed = ListedProperties();
        if (_portfolio is { Buildings.Count: > 0 } p)
        {
            HeroStats.Add(HeroPill($"🏢  {p.Buildings.Count:N0} NYC building{(p.Buildings.Count == 1 ? "" : "s")}"));
            HeroStats.Add(HeroPill(p.BuildingsWithHazards == 0
                ? "✓  No open hazardous violations"
                : $"⚠️  {p.BuildingsWithHazards:N0} with open hazards"));
        }
        HeroStats.Add(HeroPill(listed.Count == 0 ? "⭐  Not reviewed yet" : $"⭐  {listed.Count} on Building Rater"));
    }

    private static View HeroPill(string text) => new Border
    {
        StrokeThickness = 1,
        StrokeShape = new RoundRectangle { CornerRadius = 12 },
        Padding = new Thickness(12, 5),
        Margin = new Thickness(0, 0, 8, 8),
        Content = new Label { Text = text, FontSize = 13 }
    }
    .Themed(VisualElement.BackgroundColorProperty, "SurfaceLight", "SurfaceDark")
    .ThemedBrush(Border.StrokeProperty, "BorderLight", "BorderDark");

    // ======================= NYC portfolio =======================

    private View PortfolioHeader()
    {
        var stack = new VerticalStackLayout { Spacing = 2 };
        stack.Add(new Label { Text = "🏛️  NYC portfolio", Style = RatingUi.Style("SectionTitle") });
        stack.Add(RatingUi.Muted("Buildings registered with HPD under this name, with their open violations", 13));
        return stack;
    }

    private void ShowPortfolioLoading(string message)
    {
        PortfolioContainer.Children.Clear();
        PortfolioContainer.Add(PortfolioHeader());
        var loading = new HorizontalStackLayout { Spacing = 12 };
        loading.Add(new ActivityIndicator { IsRunning = true, WidthRequest = 22, HeightRequest = 22, Color = RatingUi.Brand });
        loading.Add(RatingUi.Muted(message));
        PortfolioContainer.Add(loading);
    }

    private async Task LoadPortfolioAsync(bool findNames)
    {
        try
        {
            if (findNames)
            {
                ShowPortfolioLoading("Searching NYC landlord registrations…");
                _suggestions = await LandlordRecords.FindRegisteredNamesAsync(_name);

                // Auto-include registered names that are the same as this landlord's name (ignoring case/punctuation).
                var key = LandlordRecords.NormalizeName(_name);
                foreach (var s in _suggestions.Where(s => LandlordRecords.NormalizeName(s.Name) == key))
                    _selectedNames.Add(s.Name);
            }

            if (_selectedNames.Count == 0)
            {
                _portfolio = null;
                RenderPortfolio();
                return;
            }

            ShowPortfolioLoading($"Loading buildings and violations… large portfolios can take ~10 seconds.");
            _portfolio = await LandlordRecords.GetPortfolioAsync(_selectedNames);
            _shown = PageSize;
            RenderPortfolio();
            RenderTenantSide(); // portfolio addresses may match more listed properties
        }
        catch (Exception)
        {
            PortfolioContainer.Children.Clear();
            PortfolioContainer.Add(PortfolioHeader());
            PortfolioContainer.Add(RatingUi.Muted("Couldn't reach NYC Open Data. Check your internet connection."));
            var retry = new Button { Text = "Try again", Style = RatingUi.Style("SecondaryButton"), HorizontalOptions = LayoutOptions.Start };
            retry.Clicked += async (_, _) => await LoadPortfolioAsync(findNames: _suggestions.Count == 0);
            PortfolioContainer.Add(retry);
        }
    }

    private void RenderPortfolio()
    {
        PortfolioContainer.Children.Clear();
        PortfolioContainer.Add(PortfolioHeader());
        PortfolioContainer.Add(NameChips());

        if (_selectedNames.Count == 0)
        {
            PortfolioContainer.Add(RatingUi.Muted(_suggestions.Count > 0
                ? "We didn't find an exact match. If one of the names above is the same company, tap it to load its buildings."
                : $"We couldn't find “{_name}” in NYC's landlord registrations. Registration is required for buildings with " +
                  "3 or more apartments, so small landlords and 1–2 family homes often don't appear.", 14));
            return;
        }

        if (_portfolio is not { } p)
            return;

        if (p.Buildings.Count == 0)
        {
            PortfolioContainer.Add(RatingUi.Muted("No currently registered buildings found under the selected names.", 14));
            return;
        }

        // Headline numbers
        PortfolioContainer.Add(RatingUi.TileGrid(
        [
            StatTile($"{p.Buildings.Count:N0}", "Registered buildings", RatingUi.Res(RatingUi.IsDark ? "PrimaryDark" : "Primary")),
            StatTile($"{p.OpenC:N0}", "Open: immediately hazardous", p.OpenC > 0 ? RatingUi.Poor : RatingUi.Good),
            StatTile($"{p.OpenB:N0}", "Open: hazardous", p.OpenB > 0 ? RatingUi.Okay : RatingUi.Good),
            StatTile(p.HazardousPerBuilding.ToString("0.0"), "Hazardous per building (avg)",
                p.HazardousPerBuilding >= 5 ? RatingUi.Poor : p.HazardousPerBuilding >= 1 ? RatingUi.Okay : RatingUi.Good)
        ]));

        PortfolioContainer.Add(HealthBar(p));

        // Borough filter
        var boroughs = p.Buildings.GroupBy(b => b.Borough).Where(g => g.Key.Length > 0)
            .OrderByDescending(g => g.Count()).ToList();
        if (boroughs.Count > 1)
        {
            var chips = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
            chips.Add(FilterChip($"All  {p.Buildings.Count:N0}", null));
            foreach (var g in boroughs)
                chips.Add(FilterChip($"{g.Key}  {g.Count():N0}", g.Key));
            PortfolioContainer.Add(chips);
        }

        // Building list, worst first
        var filtered = p.Buildings.Where(b => _boroughFilter is null || b.Borough == _boroughFilter).ToList();
        PortfolioContainer.Add(new Label
        {
            Text = $"Buildings, most open hazardous violations first",
            FontSize = 13,
            FontFamily = "OpenSansSemibold"
        });

        var list = new VerticalStackLayout { Spacing = 8 };
        foreach (var b in filtered.Take(_shown))
            list.Add(BuildingRow(b));
        PortfolioContainer.Add(list);

        if (filtered.Count > _shown)
        {
            var more = new Button
            {
                Text = $"Show more  ({filtered.Count - _shown:N0} left)",
                Style = RatingUi.Style("SecondaryButton"),
                HorizontalOptions = LayoutOptions.Center
            };
            more.Clicked += (_, _) =>
            {
                _shown += PageSize * 2;
                RenderPortfolio();
            };
            PortfolioContainer.Add(more);
        }

        var note = "Source: HPD Registrations & Violations via NYC Open Data. Names are matched exactly (ignoring case); " +
                   "registrations with typos are listed above as similar names you can add. Name counts are registrations; " +
                   "the building list leaves out those that ran out over a year ago, so its total can be lower.";
        if (p.Truncated)
            note = "Showing the first 1,000 buildings. " + note;
        PortfolioContainer.Add(RatingUi.Muted(note, 11));
    }

    /// <summary>Selected registered names (✓) plus similar names that can be added (+).</summary>
    private View NameChips()
    {
        var stack = new VerticalStackLayout { Spacing = 6 };
        if (_suggestions.Count == 0 && _selectedNames.Count == 0)
            return stack;

        stack.Add(new Label { Text = "Registered as", FontSize = 13, FontFamily = "OpenSansSemibold" });
        var chips = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };

        var all = _suggestions.ToList();
        foreach (var selected in _selectedNames.Where(n => all.All(s => !s.Name.Equals(n, StringComparison.OrdinalIgnoreCase))))
            all.Insert(0, new RegisteredName(selected, 0));

        foreach (var s in all.OrderByDescending(s => _selectedNames.Contains(s.Name)).ThenByDescending(s => s.Buildings))
        {
            var isSelected = _selectedNames.Contains(s.Name);
            var count = s.Buildings > 0 ? $"  ·  {s.Buildings:N0}" : "";
            var chip = new Button
            {
                Text = $"{(isSelected ? "✓" : "+")}  {s.DisplayName}{count}",
                Margin = new Thickness(0, 0, 8, 8)
            }.SetChip(isSelected);
            chip.Clicked += async (_, _) =>
            {
                if (!_selectedNames.Remove(s.Name))
                    _selectedNames.Add(s.Name);
                _boroughFilter = null;
                await LoadPortfolioAsync(findNames: false);
            };
            chips.Add(chip);
        }
        stack.Add(chips);

        // Nudge when a bigger registration under a similar name isn't included (e.g. searched "Douglas Elliman",
        // but most buildings are registered as "Douglas Elliman Property Management").
        var biggestUnselected = all.Where(s => !_selectedNames.Contains(s.Name)).MaxBy(s => s.Buildings);
        var selectedTotal = all.Where(s => _selectedNames.Contains(s.Name)).Sum(s => s.Buildings);
        if (_selectedNames.Count > 0 && biggestUnselected is not null && biggestUnselected.Buildings > selectedTotal)
        {
            var include = new Button
            {
                Text = $"💡  Same company? Add “{biggestUnselected.DisplayName}” ({biggestUnselected.Buildings:N0} registrations)",
                Style = RatingUi.Style("SecondaryButton"),
                LineBreakMode = LineBreakMode.WordWrap,
                HorizontalOptions = LayoutOptions.Start
            };
            include.Clicked += async (_, _) =>
            {
                _selectedNames.Add(biggestUnselected.Name);
                _boroughFilter = null;
                await LoadPortfolioAsync(findNames: false);
            };
            stack.Add(include);
        }
        return stack;
    }

    private Button FilterChip(string text, string? borough)
    {
        var chip = new Button
        {
            Text = text,
            Margin = new Thickness(0, 0, 8, 8)
        }.SetChip(_boroughFilter == borough);
        chip.Clicked += (_, _) =>
        {
            _boroughFilter = borough;
            _shown = PageSize;
            RenderPortfolio();
        };
        return chip;
    }

    /// <summary>"312 of 441 buildings have no open hazardous violations" with a green/red split bar.</summary>
    private static View HealthBar(LandlordPortfolio p)
    {
        var clean = p.Buildings.Count - p.BuildingsWithHazards;
        var cleanFraction = p.Buildings.Count == 0 ? 1 : (double)clean / p.Buildings.Count;

        var bar = new Grid
        {
            HeightRequest = 12,
            ColumnSpacing = 3,
            ColumnDefinitions =
            [
                new(new GridLength(Math.Max(cleanFraction, 0.001), GridUnitType.Star)),
                new(new GridLength(Math.Max(1 - cleanFraction, 0.001), GridUnitType.Star))
            ]
        };
        if (clean > 0)
            bar.Add(new Border { BackgroundColor = RatingUi.Good, StrokeThickness = 0, StrokeShape = new RoundRectangle { CornerRadius = 6 } }, 0);
        if (p.BuildingsWithHazards > 0)
            bar.Add(new Border { BackgroundColor = RatingUi.Poor, StrokeThickness = 0, StrokeShape = new RoundRectangle { CornerRadius = 6 } }, 1);

        var legend = new FormattedString();
        legend.Spans.Add(new Span { Text = $"{clean:N0}", FontFamily = "OpenSansSemibold", TextColor = RatingUi.Good });
        legend.Spans.Add(new Span { Text = $" of {p.Buildings.Count:N0} buildings have no open hazardous violations  ·  " });
        legend.Spans.Add(new Span { Text = $"{p.BuildingsWithHazards:N0}", FontFamily = "OpenSansSemibold", TextColor = RatingUi.Poor });
        legend.Spans.Add(new Span { Text = " have at least one" });

        var stack = new VerticalStackLayout { Spacing = 8 };
        stack.Add(new Label { Text = "Portfolio health", FontSize = 13, FontFamily = "OpenSansSemibold" });
        stack.Add(bar);
        stack.Add(new Label { FormattedText = legend, FontSize = 13 });
        return stack;
    }

    private View BuildingRow(PortfolioBuilding b)
    {
        var info = new VerticalStackLayout { Spacing = 4, VerticalOptions = LayoutOptions.Center };
        info.Add(new Label { Text = b.Address, FontSize = 15, FontFamily = "OpenSansSemibold", LineBreakMode = LineBreakMode.TailTruncation });
        info.Add(PropertyCards.ViolationPill(b.OpenA, b.OpenB, b.OpenC, b.OpenOrders));

        var listed = PropertyStore.FindByAddress(b.Address);
        var summary = listed?.GetSummary();

        var grid = new Grid
        {
            ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto)],
            ColumnSpacing = 14
        };
        grid.Add(SeverityDot(b), 0);
        grid.Add(info, 1);

        var right = new HorizontalStackLayout { Spacing = 10, VerticalOptions = LayoutOptions.Center };
        if (summary is { HasScore: true })
            right.Add(RatingUi.Badge(summary.OverallAverage, 36));
        right.Add(new Label { Text = "›", FontSize = 26, VerticalOptions = LayoutOptions.Center }
            .Themed(Label.TextColorProperty, "MutedLight", "MutedDark"));
        grid.Add(right, 2);

        // Flat row (no shadow) so a long list doesn't look heavy.
        var card = new Border
        {
            StrokeThickness = 1,
            StrokeShape = new RoundRectangle { CornerRadius = 12 },
            Padding = new Thickness(14, 10),
            Content = grid
        }
        .Themed(VisualElement.BackgroundColorProperty, "SurfaceLight", "SurfaceDark")
        .ThemedBrush(Border.StrokeProperty, "BorderLight", "BorderDark");
        var spoken = $"{b.Address}. " +
                     (b.OpenTotal == 0 ? b.OpenOrders > 0 ? "A city order or notice is open" : "No open HPD violations"
                         : $"{b.OpenC} immediately hazardous, {b.OpenB} hazardous and {b.OpenA} minor violations open") +
                     (summary is { ReviewCount: > 0 } ? $". {RatingUi.Spoken(summary.OverallAverage, summary.ReviewCount)}" : "");
        return PropertyCards.MakeClickable(card, () =>
        {
            var property = PropertyStore.FindByAddress(b.Address) ?? new LandlordProperty(_name, b.Address);
            return Navigation.PushAsync(new PropertyDetailPage(property));
        }, spoken, "Opens building details");
    }

    private static View SeverityDot(PortfolioBuilding b)
    {
        var color = b.OpenC > 0 ? RatingUi.Poor : b.OpenB > 0 ? RatingUi.Okay
            : b.OpenOrders > 0 ? RatingUi.MutedText : RatingUi.Good;
        return new Border
        {
            WidthRequest = 12,
            HeightRequest = 12,
            StrokeThickness = 0,
            StrokeShape = new Ellipse(),
            BackgroundColor = color,
            VerticalOptions = LayoutOptions.Center
        };
    }

    private static View StatTile(string value, string caption, Color color)
    {
        var stack = new VerticalStackLayout { Spacing = 2 };
        stack.Add(new Label { Text = value, FontSize = 26, FontFamily = "OpenSansSemibold", TextColor = color });
        stack.Add(RatingUi.Muted(caption, 12));
        return new Border
        {
            StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = 12 },
            Padding = new Thickness(14, 10),
            Content = stack
        }.Themed(VisualElement.BackgroundColorProperty, "InputLight", "InputDark");
    }
}
