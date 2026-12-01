namespace RateMyLandlord.Maui;

public partial class AddReviewPage : ContentPage
{
    private const string CurrentTenant = "Current tenant";
    private const string FormerTenant = "Former tenant";

    /// <summary>Set by the search page's "Add this property" button to pre-fill the address field.</summary>
    public static string? PendingAddress { get; set; }

    private LandlordProperty? _preselected;
    private string? _tenancy;

    public AddReviewPage()
    {
        InitializeComponent();
        UpdateTenancyButtons();
    }

    public AddReviewPage(LandlordProperty preselected) : this()
    {
        _preselected = preselected;
    }

    private StarRatingView[] AllRatings => [MaintRating, CommRating, HabitRating, LeaseRating];

    protected override void OnAppearing()
    {
        base.OnAppearing();
        RefreshPicker(_preselected);

        if (!string.IsNullOrWhiteSpace(PendingAddress))
        {
            AddressEntry.Text = PendingAddress;
            PendingAddress = null;
            LandlordEntry.Focus();
        }
    }

    private void RefreshPicker(LandlordProperty? target = null)
    {
        var current = target ?? PropertyPicker.SelectedItem as LandlordProperty;
        PropertyPicker.ItemsSource = null;
        PropertyPicker.ItemsSource = PropertyStore.Properties;

        if (current is not null && PropertyStore.Properties.Contains(current))
            PropertyPicker.SelectedItem = current;
        else if (PropertyStore.Properties.Count > 0)
            PropertyPicker.SelectedIndex = 0;
    }

    private void OnTenancyClicked(object? sender, EventArgs e)
    {
        _tenancy = sender == CurrentTenantButton ? CurrentTenant : FormerTenant;
        UpdateTenancyButtons();
    }

    private void UpdateTenancyButtons()
    {
        CurrentTenantButton.Style = RatingUi.Style(_tenancy == CurrentTenant ? "ChipSelected" : "Chip");
        FormerTenantButton.Style = RatingUi.Style(_tenancy == FormerTenant ? "ChipSelected" : "Chip");
    }

    private async void OnAddPropertyClicked(object? sender, EventArgs e)
    {
        var address = AddressEntry.Text?.Trim();
        var landlord = LandlordEntry.Text?.Trim();

        if (string.IsNullOrWhiteSpace(address) || string.IsNullOrWhiteSpace(landlord))
        {
            await DisplayAlertAsync("Missing info", "Enter both a property address and a landlord/manager name.", "OK");
            return;
        }

        var existing = PropertyStore.FindByAddress(address);
        if (existing is not null)
        {
            RefreshPicker(existing);
            await DisplayAlertAsync("Already listed",
                $"{existing.DisplayTitle} is already in the app, so we selected it above. You can review it right away.", "OK");
            return;
        }

        var added = PropertyStore.AddProperty(landlord, address);

        AddressEntry.Text = string.Empty;
        LandlordEntry.Text = string.Empty;
        RefreshPicker(added);

        await DisplayAlertAsync("Property added", $"{added.DisplayTitle} is now selected above. You can leave a review right away.", "OK");
    }

    private async void OnSubmitReviewClicked(object? sender, EventArgs e)
    {
        if (PropertyPicker.SelectedItem is not LandlordProperty selected)
        {
            await DisplayAlertAsync("Select a property", "Pick a property from the dropdown first.", "OK");
            return;
        }

        var missing = AllRatings.Where(r => r.Value == 0).Select(r => r.Caption.Split("  ").Last()).ToList();
        if (missing.Count > 0)
        {
            await DisplayAlertAsync("Missing ratings", $"Please rate: {string.Join(", ", missing)}.", "OK");
            return;
        }

        if (_tenancy is null)
        {
            await DisplayAlertAsync("Your tenancy", "Let renters know whether you live there now or used to.", "OK");
            return;
        }

        PropertyStore.AddReview(
            selected,
            new TenantReview(
                MaintRating.Value,
                CommRating.Value,
                HabitRating.Value,
                LeaseRating.Value,
                ProsEntry.Text?.Trim() ?? "",
                ConsEntry.Text?.Trim() ?? "",
                _tenancy,
                DateTime.Now));

        foreach (var rating in AllRatings)
            rating.Value = 0;
        _tenancy = null;
        UpdateTenancyButtons();
        ProsEntry.Text = ConsEntry.Text = string.Empty;

        await DisplayAlertAsync("Thanks! 🎉", "Your review has been posted.", "OK");

        if (_preselected is not null)
        {
            _preselected = null;
            await Navigation.PopAsync();
        }
    }
}
