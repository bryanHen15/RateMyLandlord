using Microsoft.Maui.Controls.Shapes;

namespace RateMyLandlord.Maui;

public partial class PropertyDetailPage : ContentPage
{
    private LandlordProperty _property;
    private bool _verifiedOnly;
    private bool _recordsRequested;
    private RecordScope _scope = RecordScope.Lot;
    private PublicRecordReport? _report;

    /// <param name="preloadedRecords">Report already fetched by a search lookup, so we don't fetch twice.</param>
    public PropertyDetailPage(LandlordProperty property, PublicRecordReport? preloadedRecords = null)
    {
        InitializeComponent();
        SizeChanged += (_, _) => RatingUi.StackWhenNarrow(HeroGrid, ScoreCard, Width);
        _property = property;

        // Header pill acts as a button: tap / Enter opens the landlord page, hover brightens it.
        A11y.MakeActivatable(LandlordPill, () => OpenLandlordAsync(_property.LandlordOrManager), hint: "Opens the landlord's page");
        var hover = new PointerGestureRecognizer();
        hover.PointerEntered += (_, _) => LandlordPill.BackgroundColor = Color.FromArgb("#40FFFFFF");
        hover.PointerExited += (_, _) => LandlordPill.BackgroundColor = Color.FromArgb("#26FFFFFF");
        LandlordPill.GestureRecognizers.Add(hover);

        if (preloadedRecords is not null)
        {
            _recordsRequested = true;
            _scope = preloadedRecords.Scope;
            RenderPublicRecords(preloadedRecords);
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
        SaveButton.BackgroundColor = Color.FromArgb(saved ? "#55FFFFFF" : "#33FFFFFF");
        SemanticProperties.SetDescription(SaveButton, saved ? "Saved. Remove from saved buildings" : "Save this building");
    }

    private void OnSaveClicked(object? sender, EventArgs e)
    {
        var saved = UserLists.ToggleSaved(_property);
        UpdateSaveButton();
        SemanticScreenReader.Announce(saved ? "Building saved" : "Removed from saved buildings");
    }

    private async void OnViewLandlordClicked(object? sender, EventArgs e) =>
        await OpenLandlordAsync(_property.LandlordOrManager);

    /// <summary>Placeholder used when a building was looked up but HPD has no registered landlord.</summary>
    private bool HasKnownLandlord =>
        !string.IsNullOrWhiteSpace(_property.LandlordOrManager) &&
        !_property.LandlordOrManager.Equals("Landlord not registered", StringComparison.OrdinalIgnoreCase);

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
                ? "No tenant reviews yet. See their other NYC buildings and violation history."
                : $"{others} other propert{(others == 1 ? "y" : "ies")} on Rate My Landlord · no reviews yet"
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

    // ---------- NYC public records ----------

    private async Task LoadPublicRecordsAsync()
    {
        PublicRecordsContainer.Children.Clear();
        PublicRecordsContainer.Add(PublicRecordsHeader());
        var loading = new HorizontalStackLayout { Spacing = 12 };
        loading.Add(new ActivityIndicator { IsRunning = true, WidthRequest = 22, HeightRequest = 22, Color = RatingUi.Brand });
        loading.Add(RatingUi.Muted("Checking NYC housing records… this can take a few seconds."));
        PublicRecordsContainer.Add(loading);

        try
        {
            var report = await NycPublicRecords.GetReportAsync(_property.PropertyAddress, _scope);
            if (report is null)
            {
                PublicRecordsContainer.Children.Clear();
                PublicRecordsContainer.Add(PublicRecordsHeader());
                PublicRecordsContainer.Add(RatingUi.Muted(
                    "We couldn't match this address to an NYC building. Public records are currently available for New York City addresses " +
                    "that include a street number (e.g. \"89-14 Parsons Blvd, Queens\")."));
                return;
            }
            RenderPublicRecords(report);
        }
        catch (Exception)
        {
            PublicRecordsContainer.Children.Clear();
            PublicRecordsContainer.Add(PublicRecordsHeader());
            PublicRecordsContainer.Add(RatingUi.Muted("Couldn't reach NYC Open Data. Check your internet connection."));
            var retry = new Button { Text = "Try again", Style = RatingUi.Style("SecondaryButton"), HorizontalOptions = LayoutOptions.Start };
            retry.Clicked += async (_, _) => await LoadPublicRecordsAsync();
            PublicRecordsContainer.Add(retry);
        }
    }

    private static View PublicRecordsHeader()
    {
        var stack = new VerticalStackLayout { Spacing = 2 };
        stack.Add(new Label { Text = "🏛️  NYC public records", Style = RatingUi.Style("SectionTitle") });
        stack.Add(RatingUi.Muted("Official HPD violations, 311 complaints, evictions, lawsuits and bedbug reports", 13));
        return stack;
    }

    /// <summary>Lot vs. single-building toggle; only shown when the tax lot holds several buildings.</summary>
    private View ScopeToggle(PublicRecordReport report)
    {
        var stack = new VerticalStackLayout { Spacing = 8 };
        stack.Add(RatingUi.Muted(
            $"📍  This address is one of {report.BuildingsOnLot} buildings on the same tax lot. Show violations for:", 13));

        var row = new HorizontalStackLayout { Spacing = 8 };
        foreach (var (scope, text) in new[]
                 {
                     (RecordScope.Lot, $"🏘️  Whole lot ({report.BuildingsOnLot} buildings)"),
                     (RecordScope.Building, "🏢  Just this building")
                 })
        {
            var chip = new Button { Text = text, Style = RatingUi.Style(scope == report.Scope ? "ChipSelected" : "Chip") };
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
        PublicRecordsContainer.Add(PublicRecordsHeader());

        if (report.BuildingsOnLot > 1)
            PublicRecordsContainer.Add(ScopeToggle(report));

        // Open violations by severity: four across on desktop, two by two on phones.
        PublicRecordsContainer.Add(RatingUi.TileGrid(
        [
            StatTile(v.OpenC.ToString(), "Open: immediately hazardous", v.OpenC > 0 ? RatingUi.Poor : RatingUi.Good),
            StatTile(v.OpenB.ToString(), "Open: hazardous", v.OpenB > 0 ? RatingUi.Okay : RatingUi.Good),
            StatTile(v.OpenA.ToString(), "Open: non-hazardous", RatingUi.ColorFor(0)),
            StatTile(report.Total311.ToString(),
                buildingOnly ? "311 housing complaints (12 mo, whole lot)" : "311 housing complaints (12 mo)",
                report.Total311 > 10 ? RatingUi.Okay : RatingUi.ColorFor(0))
        ]));

        var where = report.BuildingsOnLot <= 1 ? "" : buildingOnly ? "In this building: " : "Across the whole lot: ";
        PublicRecordsContainer.Add(RatingUi.Muted(
            v.OpenTotal == 0 && v.LastThreeYears == 0
                ? $"✓ {where}No HPD violations recorded in the last 3 years."
                : $"{where}{v.LastThreeYears} HPD violation{(v.LastThreeYears == 1 ? "" : "s")} issued in the last 3 years, {v.OpenTotal} still open.", 13));
        if (buildingOnly)
            PublicRecordsContainer.Add(RatingUi.Muted("311 doesn't record individual buildings, so complaints still cover the whole lot.", 12));

        if (report.RedFlags is { } flags)
            PublicRecordsContainer.Add(RedFlagsSection(flags, report.BuildingsOnLot > 1));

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
            foreach (var item in v.RecentOpen)
            {
                var (color, name) = item.Class switch
                {
                    "C" => (RatingUi.Poor, "Class C · immediately hazardous"),
                    "B" => (RatingUi.Okay, "Class B · hazardous"),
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
            row.Add(new Label { Text = "📋  Registered with HPD:", FontSize = 13, Margin = new Thickness(0, 0, 10, 4) });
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
        }

        PublicRecordsContainer.Add(RatingUi.Muted(
            $"Matched to {report.Building.Label} (BBL {report.Building.Bbl}, BIN {report.Building.Bin}). " +
            "Sources: NYC HPD, 311, Department of Investigation (marshal evictions) via NYC Open Data. " +
            "Public records show reported problems, not tenant opinions.", 11));
    }

    /// <summary>Evictions, HPD lawsuits, harassment findings and bedbugs: what renters ask about before signing.</summary>
    private static View RedFlagsSection(TenantRedFlags f, bool lotWide)
    {
        var stack = new VerticalStackLayout { Spacing = 6 };
        stack.Add(new Label { Text = "Red flags to check", FontSize = 13, FontFamily = "OpenSansSemibold" });

        void Row(string emoji, string text, Color color)
        {
            var row = new Grid { ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star)], ColumnSpacing = 10 };
            row.Add(new Label { Text = emoji, FontSize = 15 }, 0);
            row.Add(new Label { Text = text, FontSize = 14, TextColor = color }, 1);
            stack.Add(row);
        }

        var neutral = RatingUi.MutedText;

        if (f.HarassmentFinding)
            Row("⚖️", "HPD has won a tenant harassment finding against this building's owner in housing court.", RatingUi.Poor);

        if (f.OpenLitigations > 0)
            Row("⚖️", $"{RatingUi.Plural(f.OpenLitigations, "open HPD housing court case")} " +
                      $"({f.Litigations3Years} opened in the last 3 years).", RatingUi.Okay);
        else if (f.Litigations3Years > 0)
            Row("⚖️", $"{RatingUi.Plural(f.Litigations3Years, "HPD housing court case")} in the last 3 years, none open now.", neutral);
        else
            Row("✓", "No HPD housing court cases in the last 3 years.", RatingUi.Good);

        if (f.HasEvictions)
            Row("🚪", $"{RatingUi.Plural(f.Evictions3Years, "residential eviction")} carried out by city marshals in the last 3 years" +
                      (f.LastEviction is { } last ? $", most recently {last:MMM yyyy}." : "."),
                f.Evictions3Years >= 3 ? RatingUi.Poor : RatingUi.Okay);
        else
            Row("✓", "No marshal evictions in the last 3 years.", RatingUi.Good);

        if (f.BedbugFiledOn is { } filed)
        {
            var when = filed.ToString("MMM yyyy");
            if (f.HasBedbugs)
                Row("🐛", $"Bedbugs: the owner reported {f.BedbugInfestedUnits} infested " +
                          $"unit{(f.BedbugInfestedUnits == 1 ? "" : "s")}" +
                          (f.BedbugTotalUnits is { } units ? $" of {units}" : "") + $" in the annual filing ({when}).", RatingUi.Okay);
            else
                Row("✓", $"No bedbug infestations in the owner's latest annual filing ({when}).", RatingUi.Good);
        }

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
                Title = $"Rate My Landlord: {_property.PropertyAddress}",
                Text = ShareText.ForBuilding(_property, _report)
            });
        }
        catch (Exception)
        {
            await DisplayAlertAsync("Couldn't share", "Sharing isn't available on this device right now.", "OK");
        }
    }

    private async void OnWriteReviewClicked(object? sender, EventArgs e) =>
        await Navigation.PushAsync(new AddReviewPage(EnsureSaved()));

    private void RenderDetails()
    {
        AddressLabel.Text = _property.PropertyAddress;
        RenderLandlordCard();

        RenderSummary();
        RenderReviews();
        RenderOtherProperties();
    }

    private void RenderSummary()
    {
        var summary = _property.GetSummary();

        ScoreLabel.Text = summary.ReviewCount == 0 ? "—" : RatingUi.Format(summary.OverallAverage);
        ScoreLabel.TextColor = RatingUi.ColorOnWhite(summary.OverallAverage); // score card is always white
        VerdictLabel.Text = RatingUi.Verdict(summary.OverallAverage);
        VerdictLabel.TextColor = RatingUi.ColorOnWhite(summary.OverallAverage);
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

        if (summary.WouldRentAgainShare is { } share)
            TenancyMixLabel.Text += $"\n{(share >= 0.5 ? "👍" : "👎")} {share:P0} would rent here again";
        if (summary.VerifiedCount > 0)
            TenancyMixLabel.Text += $"\n✓ {summary.VerifiedCount} of {summary.ReviewCount} from verified tenants, which count double";

        BreakdownContainer.Add(RatingUi.CategoryBar("🔧  Maintenance", summary.MaintenanceAvg));
        BreakdownContainer.Add(RatingUi.CategoryBar("💬  Communication", summary.CommunicationAvg));
        BreakdownContainer.Add(RatingUi.CategoryBar("🏠  Habitability", summary.HabitabilityAvg));
        BreakdownContainer.Add(RatingUi.CategoryBar("📄  Lease fairness", summary.LeaseFairnessAvg));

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
        VerifiedOnlyButton.Style = RatingUi.Style(_verifiedOnly ? "ChipSelected" : "Chip");

        if (_property.Reviews.Count == 0)
        {
            ReviewsContainer.Add(RatingUi.EmptyState(
                "📝", "No reviews yet",
                "Lived here? Your experience helps the next renter.",
                "Write the first review",
                () => Navigation.PushAsync(new AddReviewPage(EnsureSaved()))));
            return;
        }

        // Reviews saved before dates were tracked have no date; keep them at the end in original order.
        var ordered = _property.Reviews
            .Select((review, index) => (review, index))
            .Where(x => !_verifiedOnly || x.review.IsVerified)
            .OrderByDescending(x => x.review.IsVerified) // verified tenants first, then newest
            .ThenByDescending(x => x.review.SubmittedOn ?? DateTime.MinValue)
            .ThenByDescending(x => x.index);

        foreach (var (review, _) in ordered)
            ReviewsContainer.Add(BuildReviewCard(review));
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
        else if (r.Verification == VerificationStatus.Pending)
            pills.Add(RatingUi.Pill("⏳ Verification pending", RatingUi.Okay, "OkayTintLight", "OkayTintDark"));
        foreach (var pill in pills.Children.OfType<View>())
            pill.Margin = new Thickness(0, 0, 6, 4);
        who.Add(pills);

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

#if DEBUG
        // Until the backend exists there is no moderator, so debug builds let you play one.
        if (r.Verification == VerificationStatus.Pending)
            stack.Add(BuildDemoModeratorRow(r));
#endif

        if (r.IsMine)
            stack.Add(BuildOwnerActions(r));
        else if (CloudSync.IsEnabled)
            stack.Add(BuildReportAction(r));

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
                await CloudSync.DeleteAsync(review);
            }
            catch (Exception)
            {
                await DisplayAlertAsync("Couldn't delete", "Check your internet connection and try again.", "OK");
                return;
            }
            PropertyStore.DeleteReview(_property, review);
            RenderDetails();
        };
        var row = new HorizontalStackLayout { Spacing = 8, HorizontalOptions = LayoutOptions.End };
        row.Add(edit);
        row.Add(delete);
        return row;
    }

    private View BuildReportAction(TenantReview review)
    {
        var report = new Button { Text = "🚩  Report", Style = RatingUi.Style("Chip"), HorizontalOptions = LayoutOptions.End };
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

            var card = PropertyCards.MakeClickable(RatingUi.Card(row, new Thickness(14, 12)),
                () => Navigation.PushAsync(new PropertyDetailPage(other)),
                $"{other.PropertyAddress}. {RatingUi.Spoken(summary.OverallAverage, summary.ReviewCount)}.", "Opens building details");
            OtherPropertiesContainer.Add(card);
        }
    }
}
