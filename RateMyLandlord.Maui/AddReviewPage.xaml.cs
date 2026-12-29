namespace RateMyLandlord.Maui;

public partial class AddReviewPage : ContentPage
{
    private const string CurrentTenant = "Current tenant";
    private const string FormerTenant = "Former tenant";

    /// <summary>Set by the search page's "Add this property" button to pre-fill the address field.</summary>
    public static string? PendingAddress { get; set; }

    private LandlordProperty? _preselected;
    /// <summary>Set when editing an existing review instead of writing a new one.</summary>
    private TenantReview? _editing;
    private string? _tenancy;
    private bool? _wouldRentAgain;
    private readonly HashSet<string> _tags = [];
    private readonly List<(string Tag, Button Chip)> _tagButtons = [];
    private string? _proofType;
    private FileResult? _proofFile;
    private readonly List<Button> _proofTypeButtons = [];
    /// <summary>The form as it opened, so Back only asks about discarding when something was changed.</summary>
    private string _openedWith = "";

    public AddReviewPage()
    {
        InitializeComponent();
        UpdateTenancyButtons();
        UpdateRentAgainButtons();
        BuildTagChips();
        BuildProofTypeChips();
        _openedWith = FormState();
    }

    // ---------- leaving the form (only when it was opened from a building page) ----------

    private string FormState() => string.Join('\u001f',
        string.Join(',', AllRatings.Select(r => r.Value)), _tenancy, _wouldRentAgain,
        string.Join(',', _tags.Order()), ProsEntry.Text?.Trim(), ConsEntry.Text?.Trim());

    private async void OnBackClicked(object? sender, EventArgs e) => await LeaveAsync();

    protected override bool OnBackButtonPressed()
    {
        if (_preselected is null)
            return base.OnBackButtonPressed();
        _ = LeaveAsync();
        return true;
    }

    private async Task LeaveAsync()
    {
        if (FormState() != _openedWith &&
            !await DisplayAlertAsync("Discard what you wrote?", "This review hasn't been saved.", "Discard", "Keep writing"))
            return;
        await Navigation.PopAsync();
    }

    private async void OnNotListedClicked(object? sender, EventArgs e)
    {
        if (AddPropertyCard.Parent?.Parent?.Parent is ScrollView scroll)
            await scroll.ScrollToAsync(AddPropertyCard, ScrollToPosition.Start, true);
        AddressEntry.Focus();
    }

    // ---------- Step 4: would rent again + tags ----------

    private void OnRentAgainClicked(object? sender, EventArgs e)
    {
        var answer = sender == RentAgainYesButton;
        _wouldRentAgain = _wouldRentAgain == answer ? null : answer; // tap again to clear
        UpdateRentAgainButtons();
    }

    private void UpdateRentAgainButtons()
    {
        RentAgainYesButton.Style = RatingUi.Style(_wouldRentAgain == true ? "ChipSelected" : "Chip");
        RentAgainNoButton.Style = RatingUi.Style(_wouldRentAgain == false ? "ChipSelected" : "Chip");
    }

    private void BuildTagChips()
    {
        foreach (var tag in ReviewTags.Positive.Concat(ReviewTags.Negative))
        {
            var chip = new Button
            {
                Text = (ReviewTags.IsNegative(tag) ? "⚠️  " : "👍  ") + tag,
                Margin = new Thickness(0, 0, 8, 8)
            };
            chip.Clicked += (_, _) =>
            {
                if (!_tags.Remove(tag))
                    _tags.Add(tag);
                UpdateTagChips();
            };
            _tagButtons.Add((tag, chip));
            TagChips.Add(chip);
        }
        UpdateTagChips();
    }

    private void UpdateTagChips()
    {
        foreach (var (tag, chip) in _tagButtons)
            chip.Style = RatingUi.Style(_tags.Contains(tag) ? "ChipSelected" : "Chip");
    }

    // ---------- Step 5: proof of residence ----------

    private void BuildProofTypeChips()
    {
        foreach (var (name, emoji, _) in VerificationPolicy.ProofTypes)
        {
            var chip = new Button { Text = $"{emoji}  {name}", Margin = new Thickness(0, 0, 8, 8) };
            chip.Clicked += (_, _) =>
            {
                _proofType = _proofType == name ? null : name; // tap again to unselect
                UpdateProofUi();
            };
            _proofTypeButtons.Add(chip);
            ProofTypeChips.Add(chip);
        }
        UpdateProofUi();
    }

    private void UpdateProofUi()
    {
        for (int i = 0; i < _proofTypeButtons.Count; i++)
            _proofTypeButtons[i].Style = RatingUi.Style(VerificationPolicy.ProofTypes[i].Name == _proofType ? "ChipSelected" : "Chip");

        var hint = VerificationPolicy.ProofTypes.FirstOrDefault(p => p.Name == _proofType).Hint;
        ProofHintLabel.Text = hint is null ? "" : $"Tip: {hint}. Make sure your name and the address are visible.";
        ProofHintLabel.IsVisible = hint is not null;

        RemoveFileButton.IsVisible = _proofFile is not null;
        ChooseFileButton.Text = _proofFile is null ? "📎  Choose file" : "📎  Change file";
        if (_proofFile is null)
        {
            SelectedFileLabel.Text = "PDF or photo, up to 10 MB";
            SelectedFileLabel.Style = RatingUi.Style("Muted");
        }
    }

    private async void OnChooseFileClicked(object? sender, EventArgs e)
    {
        try
        {
            var file = await FilePicker.Default.PickAsync(new PickOptions
            {
                PickerTitle = "Choose your proof of residence",
                FileTypes = VerificationPolicy.PickerFileTypes
            });
            if (file is null)
                return; // user cancelled

            long size;
            await using (var stream = await file.OpenReadAsync())
                size = stream.Length;

            var error = VerificationPolicy.Validate(file.FileName, size);
            if (error is not null)
            {
                await DisplayAlertAsync("Can't use that file", error, "OK");
                return;
            }

            _proofFile = file;
            UpdateProofUi();
            SelectedFileLabel.Text = $"📄  {file.FileName}  ({size / 1024.0 / 1024.0:0.0} MB)";
            SelectedFileLabel.Style = null;
            SelectedFileLabel.FontSize = 14;
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync("Couldn't open file", ex.Message, "OK");
        }
    }

    private void OnRemoveFileClicked(object? sender, EventArgs e)
    {
        _proofFile = null;
        UpdateProofUi();
    }

    public AddReviewPage(LandlordProperty preselected) : this()
    {
        _preselected = preselected;
        // The building is already chosen, so the ways of picking a different one are not needed.
        BackButton.IsVisible = true;
        NotListedButton.IsVisible = AddPropertyCard.IsVisible = PickerFrame.IsVisible = false;
        FixedBuildingLabel.Text = preselected.DisplayTitle;
        FixedBuildingLabel.IsVisible = true;
    }

    /// <summary>Edit an existing review: the form opens filled in and saving replaces the review.</summary>
    public AddReviewPage(LandlordProperty property, TenantReview review) : this(property)
    {
        _editing = review;
        MaintRating.Value = review.Maintenance;
        CommRating.Value = review.Communication;
        HabitRating.Value = review.Habitability;
        LeaseRating.Value = review.LeaseFairness;
        _tenancy = review.TenancyStatus is CurrentTenant or FormerTenant ? review.TenancyStatus : null;
        _wouldRentAgain = review.WouldRentAgain;
        foreach (var tag in review.Tags ?? [])
            _tags.Add(tag);
        ProsEntry.Text = review.Pros;
        ConsEntry.Text = review.Cons;

        UpdateTenancyButtons();
        UpdateRentAgainButtons();
        UpdateTagChips();
        FormTitleLabel.Text = "Edit your review";
        SubmitButton.Text = "Save changes";
        _openedWith = FormState();
        if (review.Verification != VerificationStatus.None)
            VerifyExplainer.Text = review.Verification switch
            {
                VerificationStatus.Verified => "This review already has the Verified tenant badge. Uploading a new document isn't needed.",
                VerificationStatus.Pending => "Your document is still being checked. You can replace it below if needed.",
                _ => "Your last document couldn't be verified. You can upload a different one below."
            };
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

        // Never pick a building for someone: a review would land on whichever happened to be first.
        if (current is not null && PropertyStore.Properties.Contains(current))
            PropertyPicker.SelectedItem = current;
        PropertyPicker.Title = PropertyStore.Properties.Count > 0 ? "Select your building" : "No buildings yet. Add yours below.";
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

        if (!PropertyStore.LooksLikeAddress(address)
            || !NycPublicRecords.HasOnlyAddressCharacters(PropertyStore.BuildingAddress(address)))
        {
            await DisplayAlertAsync("Check the address",
                "Start with the building number and street, for example \"1520 Sedgwick Ave, Bronx\".", "OK");
            return;
        }

        if (ReviewRules.Problem($"{PropertyStore.BuildingAddress(address)}\n{landlord}") is { } problem)
        {
            await DisplayAlertAsync("One thing to change", ReviewRules.Message(problem), "OK");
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
            await DisplayAlertAsync("Which building?", "Select your building at the top of the form. If it isn't listed, add it first.", "OK");
            return;
        }

        // One review per person per building: send people to their existing review instead.
        if (_editing is null && selected.Reviews.FirstOrDefault(r => r.IsMine) is { } existing)
        {
            if (await DisplayAlertAsync("You've already reviewed this building",
                    "Each renter gets one review per building. Do you want to edit the one you wrote?", "Edit my review", "Cancel"))
                await Navigation.PushAsync(new AddReviewPage(selected, existing));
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

        if (_wouldRentAgain is null)
        {
            await DisplayAlertAsync("Would you rent here again?", "Pick yes or no. It's the first thing other renters look at.", "OK");
            return;
        }

        if (_proofFile is not null && _proofType is null)
        {
            await DisplayAlertAsync("What did you upload?", "Pick the document type (lease, utility bill...) so we know what to check.", "OK");
            return;
        }

        if (ReviewRules.Problem($"{ProsEntry.Text}\n{ConsEntry.Text}") is { } textProblem)
        {
            await DisplayAlertAsync("One thing to change", ReviewRules.Message(textProblem), "OK");
            return;
        }

        if (UserLists.AcceptedRules < ReviewRules.Version)
        {
            if (!await DisplayAlertAsync("Before you post", ReviewRules.Summary, "I agree", "Cancel"))
                return;
            UserLists.AcceptedRules = ReviewRules.Version;
        }

        // Editing keeps the review's existing verification unless a new document is uploaded.
        var verification = _editing?.Verification ?? VerificationStatus.None;
        var proofType = _editing?.ProofType;
        if (_proofFile is not null)
        {
            try
            {
                verification = await VerificationService.SubmitAsync(_proofFile, _proofType!);
                proofType = _proofType;
            }
            catch (Exception ex)
            {
                await DisplayAlertAsync("Couldn't submit your document", ex.Message, "OK");
                return;
            }
        }

        var review = new TenantReview(
            MaintRating.Value,
            CommRating.Value,
            HabitRating.Value,
            LeaseRating.Value,
            ProsEntry.Text?.Trim() ?? "",
            ConsEntry.Text?.Trim() ?? "",
            _tenancy,
            _editing?.SubmittedOn ?? DateTime.Now,
            verification,
            verification == VerificationStatus.None ? null : proofType,
            ReviewTags.Positive.Concat(ReviewTags.Negative).Where(_tags.Contains).ToList(),
            _wouldRentAgain,
            _editing?.Id ?? Guid.NewGuid().ToString());

        if (_editing is not null)
        {
            PropertyStore.ReplaceReview(selected, _editing, review);
            SubmitButton.IsEnabled = false; // no second post while this one is being saved
            var refusedEdit = await CloudSync.UploadAsync(selected, review);
            SubmitButton.IsEnabled = true;
            await DisplayAlertAsync(refusedEdit is null ? "Review updated" : "Saved on this device only",
                refusedEdit ?? "Your changes are saved.", "OK");
            await Navigation.PopAsync();
            return;
        }

        PropertyStore.AddReview(selected, review);
        SubmitButton.IsEnabled = false; // no second post while this one is being saved
        var refused = await CloudSync.UploadAsync(selected, review);
        SubmitButton.IsEnabled = true;

        foreach (var rating in AllRatings)
            rating.Value = 0;
        _tenancy = null;
        UpdateTenancyButtons();
        _wouldRentAgain = null;
        UpdateRentAgainButtons();
        _tags.Clear();
        UpdateTagChips();
        ProsEntry.Text = ConsEntry.Text = string.Empty;
        _proofFile = null;
        _proofType = null;
        UpdateProofUi();

        await DisplayAlertAsync(refused is null ? "Thanks! 🎉" : "Saved on this device only",
            refused is not null ? refused
            : verification == VerificationStatus.Pending
                ? "Your review is posted. It will get the ✓ Verified tenant badge once your document has been checked."
                : CloudSync.IsEnabled
                    ? "Your review is saved. Other people will see it within 2 days: the delay keeps reviewers from being traced."
                    : "Your review has been posted.",
            "OK");

        if (_preselected is not null)
        {
            _preselected = null;
            await Navigation.PopAsync();
        }
    }
}
