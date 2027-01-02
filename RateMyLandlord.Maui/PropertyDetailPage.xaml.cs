using Microsoft.Maui.Controls.Shapes;

namespace RateMyLandlord.Maui;

public partial class PropertyDetailPage : ContentPage
{
    private LandlordProperty _property;
    private bool _verifiedOnly;
    private bool _recordsRequested;
    private RecordScope _scope = RecordScope.Lot;
    private PublicRecordReport? _report;
    private NjPropertyReport? _njReport;

    /// <param name="preloadedRecords">Report already fetched by a search lookup, so we don't fetch twice.</param>
    public PropertyDetailPage(LandlordProperty property, LookupResult? preloadedRecords = null)
    {
        InitializeComponent();
        SizeChanged += (_, _) =>
        {
            RatingUi.StackWhenNarrow(HeroGrid, ScoreCard, Width);
            if (Width <= 0) return;
            // On a phone the landlord's name needs the width: the buttons move out of its way.
            var narrow = Width < RatingUi.NarrowWidth;
            LandlordPillButton.IsVisible = !narrow;
            Grid.SetRow(LandlordCardButton, narrow ? 1 : 0);
            Grid.SetColumn(LandlordCardButton, narrow ? 1 : 2);
            LandlordCardButton.HorizontalOptions = narrow ? LayoutOptions.Start : LayoutOptions.Fill;
        };
        _property = property;

        // Header pill acts as a button: tap / Enter opens the landlord page, hover brightens it.
        A11y.MakeActivatable(LandlordPill, () => OpenLandlordAsync(_property.LandlordOrManager), hint: "Opens the landlord's page");
        var hover = new PointerGestureRecognizer();
        hover.PointerEntered += (_, _) => LandlordPill.ThemedBrush(Border.StrokeProperty, "Primary", "PrimaryDark");
        hover.PointerExited += (_, _) => LandlordPill.ThemedBrush(Border.StrokeProperty, "BorderLight", "BorderDark");
        LandlordPill.GestureRecognizers.Add(hover);

        if (preloadedRecords?.Nyc is { } nyc)
        {
            _recordsRequested = true;
            _scope = nyc.Scope;
            RenderPublicRecords(nyc);
        }
        else if (preloadedRecords?.Nj is { } nj)
        {
            _recordsRequested = true;
            RenderNewJerseyRecords(nj);
        }
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        PropertyStore.Changed += OnStoreChanged;
        RenderDetails();
        UserLists.AddRecent(_property);
        UpdateSaveButton();

        if (!_recordsRequested)
        {
            _recordsRequested = true;
            _ = LoadPublicRecordsAsync();
        }
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        PropertyStore.Changed -= OnStoreChanged;
    }

    /// <summary>Shared reviews arrived in the background: pick up this building's latest copy and redraw.</summary>
    private void OnStoreChanged() => MainThread.BeginInvokeOnMainThread(() =>
    {
        _property = PropertyStore.FindByAddress(_property.PropertyAddress) ?? _property;
        RenderDetails();
    });

    // ---------- Save (♡) ----------

    private void UpdateSaveButton()
    {
        var saved = UserLists.IsSaved(_property.PropertyAddress);
        SaveButton.Text = saved ? "♥  Saved" : "♡  Save";
        SaveButton.Style = RatingUi.Style(saved ? "HeroButtonActive" : "HeroButton");
        SemanticProperties.SetDescription(SaveButton, saved ? "Saved. Remove from saved buildings" : "Save this building");
    }

    private void OnSaveClicked(object? sender, EventArgs e)
    {
        var saved = UserLists.ToggleSaved(_property);
        UpdateSaveButton();
        SemanticScreenReader.Announce(saved ? "Building saved" : "Removed from saved buildings");
    }

    private async void OnRemoveBuildingClicked(object? sender, EventArgs e)
    {
        if (!await DisplayAlertAsync("Remove this building?",
                "It has no reviews. This only takes it off your list on this device.", "Remove", "Cancel"))
            return;
        if (UserLists.IsSaved(_property.PropertyAddress))
            UserLists.ToggleSaved(_property);
        if (!PropertyStore.RemoveEmptyProperty(_property)) return;
        UserLists.RemoveRecent(_property.PropertyAddress);
        await Navigation.PopAsync();
    }

    private async void OnViewLandlordClicked(object? sender, EventArgs e) =>
        await OpenLandlordAsync(_property.LandlordOrManager);

    /// <summary>False for the placeholders used when a building was looked up but the records name no landlord.</summary>
    private bool HasKnownLandlord => !PropertyStore.IsPlaceholderLandlord(_property.LandlordOrManager);

    private bool IsUnknownNewJerseyLandlord =>
        _property.LandlordOrManager.Equals(NjPublicRecords.UnknownLandlord, StringComparison.OrdinalIgnoreCase);

    /// <summary>"About the landlord" card: initials, name, and how they rate across all their properties in the app.</summary>
    private void RenderLandlordCard()
    {
        LandlordPill.IsVisible = LandlordCard.IsVisible = HasKnownLandlord;
        if (!HasKnownLandlord)
            return;

        var name = _property.LandlordOrManager;
        LandlordLabel.Text = name;
        SemanticProperties.SetDescription(LandlordPill, $"Managed by {name}. View landlord");
        LandlordCardName.Text = name;

        var words = LandlordRecords.NormalizeName(name).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        LandlordInitialsLabel.Text = string.Concat(words.Where(w => char.IsLetter(w[0])).Take(2).Select(w => w[0]));

        var theirs = PropertyStore.PropertiesByLandlord([name]);
        if (!theirs.Contains(_property))
            theirs.Add(_property);
        var combined = new LandlordProperty(name, "") { Reviews = theirs.SelectMany(p => p.Reviews).ToList() }.GetSummary();
        var others = theirs.Count - 1;

        LandlordCardSummary.Text = combined.ReviewCount == 0
            ? others == 0
                ? AddressRegion.IsNewJersey(_property.PropertyAddress)
                    ? "No tenant reviews yet."
                    : "No tenant reviews yet. See their other NYC buildings and violation history."
                : $"{others} other propert{(others == 1 ? "y" : "ies")} on Building Rater · no reviews yet"
            : !combined.HasScore
            ? $"{RatingUi.Plural(combined.ReviewCount, "review")}" +
              (others > 0 ? $" at {theirs.Count} properties" : "") +
              $" · score after {RatingSummary.MinReviewsForScore} · see all their buildings"
            : $"★ {RatingUi.Format(combined.OverallAverage)} {RatingUi.Verdict(combined.OverallAverage).ToLowerInvariant()} across " +
              $"{RatingUi.Plural(combined.ReviewCount, "review")}" +
              (others > 0 ? $" at {theirs.Count} properties" : "") + " · see all their buildings";
    }

    /// <summary>Open the landlord page, pre-selecting the HPD registration name if it's the same company.</summary>
    private Task OpenLandlordAsync(string name)
    {
        var key = LandlordRecords.NormalizeName(name);
        var registered = new[] { _report?.Registration?.ManagingAgent, _report?.Registration?.Owner }
            .OfType<string>()
            .Where(n => LandlordRecords.NormalizeName(n) == key)
            .Select(n => n.ToUpperInvariant());
        return Navigation.PushAsync(new LandlordPage(name, registered));
    }

    // ---------- Public records ----------

    private async Task LoadPublicRecordsAsync()
    {
        PublicRecordsContainer.Children.Clear();
        PublicRecordsContainer.Add(PublicRecordsHeader());
        var loading = new HorizontalStackLayout { Spacing = 12 };
        loading.Add(new ActivityIndicator { IsRunning = true, WidthRequest = 22, HeightRequest = 22, Color = RatingUi.Brand });
        var progress = RatingUi.Muted("Checking public records… this can take a few seconds.");
        loading.Add(progress);
        PublicRecordsContainer.Add(loading);
        _ = ShowViolationsFirstAsync(progress);

        try
        {
            var result = await PublicRecordLookup.FindAsync(_property.PropertyAddress, _scope);
            if (!result.Found)
            {
                PublicRecordsContainer.Children.Clear();
                PublicRecordsContainer.Add(PublicRecordsHeader());
                PublicRecordsContainer.Add(RatingUi.Muted(
                    "We couldn't match this address to a building. Public records cover New York City and New Jersey addresses that include a " +
                    "street number and the borough or town (e.g. \"89-14 Parsons Blvd, Queens\" or \"115 Bloomfield St, Hoboken, NJ\")."));
                return;
            }
            if (result.Nj is { } nj)
                RenderNewJerseyRecords(nj);
            else if (result.Nyc is { } nyc)
                RenderPublicRecords(nyc);
        }
        catch (Exception)
        {
            PublicRecordsContainer.Children.Clear();
            PublicRecordsContainer.Add(PublicRecordsHeader());
            PublicRecordsContainer.Add(RatingUi.Muted("Couldn't reach the public records. Check your internet connection."));
            var retry = new Button { Text = "Try again", Style = RatingUi.Style("SecondaryButton"), HorizontalOptions = LayoutOptions.Start };
            retry.Clicked += async (_, _) => await LoadPublicRecordsAsync();
            PublicRecordsContainer.Add(retry);
        }
    }

    /// <summary>
    /// The violation count usually answers well before the rest of a New York City report, so show it while waiting.
    /// Does nothing for other addresses. If the whole report is already on screen, the label is gone with the spinner.
    /// </summary>
    private async Task ShowViolationsFirstAsync(Label progress)
    {
        try
        {
            if (await PublicRecordLookup.GetOpenViolationsAsync(_property.PropertyAddress) is { } open)
                progress.Text = $"Open HPD violations on this tax lot: {open.C} immediately hazardous, {open.B} hazardous. " +
                                "Still checking the other records…";
        }
        catch (Exception)
        {
            // The full lookup reports its own errors.
        }
    }

    /// <param name="newJersey">Null before we know which records apply.</param>
    private static View PublicRecordsHeader(bool? newJersey = null)
    {
        var stack = new VerticalStackLayout { Spacing = 2 };
        stack.Add(new Label { Text = newJersey switch { true => "🏛️  New Jersey public records", false => "🏛️  NYC public records", _ => "🏛️  Public records" }, Style = RatingUi.Style("SectionTitle") });
        stack.Add(RatingUi.Muted(newJersey switch
        {
            true => "Address and building facts from the state's tax parcel data",
            false => "Official city violations, 311 complaints, vacate orders, evictions, lawsuits and pest records",
            _ => "New York City housing records and New Jersey building facts"
        }, 13));
        return stack;
    }

    /// <summary>Lot vs. single-building toggle; only shown when the tax lot holds several buildings.</summary>
    private View ScopeToggle(PublicRecordReport report)
    {
        var stack = new VerticalStackLayout { Spacing = 8 };
        stack.Add(RatingUi.Muted(
            $"📍  This address is one of {report.BuildingsOnLot} buildings on the same tax lot. Show violations for:", 13));

        var row = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        foreach (var (scope, text) in new[]
                 {
                     (RecordScope.Lot, $"🏘️  Whole lot ({report.BuildingsOnLot} buildings)"),
                     (RecordScope.Building, "🏢  Just this building")
                 })
        {
            var chip = new Button { Text = text, Margin = new Thickness(0, 0, 8, 8) }.SetChip(scope == report.Scope);
            chip.Clicked += async (_, _) =>
            {
                if (_scope == scope) return;
                _scope = scope;
                await LoadPublicRecordsAsync();
            };
            row.Add(chip);
        }
        stack.Add(row);
        return stack;
    }

    private void RenderPublicRecords(PublicRecordReport report)
    {
        _report = report;
        var v = report.Violations;
        // "Just this building" only differs from the lot view when the lot has several buildings.
        var buildingOnly = report.Scope == RecordScope.Building && report.BuildingsOnLot > 1;
        PublicRecordsContainer.Children.Clear();
        PublicRecordsContainer.Add(PublicRecordsHeader(newJersey: false));

        if (report.Problems() is { Count: > 0 } problems)
            PublicRecordsContainer.Add(ProblemsSummary(problems));

        if (report.BuildingsOnLot > 1 && NycPublicRecords.HasOwnBin(report.Building.Bin))
            PublicRecordsContainer.Add(ScopeToggle(report));

        // Open violations by severity: four across on desktop, two by two on phones.
        PublicRecordsContainer.Add(RatingUi.TileGrid(
        [
            ViolationTile(v.OpenC, "Open: immediately hazardous", v.OpenC > 0 ? RatingUi.Poor : RatingUi.Good),
            ViolationTile(v.OpenB, "Open: hazardous", v.OpenB > 0 ? RatingUi.Okay : RatingUi.Good),
            ViolationTile(v.OpenA, "Open: non-hazardous", RatingUi.ColorFor(0)),
            StatTile(report.ComplaintsLoaded ? report.Total311.ToString("N0") : "—",
                !report.ComplaintsLoaded ? "311 complaints didn't load"
                    : buildingOnly ? "311 housing complaints (12 mo, whole lot)" : "311 housing complaints (12 mo)",
                report.Total311 > 10 ? RatingUi.Okay : RatingUi.ColorFor(0))
        ], minTileWidth: 130));

        View ViolationTile(int count, string caption, Color color) => report.ViolationsLoaded
            ? StatTile(count.ToString("N0"), caption, color)
            : StatTile("—", $"{caption} (didn't load)", RatingUi.ColorFor(0));

        var where = report.BuildingsOnLot <= 1 ? "" : buildingOnly ? "In this building: " : "Across the whole lot: ";
        PublicRecordsContainer.Add(RatingUi.Muted(
            !report.ViolationsLoaded
                ? "HPD violations didn't load. This doesn't mean there are none."
                : v.OpenTotal == 0 && v.LastThreeYears == 0
                    ? $"✓ {where}No HPD violations recorded in the last 3 years."
                    : $"{where}{v.LastThreeYears:N0} HPD violation{(v.LastThreeYears == 1 ? "" : "s")} issued in the last 3 years, {v.OpenTotal:N0} still open.", 13));
        if (v.OpenOrders > 0)
            PublicRecordsContainer.Add(RatingUi.Muted(
                $"{where}{v.OpenOrders} HPD {(v.OpenOrders == 1 ? "order or notice is" : "orders or notices are")} also open, " +
                "such as for a missing registration or a vacated apartment.", 13));
        if (buildingOnly)
            PublicRecordsContainer.Add(RatingUi.Muted("311 doesn't record individual buildings, so complaints still cover the whole lot.", 12));

        if (report.RedFlags is { } flags)
            PublicRecordsContainer.Add(RedFlagsSection(flags, report.RedFlagsMayBeAnotherBuilding));

        if (report.Incomplete)
        {
            PublicRecordsContainer.Add(RatingUi.Muted("Some city records didn't load, so this page is incomplete.", 13));
            var retry = new Button { Text = "Try again", Style = RatingUi.Style("SecondaryButton"), HorizontalOptions = LayoutOptions.Start };
            retry.Clicked += async (_, _) => await LoadPublicRecordsAsync();
            PublicRecordsContainer.Add(retry);
        }

        // Top 311 complaint types
        if (report.Complaints311.Count > 0)
        {
            PublicRecordsContainer.Add(new Label { Text = "Most common 311 complaints", FontSize = 13, FontFamily = "OpenSansSemibold" });
            var chips = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
            foreach (var c in report.Complaints311)
            {
                var text = new FormattedString();
                text.Spans.Add(new Span { Text = $"{c.Type}  " });
                text.Spans.Add(new Span { Text = c.Count.ToString(), FontFamily = "OpenSansSemibold" });
                chips.Add(new Border
                {
                    StrokeThickness = 0,
                    StrokeShape = new RoundRectangle { CornerRadius = 8 },
                    Padding = new Thickness(10, 4),
                    Margin = new Thickness(0, 0, 8, 6),
                    Content = new Label { FormattedText = text, FontSize = 12 }
                }.Themed(VisualElement.BackgroundColorProperty, "InputLight", "InputDark"));
            }
            PublicRecordsContainer.Add(chips);
        }

        // Most recent open violations
        if (v.RecentOpen.Count > 0)
        {
            PublicRecordsContainer.Add(new Label { Text = "Latest open violations", FontSize = 13, FontFamily = "OpenSansSemibold" });
            // The newest few, the most serious of them first.
            foreach (var item in v.RecentOpen.OrderBy(i => i.Class switch { "C" => 0, "B" => 1, "A" => 2, _ => 3 }))
            {
                var (color, name) = item.Class switch
                {
                    "C" => (RatingUi.Poor, "Class C · immediately hazardous"),
                    "B" => (RatingUi.Okay, "Class B · hazardous"),
                    "I" => (RatingUi.MutedText, "Class I · city order or notice"),
                    _ => (RatingUi.MutedText, "Class A · non-hazardous")
                };
                var row = new VerticalStackLayout { Spacing = 2 };
                var meta = new HorizontalStackLayout { Spacing = 8 };
                meta.Add(new Label { Text = name, FontSize = 12, FontFamily = "OpenSansSemibold", TextColor = color });
                if (item.InspectionDate is { } d)
                    meta.Add(RatingUi.Muted(d.ToString("MMM d, yyyy"), 12));
                row.Add(meta);
                row.Add(new Label { Text = item.Description, FontSize = 14, MaxLines = 3, LineBreakMode = LineBreakMode.TailTruncation });
                PublicRecordsContainer.Add(row);
            }
        }

        // Who is registered as owner / manager
        if (report.Registration is { } reg)
        {
            // Each registered name links to that company's landlord page.
            var row = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap, AlignItems = Microsoft.Maui.Layouts.FlexAlignItems.Center };
            var nobodyNamed = reg.Owner is null && reg.ManagingAgent is null;
            var registered = reg.RanOut is { } ended
                ? $"📋  HPD registration ran out {ended:MMM yyyy}" + (nobodyNamed ? "" : ":")
                : nobodyNamed ? "📋  Registered with HPD" : "📋  Registered with HPD:";
            if (nobodyNamed)
                registered += reg.HasIndividual ? " by a private individual. We don't show people's names." : ".";
            row.Add(new Label { Text = registered, FontSize = 13, Margin = new Thickness(0, 0, 10, 4) });
            foreach (var (role, name) in new[] { ("Managing agent", reg.ManagingAgent), ("Owner", reg.Owner) })
            {
                if (name is null) continue;
                var text = new FormattedString();
                text.Spans.Add(new Span { Text = $"{role}: " });
                text.Spans.Add(new Span { Text = $"{name}  ›", FontFamily = "OpenSansSemibold", TextDecorations = TextDecorations.Underline }
                    .Themed(Span.TextColorProperty, "Primary", "PrimaryDark"));
                var link = new Label { FormattedText = text, FontSize = 13, Margin = new Thickness(0, 0, 14, 4) };
                A11y.MakeActivatable(link, () => Navigation.PushAsync(new LandlordPage(name, [name.ToUpperInvariant()])),
                    $"{role}: {name}", "Opens the landlord's page");
                row.Add(link);
            }
            PublicRecordsContainer.Add(row);
            if (reg.HasIndividual && !nobodyNamed)
                PublicRecordsContainer.Add(RatingUi.Muted("A private individual is also registered. We don't show people's names.", 13));
        }

        PublicRecordsContainer.Add(RatingUi.Muted(
            $"Matched to {report.Building.Label} (BBL {report.Building.Bbl}, BIN {report.Building.Bin}). " +
            "Sources: NYC HPD, Department of Buildings, Health Department (rat inspections), 311, Department of Investigation " +
            "(marshal evictions) via NYC Open Data. " +
            "Public records show reported problems, not tenant opinions.", 11));
        PublicRecordsContainer.Add(BeforeYouSign(TenantHelp.NewYorkCity()));
    }

    /// <summary>NJ building facts, and a plain statement of what the state doesn't publish so a short card isn't read as a clean record.</summary>
    private void RenderNewJerseyRecords(NjPropertyReport report)
    {
        _njReport = report;
        PublicRecordsContainer.Children.Clear();
        PublicRecordsContainer.Add(PublicRecordsHeader(newJersey: true));

        if (report.Facts is { HasDetails: true } facts)
        {
            var tiles = new List<View>();
            if (facts.YearBuilt is { } year) tiles.Add(StatTile(year.ToString(), "Year built", RatingUi.ColorFor(0)));
            if (facts.Homes is { } homes) tiles.Add(StatTile(homes.ToString(), "Homes on this lot", RatingUi.ColorFor(0)));
            if (tiles.Count > 0)
                PublicRecordsContainer.Add(RatingUi.TileGrid(tiles, minTileWidth: 130));
            if (facts.PropertyType is { } type)
                PublicRecordsContainer.Add(new Label { Text = $"Property type: {type}", FontSize = 14 });
        }
        else if (report.FactsFailed)
        {
            PublicRecordsContainer.Add(RatingUi.Muted("The address matched, but we couldn't load its building facts. Check your internet connection."));
            var retry = new Button { Text = "Try again", Style = RatingUi.Style("SecondaryButton"), HorizontalOptions = LayoutOptions.Start };
            retry.Clicked += async (_, _) => await LoadPublicRecordsAsync();
            PublicRecordsContainer.Add(retry);
        }
        else
        {
            PublicRecordsContainer.Add(RatingUi.Muted(report.Building.IsExact
                ? "The address matched, but the state's records have no building facts for it."
                : "The street and town matched, but the exact building isn't in the state's address list, so there are no building facts to show."));
        }

        var town = NjPublicRecords.StateSearchTown(report.Facts) ?? "your town";
        PublicRecordsContainer.Add(RatingUi.Muted(
            "Violations aren't shown here, so this isn't a clean record. New Jersey inspects apartment buildings. " +
            $"On the state's site, type \"{NjPublicRecords.StateSearchStreet(report.Building)}\" under Street Address " +
            $"and pick {town} under Municipality. If nothing comes up, try just the street name. " +
            "Owner names are removed from the data this app uses.", 13));
        var inspections = new Button
        {
            Text = "Search state inspections  ↗",
            Style = RatingUi.Style("SecondaryButton"),
            HorizontalOptions = LayoutOptions.Start
        };
        SemanticProperties.SetHint(inspections, "Opens New Jersey's website in your browser");
        inspections.Clicked += async (_, _) => await OpenWebPageAsync(NjPublicRecords.InspectionSearchUrl);
        PublicRecordsContainer.Add(inspections);

        var lot = report.Facts is { } f ? $" (block {f.Block}, lot {f.Lot})" : "";
        PublicRecordsContainer.Add(RatingUi.Muted(
            $"Matched to {report.Building.MatchedTo}{lot}. Source: NJ Office of Information Technology, Office of GIS.", 11));
        PublicRecordsContainer.Add(BeforeYouSign(TenantHelp.NewJersey(report.Facts?.YearBuilt)));
    }

    /// <summary>What to ask for before signing, each with its official page.</summary>
    private View BeforeYouSign(IReadOnlyList<HelpItem> items)
    {
        var stack = new VerticalStackLayout { Spacing = 10 };
        var heading = new Label { Text = "Before you sign", FontSize = 15, FontFamily = "OpenSansSemibold" };
        SemanticProperties.SetHeadingLevel(heading, SemanticHeadingLevel.Level3);
        stack.Add(heading);
        foreach (var item in items)
        {
            var row = new Grid { ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star)], ColumnSpacing = 10 };
            row.Add(new Label { Text = item.Icon, FontSize = 15 }, 0);
            var text = new VerticalStackLayout { Spacing = 2 };
            text.Add(new Label { Text = item.Text, FontSize = 14 });
            var link = new Button { Text = $"{item.LinkLabel}  ↗", Style = RatingUi.Style("Chip"), HorizontalOptions = LayoutOptions.Start };
            SemanticProperties.SetHint(link, "Opens an official website in your browser");
            link.Clicked += async (_, _) => await OpenWebPageAsync(item.Url);
            text.Add(link);
            row.Add(text, 1);
            stack.Add(row);
        }
        stack.Add(RatingUi.Muted(TenantHelp.Disclaimer, 11));
        return RatingUi.Card(stack, new Thickness(14, 12));
    }

    private async Task OpenWebPageAsync(string url)
    {
        try { await Browser.Default.OpenAsync(url, BrowserLaunchMode.SystemPreferred); }
        catch (Exception) { await DisplayAlertAsync("Couldn't open your browser", url, "OK"); }
    }

    /// <summary>The serious items from the records below, listed first so nobody has to hunt for them.</summary>
    private static View ProblemsSummary(IReadOnlyList<string> problems)
    {
        const string lot = " (on this tax lot)";
        var allLotWide = problems.All(p => p.EndsWith(lot, StringComparison.Ordinal));
        if (allLotWide)
            problems = problems.Select(p => p[..^lot.Length]).ToList();

        var stack = new VerticalStackLayout { Spacing = 4 };
        var heading = new Label
        {
            Text = allLotWide ? "⚠️  Problems on record for this tax lot" : "⚠️  Problems on record",
            FontSize = 15, FontFamily = "OpenSansSemibold", TextColor = RatingUi.Poor
        };
        SemanticProperties.SetHeadingLevel(heading, SemanticHeadingLevel.Level3);
        stack.Add(heading);
        foreach (var problem in problems)
        {
            var row = new Grid { ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star)], ColumnSpacing = 8 };
            row.Add(new Label { Text = "•", FontSize = 14 }, 0);
            row.Add(new Label { Text = problem, FontSize = 14 }, 1);
            stack.Add(row);
        }
        return RatingUi.Card(stack, new Thickness(14, 10));
    }

    /// <summary>Vacate orders, lawsuits, evictions, bedbugs and rats: what renters ask about before signing.</summary>
    private static View RedFlagsSection(TenantRedFlags f, bool lotWide)
    {
        var stack = new VerticalStackLayout { Spacing = 6 };
        stack.Add(new Label { Text = "Court, safety and pest records", FontSize = 13, FontFamily = "OpenSansSemibold" });

        void Row(string emoji, string text, Color color)
        {
            // A fixed icon column, so ticks and emoji leave the words lined up.
            var row = new Grid { ColumnDefinitions = [new(24), new(GridLength.Star)], ColumnSpacing = 8 };
            row.Add(new Label { Text = emoji, FontSize = 15, HorizontalTextAlignment = TextAlignment.Center }, 0);
            row.Add(new Label { Text = text, FontSize = 14, TextColor = color }, 1);
            stack.Add(row);
        }

        var neutral = RatingUi.MutedText;

        if (f.Vacates is { NotLifted: > 0 } order)
            Row("⛔", "HPD vacate order for " + (order.EntireBuilding ? "an entire building here" : "part of a building here") +
                      (order.Reason is { } reason ? $" ({reason.ToLowerInvariant()})" : "") +
                      (order.Dated is { } dated ? $", dated {dated:MMM yyyy}." : ".") +
                      " The city's data shows no date it was lifted.", RatingUi.Poor);
        else if (f.Vacates is { Lifted3Years: > 0 } lifted)
            Row("⛔", $"{RatingUi.Plural(lifted.Lifted3Years, "HPD vacate order")} lifted in the last 3 years, none without a lift date.", neutral);
        else if (f.Vacates is not null)
            Row("✓", "No open HPD vacate order. Buildings Department orders aren't checked.", RatingUi.Good);

        if (f.Buildings is { Active: > 0 } dob)
            Row("🏗️", $"{dob.Active} Buildings Department summons{(dob.Active == 1 ? "" : "es")} from the last 3 years not marked resolved" +
                      (dob.MostSerious > 0 ? $", {dob.MostSerious} of them Class 1 (immediately hazardous)" : "") +
                      (dob.Latest is { } issued ? $". Latest issued {issued:MMM yyyy}." : ".") +
                      " Some may still be waiting for a hearing.",
                dob.MostSerious > 0 ? RatingUi.Poor : RatingUi.Okay);
        else if (f.Buildings is not null)
            Row("✓", "No unresolved Buildings Department summonses from the last 3 years.", RatingUi.Good);

        if (f.HarassmentFinding)
            Row("⚖️", "Housing court records show a tenant harassment finding here" +
                      (f.HarassmentCaseOpened is { } opened ? $", in a case opened in {opened.Year}" : "") +
                      ". The owner may have changed since.", RatingUi.Poor);

        if (f.OpenLitigations > 0)
            Row("⚖️", $"{RatingUi.Plural(f.OpenLitigations, "open housing court case")}, including ones brought by tenants " +
                      $"({f.Litigations3Years:N0} opened in the last 3 years).", RatingUi.Okay);
        else if (f.Litigations3Years > 0)
            Row("⚖️", $"{RatingUi.Plural(f.Litigations3Years, "housing court case")} in the last 3 years, none open now.", neutral);
        else if (f.LitigationLoaded)
            Row("✓", "No housing court cases in HPD's records in the last 3 years.", RatingUi.Good);

        if (f.HasEvictions)
            Row("🚪", $"{RatingUi.Plural(f.Evictions3Years, "residential eviction")} carried out by city marshals in the last 3 years" +
                      (f.LastEviction is { } last ? $", most recently {last:MMM yyyy}." : "."),
                f.Evictions3Years >= 3 ? RatingUi.Poor : RatingUi.Okay);
        else if (f.EvictionsLoaded)
            Row("✓", "No marshal evictions matched to this tax lot in the last 3 years. Some city records have no lot number.",
                RatingUi.Good);

        if (f.BedbugFiledOn is { } filed)
        {
            var when = filed.ToString("MMM yyyy");
            if (f.HasBedbugs)
                Row("🐛", $"Bedbugs: the owner reported {f.BedbugInfestedUnits:N0} infested " +
                          $"unit{(f.BedbugInfestedUnits == 1 ? "" : "s")}" +
                          (f.BedbugTotalUnits is { } units ? $" of {units:N0}" : "") + $" in the annual filing ({when}).", RatingUi.Okay);
            else
                Row("✓", $"No bedbug infestations in the owner's latest annual filing ({when}).", RatingUi.Good);
        }

        if (f.Rodents is { RatFindings: > 0 } rats)
            Row("🐀", $"City inspectors found rat activity here in {RatingUi.Plural(rats.RatFindings, "inspection")} in the last 3 years" +
                      (rats.LastRatFinding is { } seen ? $", most recently {seen:MMM yyyy}." : "."), RatingUi.Okay);
        else if (f.Rodents is { Inspections: > 0 })
            Row("✓", "No rat activity found in city inspections in the last 3 years.", RatingUi.Good);

        if (lotWide)
            stack.Add(RatingUi.Muted("These records cover the whole tax lot.", 12));
        return stack;
    }

    private static View StatTile(string value, string caption, Color color)
    {
        var stack = new VerticalStackLayout { Spacing = 2 };
        stack.Add(new Label { Text = value, FontSize = 26, FontFamily = "OpenSansSemibold", TextColor = color });
        stack.Add(RatingUi.Muted(caption, 12));
        var tile = new Border
        {
            StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = 12 },
            Padding = new Thickness(14, 10),
            Content = stack
        }.Themed(VisualElement.BackgroundColorProperty, "InputLight", "InputDark");
        SemanticProperties.SetDescription(tile, $"{value} {caption}"); // "71 Open: immediately hazardous"
        return tile;
    }

    /// <summary>A building opened from a public-records lookup isn't saved until someone reviews it.</summary>
    private LandlordProperty EnsureSaved()
    {
        if (PropertyStore.Properties.Contains(_property))
            return _property;
        _property = PropertyStore.FindByAddress(_property.PropertyAddress)
                    ?? PropertyStore.AddProperty(_property.LandlordOrManager, _property.PropertyAddress);
        return _property;
    }

    private void OnVerifiedOnlyClicked(object? sender, EventArgs e)
    {
        _verifiedOnly = !_verifiedOnly;
        RenderReviews();
    }

    private async void OnBackClicked(object? sender, EventArgs e) => await Navigation.PopAsync();

    /// <summary>Renters find apartments together: sharing a building's snapshot is the app's main way to spread.</summary>
    private async void OnShareClicked(object? sender, EventArgs e)
    {
        try
        {
            await Share.Default.RequestAsync(new ShareTextRequest
            {
                Title = $"Building Rater: {_property.PropertyAddress}",
                Text = ShareText.ForBuilding(_property, _report, _njReport)
            });
        }
        catch (Exception)
        {
            await DisplayAlertAsync("Couldn't share", "Sharing isn't available on this device right now.", "OK");
        }
    }

    private async void OnWriteReviewClicked(object? sender, EventArgs e) =>
        await WriteReviewAsync();

    /// <summary>NJ records don't name the landlord, so ask before the building is saved with its first review.</summary>
    private async Task WriteReviewAsync()
    {
        if (IsUnknownNewJerseyLandlord && AddressRegion.IsNewJersey(_property.PropertyAddress))
        {
            var name = await DisplayPromptAsync("Who's the landlord?",
                "New Jersey's public records don't include owner names. Enter the landlord or management company from your lease.",
                "Continue", "Cancel", "e.g. Oakwood Property Group", maxLength: 200);
            if (string.IsNullOrWhiteSpace(name))
                return;
            if (ReviewRules.Problem(name) is { } problem)
            {
                await DisplayAlertAsync("One thing to change", ReviewRules.Message(problem), "OK");
                return;
            }
            _property.LandlordOrManager = name.Trim();
            RenderDetails();
        }
        await Navigation.PushAsync(new AddReviewPage(EnsureSaved()));
    }

    private void RenderDetails()
    {
        // Only a building on this device's own list, with nothing anyone has written about it.
        RemoveBuildingButton.IsVisible = _property.Reviews.Count == 0 && PropertyStore.Properties.Contains(_property);
        AddressLabel.Text = _property.PropertyAddress;
        RenderLandlordCard();

        RenderSummary();
        RenderReviews();
        RenderOtherProperties();
    }

    private void RenderSummary()
    {
        var summary = _property.GetSummary();

        ScoreLabel.Text = summary.HasScore ? RatingUi.Format(summary.OverallAverage) : "—";
        ScoreLabel.TextColor = RatingUi.ColorFor(summary.OverallAverage);
        VerdictLabel.Text = RatingUi.Verdict(summary.OverallAverage);
        VerdictLabel.TextColor = RatingUi.ColorFor(summary.OverallAverage);
        ReviewCountLabel.Text = summary.ReviewCount == 0 ? "No reviews yet"
            : summary.HasScore ? $"out of 5 • {RatingUi.Plural(summary.ReviewCount, "review")}"
            : $"{summary.ReviewCount} of {RatingSummary.MinReviewsForScore} reviews for a score";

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
        var lead = summary.HasScore ? "Based on" : "So far:";
        TenancyMixLabel.Text = parts.Count == 0
            ? $"{lead} {RatingUi.Plural(summary.ReviewCount, "tenant review")}"
            : $"{lead} {string.Join(" and ", parts)} tenant{(current + former == 1 ? "" : "s")}" +
              (current + former < summary.ReviewCount ? $" (+{summary.ReviewCount - current - former} more)" : "");

        if (summary.WouldRentAgainShare is { } share)
            TenancyMixLabel.Text += $"\n{(share >= 0.5 ? "👍" : "👎")} {share:P0} would rent here again";
        if (summary.HasScore && summary.VerifiedCount > 0)
            TenancyMixLabel.Text += $"\n✓ {summary.VerifiedCount} of {summary.ReviewCount} from verified tenants, which count double";

        if (summary.HasScore)
        {
            BreakdownContainer.Add(RatingUi.CategoryBar("🔧  Maintenance", summary.MaintenanceAvg));
            BreakdownContainer.Add(RatingUi.CategoryBar("💬  Communication", summary.CommunicationAvg));
            BreakdownContainer.Add(RatingUi.CategoryBar("🏠  Habitability", summary.HabitabilityAvg));
            BreakdownContainer.Add(RatingUi.CategoryBar("📄  Lease fairness", summary.LeaseFairnessAvg));
        }
        else
        {
            BreakdownContainer.Add(RatingUi.Muted(
                $"A score and category ratings appear after {RatingSummary.MinReviewsForScore} reviews.", 13));
        }

        if (summary.TopTags is { Count: > 0 } tags)
        {
            BreakdownContainer.Add(new Label { Text = "What renters mention most", FontSize = 13, FontFamily = "OpenSansSemibold", Margin = new Thickness(0, 6, 0, 0) });
            var row = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
            foreach (var (tag, count) in tags)
                row.Add(TagChip(count > 1 ? $"{tag}  ·  {count}" : tag, ReviewTags.IsNegative(tag)));
            BreakdownContainer.Add(row);
        }
    }

    private void RenderReviews()
    {
        ReviewsContainer.Children.Clear();
        ReviewsHeader.Text = _property.Reviews.Count == 0 ? "Tenant reviews" : $"Tenant reviews ({_property.Reviews.Count})";

        var verifiedCount = _property.Reviews.Count(r => r.IsVerified);
        if (verifiedCount == 0)
            _verifiedOnly = false;
        VerifiedOnlyButton.IsVisible = verifiedCount > 0;
        VerifiedOnlyButton.SetChip(_verifiedOnly);

        if (_property.Reviews.Count == 0)
        {
            ReviewsContainer.Add(RatingUi.EmptyState(
                "📝", "No reviews yet",
                "Lived here? Your experience helps the next renter.",
                "Write the first review",
                WriteReviewAsync));
            return;
        }

        // Reviews saved before dates were tracked have no date; keep them at the end in original order.
        var ordered = _property.Reviews
            .Select((review, index) => (review, index))
            .Where(x => !_verifiedOnly || x.review.IsVerified)
            .Where(x => x.review.IsMine || !UserLists.IsHidden(x.review.Id))
            .OrderByDescending(x => x.review.IsVerified) // verified tenants first, then newest
            .ThenByDescending(x => x.review.SubmittedOn ?? DateTime.MinValue)
            .ThenByDescending(x => x.index);

        foreach (var (review, _) in ordered)
            ReviewsContainer.Add(BuildReviewCard(review));

        var blocked = _property.Reviews.Where(r => !r.IsMine && UserLists.IsHidden(r.Id)).Select(r => r.Id!).ToList();
        if (blocked.Count > 0)
        {
            var show = new Button { Text = $"{RatingUi.Plural(blocked.Count, "blocked review")} · Unblock", Style = RatingUi.Style("Chip"), HorizontalOptions = LayoutOptions.Center };
            show.Clicked += (_, _) =>
            {
                foreach (var id in blocked)
                    UserLists.SetHidden(id, false);
                RenderDetails();
            };
            ReviewsContainer.Add(show);
        }
    }

    private View BuildReviewCard(TenantReview r)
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
        var pills = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        pills.Add(isCurrent
            ? RatingUi.Pill("Current tenant", RatingUi.Brand, "PrimaryTint", "PrimaryTintDark")
            : isFormer
                ? RatingUi.Pill("Former tenant", RatingUi.Brand, "PrimaryTint", "PrimaryTintDark")
                : RatingUi.Pill("Tenant", RatingUi.MutedText, "InputLight", "InputDark"));
        if (r.WouldRentAgain is { } again)
            pills.Add(again
                ? RatingUi.Pill("👍 Would rent again", RatingUi.Good, "GoodTintLight", "GoodTintDark")
                : RatingUi.Pill("👎 Wouldn't rent again", RatingUi.Poor, "PoorTintLight", "PoorTintDark"));
        if (r.Verification == VerificationStatus.Verified)
            pills.Add(RatingUi.Pill("✓ Verified tenant", RatingUi.Good, "GoodTintLight", "GoodTintDark"));
#if DEBUG // nothing checks documents yet, so release builds don't promise a check
        else if (r.Verification == VerificationStatus.Pending)
            pills.Add(RatingUi.Pill("⏳ Verification pending", RatingUi.Okay, "OkayTintLight", "OkayTintDark"));
#endif
        if (CloudSync.IsEnabled && r.IsMine && !r.Synced)
            pills.Add(RatingUi.Pill("⚠️ Not shared yet", RatingUi.Okay, "OkayTintLight", "OkayTintDark"));
        if (r.IsWaiting)
            pills.Add(RatingUi.Pill("⏳ Public within 2 days", RatingUi.Okay, "OkayTintLight", "OkayTintDark"));
        if (r.IsHidden)
            pills.Add(RatingUi.Pill("Removed by a moderator", RatingUi.Poor, "PoorTintLight", "PoorTintDark"));
        foreach (var pill in pills.Children.OfType<View>())
            pill.Margin = new Thickness(0, 0, 6, 4);
        who.Add(pills);

        var starsRow = new HorizontalStackLayout { Spacing = 8 };
        starsRow.Add(RatingUi.StarsLabel(r.OverallScore, 14));
        if (r.SubmittedOn is { } date)
            starsRow.Add(RatingUi.Muted(date.ToString("MMM yyyy"), 13));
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

        if (r.Tags is { Count: > 0 } reviewTags)
        {
            var tagRow = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
            foreach (var tag in reviewTags)
                tagRow.Add(TagChip(tag, ReviewTags.IsNegative(tag)));
            stack.Add(tagRow);
        }

        if (!string.IsNullOrWhiteSpace(r.Pros))
            stack.Add(Callout("👍  What's good", r.Pros, RatingUi.Good, "GoodTintLight", "GoodTintDark"));

        if (!string.IsNullOrWhiteSpace(r.Cons))
            stack.Add(Callout("⚠️  Watch out for", r.Cons, RatingUi.Poor, "PoorTintLight", "PoorTintDark"));

        if (!string.IsNullOrWhiteSpace(r.Reply))
            stack.Add(Callout("🏢  Reply from the company", r.Reply, RatingUi.Brand, "PrimaryTint", "PrimaryTintDark"));

#if DEBUG
        // Until the backend exists there is no moderator, so debug builds let you play one.
        if (r.Verification == VerificationStatus.Pending)
            stack.Add(BuildDemoModeratorRow(r));
#endif

        if (r.IsMine)
            stack.Add(BuildOwnerActions(r));
        else
            stack.Add(BuildReaderActions(r));

        return RatingUi.Card(stack);
    }

    private View BuildOwnerActions(TenantReview review)
    {
        var edit = new Button { Text = "✏️  Edit", Style = RatingUi.Style("Chip") };
        var delete = new Button { Text = "🗑  Delete", Style = RatingUi.Style("Chip") };
        edit.Clicked += async (_, _) => await Navigation.PushAsync(new AddReviewPage(_property, review));
        delete.Clicked += async (_, _) =>
        {
            if (!await DisplayAlertAsync("Delete this review?", "It will be removed from this building. This can't be undone.", "Delete", "Cancel"))
                return;
            try
            {
                await CloudSync.DeleteAsync(review, () => PropertyStore.DeleteReview(_property, review));
            }
            catch (Exception)
            {
                await DisplayAlertAsync("Couldn't delete", "Check your internet connection and try again.", "OK");
                return;
            }
            RenderDetails();
        };
        var row = new HorizontalStackLayout { Spacing = 8, HorizontalOptions = LayoutOptions.End };
        if (review.IsHidden && CloudSync.IsEnabled)
        {
            var appeal = new Button { Text = "⚖️  Appeal", Style = RatingUi.Style("Chip") };
            appeal.Clicked += async (_, _) => await AppealRemovalAsync(review);
            row.Add(appeal);
        }
        row.Add(edit);
        row.Add(delete);
        return row;
    }

    private async Task AppealRemovalAsync(TenantReview review)
    {
        try
        {
            var notice = (await CloudSync.MyNoticesAsync()).FirstOrDefault(n => n.ReviewId == review.Id && n.CanAppeal);
            if (notice is null)
            {
                await DisplayAlertAsync("Nothing to appeal", "There is no open decision to appeal for this review.", "OK");
                return;
            }
            var text = await DisplayPromptAsync("Appeal the removal", $"The moderator wrote: {notice.Note}\n\nWhy should it go back up?",
                "Send", "Cancel", maxLength: 2000);
            if (string.IsNullOrWhiteSpace(text))
                return;
            await CloudSync.AppealAsync(notice.DisputeId, text);
            await DisplayAlertAsync("Appeal sent", "A moderator will look again. This is the only appeal for this decision.", "OK");
        }
        catch (Exception)
        {
            await DisplayAlertAsync("Couldn't send your appeal", "Write at least a sentence, check your connection and try again.", "OK");
        }
    }

    /// <summary>What a reader can do with someone else's review.</summary>
    private View BuildReaderActions(TenantReview review)
    {
        var row = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap, JustifyContent = Microsoft.Maui.Layouts.FlexJustify.End };
        if (CloudSync.IsEnabled)
        {
            row.Add(BuildReportAction(review));
            row.Add(BuildDisputeAction(review));
        }

        var block = new Button { Text = "🚫  Block reviewer", Style = RatingUi.Style("Chip"), IsVisible = review.Id is not null };
        block.Clicked += async (_, _) =>
        {
            if (!await DisplayAlertAsync("Block this reviewer?",
                    "You won't see what they wrote about this building. The app can't block their other reviews without revealing which ones they wrote. The score still counts it.",
                    "Block", "Cancel"))
                return;
            UserLists.SetHidden(review.Id!, true);
            RenderDetails();
        };
        row.Add(block);

        if (CloudSync.IsModerator && review.Id is not null)
        {
            var moderate = new Button { Text = "🛡  Moderate", Style = RatingUi.Style("Chip") };
            moderate.Clicked += async (_, _) => await ModerateAsync(review);
            row.Add(moderate);
        }
        foreach (var child in row.Children.OfType<View>())
            child.Margin = new Thickness(8, 0, 0, 6);
        return row;
    }

    private async Task ModerateAsync(TenantReview review)
    {
        const string Reply = "Post company reply", Name = "Fix company name", Stop = "Stop this writer posting", Hide = "Remove review";
        var choice = await DisplayActionSheetAsync("Moderate", "Cancel", null, Reply, Name, Stop, Hide);
        if (choice == Stop)
            await ModeratorActions.BlockWriterAsync(this, review.Id!);
        if (choice == Name)
            await ModeratorActions.FixLandlordAsync(this, review.Id!);
        if (choice == Reply)
            await ModeratorActions.PostReplyAsync(this, review.Id!);
        if (choice != Hide)
            return;
        var reason = await DisplayPromptAsync("Remove review", "Which rule does it break? Kept in the log. You can restore it from About, Moderation.", "Remove", "Cancel", maxLength: 500);
        if (string.IsNullOrWhiteSpace(reason))
            return;
        try
        {
            await CloudSync.ModerateAsync(review.Id!, "hide", reason.Trim());
            await CloudSync.SyncAsync();
        }
        catch (Exception)
        {
            await DisplayAlertAsync("Not removed", "If this review has an open dispute, decide it from About, Moderation. Otherwise check your connection.", "OK");
        }
    }

    private View BuildDisputeAction(TenantReview review)
    {
        var dispute = new Button { Text = "⚖️  Dispute", Style = RatingUi.Style("Chip") };
        dispute.Clicked += async (_, _) =>
        {
            const string Rented = "I rented here", Manage = "I own or manage this building", Neither = "Neither";
            var who = await DisplayActionSheetAsync("How are you connected to this building?", "Cancel", null, Rented, Manage, Neither);
            if (who is not (Rented or Manage or Neither))
                return;
            var reason = await DisplayPromptAsync("Dispute this review", "What is wrong with it? Only moderators see this.",
                "Send", "Cancel", maxLength: 2000);
            if (string.IsNullOrWhiteSpace(reason))
                return;
            if (reason.Trim().Length < 10)
            {
                await DisplayAlertAsync("A little more", "Explain it in a sentence or two.", "OK");
                return;
            }
            try
            {
                await CloudSync.DisputeAsync(review, who == Rented ? "renter" : who == Manage ? "owner_or_manager" : "other", reason.Trim());
                dispute.Text = "⚖️  Disputed";
                dispute.IsEnabled = false;
                await DisplayAlertAsync("Dispute received", "A moderator will decide. You can see the result on the About tab.", "OK");
            }
            catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.Conflict)
            {
                await DisplayAlertAsync("Already disputed", "You've already disputed this review. See the About tab.", "OK");
            }
            catch (ServerRefusal ex)
            {
                await DisplayAlertAsync("Couldn't send your dispute", ex.Message, "OK");
            }
            catch (Exception)
            {
                await DisplayAlertAsync("Couldn't send your dispute", "Check your internet connection and try again.", "OK");
            }
        };
        return dispute;
    }

    private View BuildReportAction(TenantReview review)
    {
        var report = new Button { Text = "🚩  Report", Style = RatingUi.Style("Chip") };
        report.Clicked += async (_, _) =>
        {
            var reason = await DisplayActionSheetAsync("Why are you reporting this review?", "Cancel", null,
                "Fake or not a real tenant", "Personal information", "Hateful or harassing", "Spam or advertising", "Other");
            if (reason is null or "Cancel")
                return;
            try
            {
                await CloudSync.ReportAsync(review, reason);
                report.Text = "🚩  Reported";
                report.IsEnabled = false;
                await DisplayAlertAsync("Thanks for letting us know", "A moderator will take a look.", "OK");
            }
            catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.Conflict)
            {
                report.Text = "🚩  Reported";
                report.IsEnabled = false;
                await DisplayAlertAsync("Already reported", "You've already reported this review. A moderator will take a look.", "OK");
            }
            catch (ServerRefusal ex)
            {
                await DisplayAlertAsync("Couldn't send report", ex.Message, "OK");
            }
            catch (Exception)
            {
                await DisplayAlertAsync("Couldn't send report", "Check your internet connection and try again.", "OK");
            }
        };
        return report;
    }

    private static View TagChip(string text, bool negative) =>
        new Border
        {
            StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = 8 },
            Padding = new Thickness(10, 4),
            Margin = new Thickness(0, 0, 8, 6),
            Content = new Label { Text = text, FontSize = 12, TextColor = negative ? RatingUi.Poor : RatingUi.Good }
        }.Themed(VisualElement.BackgroundColorProperty,
            negative ? "PoorTintLight" : "GoodTintLight",
            negative ? "PoorTintDark" : "GoodTintDark");

#if DEBUG
    private View BuildDemoModeratorRow(TenantReview review)
    {
        var approve = new Button { Text = "✓ Approve", Style = RatingUi.Style("Chip") };
        var reject = new Button { Text = "✕ Reject", Style = RatingUi.Style("Chip") };
        approve.Clicked += (_, _) => SetVerification(review, VerificationStatus.Verified);
        reject.Clicked += (_, _) => SetVerification(review, VerificationStatus.Rejected);

        var row = new HorizontalStackLayout { Spacing = 8 };
        row.Add(RatingUi.Muted($"🛠  Demo moderator ({review.ProofType ?? "document"}):", 12));
        row.Add(approve);
        row.Add(reject);
        foreach (var child in row.Children.OfType<View>())
            child.VerticalOptions = LayoutOptions.Center;
        return row;
    }

    private void SetVerification(TenantReview review, VerificationStatus status)
    {
        PropertyStore.ReplaceReview(_property, review, review with { Verification = status });
        RenderDetails();
    }
#endif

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
        // Placeholders like "Landlord not registered" are not one landlord, so never group buildings by them.
        var others = HasKnownLandlord ? PropertyStore.OtherPropertiesBy(_property) : [];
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

            var card = PropertyCards.MakeClickable(RatingUi.Card(row, new Thickness(14, 12)),
                () => Navigation.PushAsync(new PropertyDetailPage(other)),
                $"{other.PropertyAddress}. {RatingUi.Spoken(summary.OverallAverage, summary.ReviewCount)}.", "Opens building details");
            OtherPropertiesContainer.Add(card);
        }
    }
}
