namespace RateMyLandlord.Maui;

public partial class MainPage : ContentPage
{
    private static readonly string[] SortOptions = ["Top rated", "Lowest rated", "Most reviewed", "A–Z"];
    private readonly List<Button> _sortButtons = [];
    private int _sortIndex;
    /// <summary>Set while a "Check public records" button is on screen, so Return can press it.</summary>
    private Func<Task>? _checkRecords;

    public MainPage()
    {
        InitializeComponent();
        BuildSortChips();
        // Shared reviews arrive in the background; redraw when they do. Only while on screen, so a page
        // thrown away by a theme change stops listening.
        Loaded += (_, _) => Listen(true);
        Unloaded += (_, _) => Listen(false);
    }

    private void OnStoreChanged() => MainThread.BeginInvokeOnMainThread(RenderProperties);
    private void OnListsChanged() => MainThread.BeginInvokeOnMainThread(RenderRecent);

    private void Listen(bool on)
    {
        PropertyStore.Changed -= OnStoreChanged;
        UserLists.Changed -= OnListsChanged;
        CloudSync.SyncStateChanged -= ShowSyncState;
        if (!on) return;
        PropertyStore.Changed += OnStoreChanged;
        UserLists.Changed += OnListsChanged;
        CloudSync.SyncStateChanged += ShowSyncState;
    }

    /// <summary>"Jump back in" chips for the last few buildings opened, saved ones marked with ♥.</summary>
    private void RenderRecent()
    {
        var recent = UserLists.Recent.Take(5).ToList();
        RecentSection.IsVisible = recent.Count > 0 && string.IsNullOrWhiteSpace(SearchEntry.Text);
        RecentChips.Children.Clear();
        foreach (var building in recent)
        {
            var saved = UserLists.IsSaved(building.Address);
            var chip = new Button
            {
                Text = $"{(saved ? "♥" : "🕘")}  {Shorten(building.Address)}",
                Style = RatingUi.Style("Chip"),
                Margin = new Thickness(0, 0, 8, 8)
            };
            SemanticProperties.SetDescription(chip, $"Recently viewed: {building.Address}{(saved ? ", saved" : "")}");
            chip.Clicked += async (_, _) => await Navigation.PushAsync(new PropertyDetailPage(UserLists.Open(building)));
            RecentChips.Add(chip);
        }
    }

    private static string Shorten(string address) => address.Length <= 32 ? address : address[..30].TrimEnd(' ', ',') + "…";

    protected override void OnAppearing()
    {
        base.OnAppearing();
        RenderProperties();
        ShowSyncState();
        _ = CloudSync.SyncIfStaleAsync();
    }

    /// <summary>Say so when shared reviews couldn't be fetched, rather than showing old ones as if current.</summary>
    private void ShowSyncState()
    {
        if (SyncNotice.IsVisible == CloudSync.LastSyncFailed) return;
        SyncNotice.IsVisible = CloudSync.LastSyncFailed;
        if (CloudSync.LastSyncFailed)
            SemanticScreenReader.Announce("Couldn't update shared reviews");
    }

    private async void OnRetrySyncClicked(object? sender, EventArgs e)
    {
        if (sender is not Button button) return;
        button.IsEnabled = false;
        await CloudSync.SyncAsync();
        button.IsEnabled = true;
    }

    private void BuildSortChips()
    {
        for (int i = 0; i < SortOptions.Length; i++)
        {
            var index = i;
            var chip = new Button { Text = SortOptions[i], Margin = new Thickness(0, 0, 8, 8) };
            chip.Clicked += (_, _) =>
            {
                _sortIndex = index;
                _shown = PageSize;
                RenderProperties();
            };
            _sortButtons.Add(chip);
            SortChips.Add(chip);
        }
    }

    private void OnSearchTextChanged(object? sender, TextChangedEventArgs e)
    {
        _shown = PageSize;
        RenderProperties();
    }

    private void OnClearSearchClicked(object? sender, EventArgs e) => SearchEntry.Text = string.Empty;

    /// <summary>Return opens the building typed in full, or checks public records for a new address.</summary>
    private async void OnSearchCompleted(object? sender, EventArgs e)
    {
        var query = SearchEntry.Text?.Trim() ?? "";
        if (query.Length == 0)
            return;
        if (PropertyStore.FindByAddress(query) is { } property)
            await Navigation.PushAsync(new PropertyDetailPage(property));
        else if (_checkRecords is { } check)
            await check();
    }

    private IEnumerable<LandlordProperty> ApplySort(IEnumerable<LandlordProperty> items) => _sortIndex switch
    {
        // Properties without a score always sink to the bottom when sorting by rating.
        1 => items.OrderBy(p => !p.GetSummary().HasScore).ThenBy(p => p.GetSummary().OverallAverage),
        2 => items.OrderByDescending(p => p.Reviews.Count),
        3 => items.OrderBy(p => p.PropertyAddress, StringComparer.OrdinalIgnoreCase),
        _ => items.OrderByDescending(p => p.GetSummary().OverallAverage).ThenByDescending(p => p.Reviews.Count)
    };

    private void RenderProperties()
    {
        for (int i = 0; i < _sortButtons.Count; i++)
            _sortButtons[i].SetChip(i == _sortIndex);

        var query = SearchEntry.Text?.Trim() ?? "";
        ClearButton.IsVisible = query.Length > 0;
        RenderRecent();

        _checkRecords = null;
        var all = PropertyStore.Properties;
        StatsLabel.IsVisible = all.Count > 0;
        StatsLabel.Text = $"{all.Count} propert{(all.Count == 1 ? "y" : "ies")}  •  " +
                          $"{RatingUi.Plural(all.Sum(p => p.Reviews.Count), "review")} from renters";

        var matches = ApplySort(PropertyStore.Search(query)).ToList();
        ResultCountLabel.Text = query.Length == 0
            ? "All properties"
            : $"{matches.Count} result{(matches.Count == 1 ? "" : "s")} for “{query}”";
        ResultCountLabel.IsVisible = query.Length > 0 || all.Count > 0;
        SortChips.IsVisible = matches.Count > 1;

        ResultsContainer.Children.Clear();

        // Landlords whose name matches the search get their own chips above the property results.
        var landlords = PropertyStore.SearchLandlords(query);
        if (landlords.Count > 0)
        {
            var row = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap, AlignItems = Microsoft.Maui.Layouts.FlexAlignItems.Center };
            row.Add(new Label { Text = "Landlords:", FontSize = 13, FontFamily = "OpenSansSemibold", Margin = new Thickness(0, 0, 10, 8) });
            foreach (var (name, count) in landlords.Take(6))
            {
                var chip = new Button
                {
                    Text = $"🏢  {name}  ·  {count}  ›",
                    Style = RatingUi.Style("SecondaryButton"),
                    Margin = new Thickness(0, 0, 8, 8)
                };
                chip.Clicked += async (_, _) => await Navigation.PushAsync(new LandlordPage(name));
                row.Add(chip);
            }
            ResultsContainer.Add(row);
        }

        if (matches.Count == 0)
        {
            ResultsContainer.Add(BuildNoMatchesCard(query));
            return;
        }

        ResultsContainer.Add(BuildResultList(matches));

        // "15 Main St" also matches "115 Main St": a partial match must not hide the lookup for the address typed.
        if (PropertyStore.LooksLikeAddress(query) && PropertyStore.FindByAddress(query) is null)
            ResultsContainer.Add(BuildOtherAddressCard(query));
    }

    // Building a card for every listing on each keystroke would freeze the app once there are thousands.
    private const int PageSize = 30;
    private int _shown = PageSize;

    private View BuildResultList(List<LandlordProperty> matches)
    {
        var list = new VerticalStackLayout { Spacing = 12 };
        var more = new Button { Style = RatingUi.Style("SecondaryButton"), HorizontalOptions = LayoutOptions.Center };
        var added = 0;
        void AddCards()
        {
            list.Remove(more);
            foreach (var prop in matches.Take(_shown).Skip(added))
                list.Add(PropertyCards.Build(prop, Navigation));
            added = Math.Min(_shown, matches.Count);
            if (matches.Count == added) return;
            more.Text = $"Show more  ({matches.Count - added:N0} left)";
            list.Add(more); // below the new cards, so the page doesn't jump
        }
        more.Clicked += (_, _) =>
        {
            _shown += PageSize;
            AddCards();
        };
        AddCards();
        return list;
    }

    private View BuildOtherAddressCard(string query)
    {
        var status = new HorizontalStackLayout { Spacing = 10, IsVisible = false };
        var button = new Button { Text = "🏛️  Check public records", Style = RatingUi.Style("SecondaryButton"), HorizontalOptions = LayoutOptions.Start };
        _checkRecords = () => LookUpPublicRecordsAsync(query, button, status);
        button.Clicked += async (_, _) => await LookUpPublicRecordsAsync(query, button, status);

        var stack = new VerticalStackLayout { Spacing = 8 };
        stack.Add(new Label { Text = "Not the building you meant?", FontSize = 15, FontFamily = "OpenSansSemibold" });
        stack.Add(RatingUi.Muted($"Check public records for “{query}”. Add the borough or town for the best match."));
        stack.Add(button);
        stack.Add(status);
        return RatingUi.Card(stack);
    }

    /// <summary>
    /// No reviews for this address yet. If it looks like a street address, offer to pull NYC or
    /// New Jersey public records so the renter still leaves with something useful.
    /// </summary>
    private View BuildNoMatchesCard(string query)
    {
        // First run: nothing has been searched yet, so say what to do instead of "nothing matches".
        if (query.Length == 0)
            return RatingUi.EmptyState("🏠", "Look up your building",
                "Type a street address above, like \"1520 Sedgwick Ave, Bronx\" or \"115 Bloomfield St, Hoboken, NJ\", " +
                "to see its public records and any reviews.");

        var looksLikeAddress = query.Length > 0 && char.IsDigit(query[0]);

        var stack = new VerticalStackLayout { Spacing = 10, Padding = new Thickness(10, 20) };
        stack.Add(new Label { Text = looksLikeAddress ? "🏛️" : "🔎", FontSize = 44, HorizontalOptions = LayoutOptions.Center });
        stack.Add(new Label
        {
            Text = looksLikeAddress ? "No tenant reviews for this address yet" : $"Nothing on Building Rater matches “{query}” yet",
            FontSize = 18,
            FontFamily = "OpenSansSemibold",
            HorizontalOptions = LayoutOptions.Center
        });
        stack.Add(new Label
        {
            Text = looksLikeAddress
                ? "We can still check public records. New York City: violations, 311 complaints and the registered owner. " +
                  "New Jersey: the address, plus building type, year built and number of homes where the state has them."
                : "If it's a landlord or management company, we can look up the NYC buildings registered to it. " +
                  "You can also search a street address (e.g. \"1520 Sedgwick Ave, Bronx\" or \"115 Bloomfield St, Hoboken, NJ\") or add the property yourself.",
            Style = RatingUi.Style("Muted"),
            HorizontalTextAlignment = TextAlignment.Center,
            HorizontalOptions = LayoutOptions.Center,
            MaximumWidthRequest = 560
        });

        var buttons = new FlexLayout
        {
            Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
            JustifyContent = Microsoft.Maui.Layouts.FlexJustify.Center,
            Margin = new Thickness(0, 8, 0, 0)
        };
        var status = new HorizontalStackLayout { Spacing = 10, HorizontalOptions = LayoutOptions.Center, IsVisible = false };

        if (looksLikeAddress)
        {
            var lookup = new Button { Text = "🏛️  Check public records", Style = RatingUi.Style("PrimaryButton") };
            _checkRecords = () => LookUpPublicRecordsAsync(query, buttons, status);
            lookup.Clicked += async (_, _) => await LookUpPublicRecordsAsync(query, buttons, status);
            buttons.Add(lookup);
        }
        else if (query.Length >= 3)
        {
            // Not an address: maybe it's a management company. Their NYC portfolio might still exist.
            var landlord = new Button { Text = $"🏢  Look up landlord “{query}”", Style = RatingUi.Style("PrimaryButton") };
            landlord.Clicked += async (_, _) => await Navigation.PushAsync(new LandlordPage(query));
            buttons.Add(landlord);
        }

        var add = new Button
        {
            Text = "+ Add this property",
            Style = RatingUi.Style(looksLikeAddress || query.Length >= 3 ? "SecondaryButton" : "PrimaryButton")
        };
        add.Clicked += async (_, _) =>
        {
            AddReviewPage.PendingAddress = query;
            await Shell.Current.GoToAsync("//AddReviewPage");
        };
        buttons.Add(add);

        foreach (var button in buttons.Children.OfType<View>())
            button.Margin = new Thickness(5, 0, 5, 10);
        stack.Add(buttons);
        stack.Add(status);
        return RatingUi.Card(stack);
    }

    private async Task LookUpPublicRecordsAsync(string query, View buttons, HorizontalStackLayout status)
    {
        if (!buttons.IsVisible) return; // already looking
        buttons.IsVisible = false;
        status.Children.Clear();
        status.Add(new ActivityIndicator { IsRunning = true, WidthRequest = 22, HeightRequest = 22, Color = RatingUi.Brand });
        status.Add(RatingUi.Muted("Searching public records… this can take a few seconds."));
        status.IsVisible = true;

        try
        {
            var result = await PublicRecordLookup.FindAsync(query, suggest: true);
            if (!result.Found && result.NjSuggestions is { Count: > 0 } suggestions)
            {
                // Picking none of them falls through to the "No match found" help below.
                var picked = await DisplayActionSheetAsync("Is it one of these New Jersey addresses?", "None of these", null, suggestions.ToArray());
                if (picked is not null && suggestions.Contains(picked))
                    result = await PublicRecordLookup.FindAsync(picked);
            }

            if (result.Nj is { } nj)
            {
                var building = PropertyStore.FindByAddress(nj.Building.Address)
                               ?? new LandlordProperty(NjPublicRecords.UnknownLandlord, nj.Building.Address);
                await Navigation.PushAsync(new PropertyDetailPage(building, result));
                return;
            }

            if (result.Nyc is not { } report)
            {
                await DisplayAlertAsync("No match found",
                    "We couldn't match that to a building in New York City or New Jersey. Check the street number and add the " +
                    "borough or town, e.g. \"89-14 Parsons Blvd, Queens\" or \"115 Bloomfield St, Hoboken, NJ\". " +
                    "You can also add the property yourself.", "OK");
                return;
            }

            // Reuse the listing if this building is already in the app under a slightly different spelling.
            var property = PropertyStore.FindByAddress(report.Building.Address)
                           // A registration that didn't load is unknown, not "not registered".
                           ?? new LandlordProperty(report.Registration?.DisplayLandlord ??
                                                   (report.DetailsLoaded ? "Landlord not registered" : NjPublicRecords.UnknownLandlord),
                                                   report.Building.Address);
            await Navigation.PushAsync(new PropertyDetailPage(property, result));
        }
        catch (Exception)
        {
            await DisplayAlertAsync("Couldn't reach the public records", "Check your internet connection and try again.", "OK");
        }
        finally
        {
            status.IsVisible = false;
            buttons.IsVisible = true;
        }
    }

}
