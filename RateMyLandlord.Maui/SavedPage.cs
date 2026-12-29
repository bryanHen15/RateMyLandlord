namespace RateMyLandlord.Maui;

/// <summary>Saved buildings (♡ on a building page) plus recently viewed ones, for comparing places while apartment hunting.</summary>
public class SavedPage : ContentPage
{
    private readonly VerticalStackLayout _savedList = new() { Spacing = 12 };
    private readonly VerticalStackLayout _recentList = new() { Spacing = 12 };
    private readonly Label _savedHeader = new() { Style = RatingUi.Style("SectionTitle") };
    private readonly Grid _recentHeader = new() { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)], ColumnSpacing = 12 };

    public SavedPage()
    {
        Title = "Saved";
        Shell.SetNavBarIsVisible(this, false);
        SafeAreaEdges = new SafeAreaEdges(SafeAreaRegions.Container);

        var hero = new Border { Style = RatingUi.Style("Hero") };
        var heroStack = new VerticalStackLayout { Spacing = 8, MaximumWidthRequest = 900 };
        heroStack.Add(new Label { Text = "YOUR SHORTLIST", Style = RatingUi.Style("HeroEyebrow") });
        heroStack.Add(new Label { Text = "Saved buildings", Style = RatingUi.Style("HeroTitle") });
        heroStack.Add(new Label
        {
            Text = "Keep the places you're considering in one list, with their scores and violation warnings at a glance.",
            Style = RatingUi.Style("HeroSubtitle")
        });
        hero.Content = heroStack;

        var clearRecent = new Button { Text = "Clear", Style = RatingUi.Style("Chip"), VerticalOptions = LayoutOptions.Center };
        SemanticProperties.SetDescription(clearRecent, "Clear recently viewed");
        clearRecent.Clicked += (_, _) => UserLists.ClearRecent();
        _recentHeader.Add(new Label { Text = "Recently viewed", Style = RatingUi.Style("SectionTitle"), VerticalOptions = LayoutOptions.Center }, 0);
        _recentHeader.Add(clearRecent, 1);

        var body = new VerticalStackLayout { Padding = new Thickness(24, 24, 24, 32), Spacing = 16, MaximumWidthRequest = 948 };
        body.Add(_savedHeader);
        body.Add(_savedList);
        body.Add(new BoxView { HeightRequest = 8, Opacity = 0 });
        body.Add(_recentHeader);
        body.Add(_recentList);

        var page = new VerticalStackLayout { Spacing = 0 };
        page.Add(hero);
        page.Add(body);
        Content = new ScrollView { Content = page };

        // Only while on screen, so a page thrown away by a theme change stops listening.
        Loaded += (_, _) => Listen(true);
        Unloaded += (_, _) => Listen(false);
    }

    private void OnChanged() => MainThread.BeginInvokeOnMainThread(Render);

    private void Listen(bool on)
    {
        UserLists.Changed -= OnChanged;
        PropertyStore.Changed -= OnChanged;
        if (!on) return;
        UserLists.Changed += OnChanged;
        PropertyStore.Changed += OnChanged;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        Render();
    }

    private void Render()
    {
        var saved = UserLists.Saved;
        _savedHeader.Text = saved.Count == 0 ? "Saved" : $"Saved ({saved.Count})";
        _savedList.Children.Clear();
        if (saved.Count == 0)
        {
            _savedList.Add(RatingUi.EmptyState("♡", "Nothing saved yet",
                "Tap “♡ Save” at the top of any building page to keep it here while you look for an apartment.",
                "Find a building", () => Shell.Current.GoToAsync("//SearchPage")));
        }
        else
        {
            foreach (var building in saved)
                _savedList.Add(PropertyCards.Build(UserLists.Open(building), Navigation));
        }

        // Recently viewed, minus anything already in Saved
        var recent = UserLists.Recent.Where(r => !UserLists.IsSaved(r.Address)).ToList();
        _recentHeader.IsVisible = recent.Count > 0;
        _recentList.Children.Clear();
        foreach (var building in recent)
            _recentList.Add(PropertyCards.Build(UserLists.Open(building), Navigation));
    }
}
