namespace RateMyLandlord.Maui
{
    public partial class App : Application
    {
        private const string ThemeKey = "appearance";

        public App()
        {
            InitializeComponent();
            UserAppTheme = SavedTheme;
        }

        protected override Window CreateWindow(IActivationState? activationState)
        {
            var window = new Window(new AppShell());

            // Our own title bar (Windows / Mac): the default one follows the *system* theme, which left
            // white title text on a light frame when the app is Light and Windows is Dark.
            var titleBar = new TitleBar { Title = "Rate My Landlord", HeightRequest = 34 };
            titleBar.Themed(TitleBar.ForegroundColorProperty, "TextLight", "TextDark");
            titleBar.Themed(VisualElement.BackgroundColorProperty, "SurfaceLight", "SurfaceDark");
            window.TitleBar = titleBar;
            return window;
        }

        /// <summary>
        /// The Appearance choice from the About tab. Light until the user picks something else;
        /// Unspecified ("Match system") follows the device setting.
        /// </summary>
        public static AppTheme SavedTheme
        {
            get
            {
                try { return Enum.TryParse<AppTheme>(Preferences.Default.Get(ThemeKey, ""), out var t) ? t : AppTheme.Light; }
                catch (Exception) { return AppTheme.Light; }
            }
        }

        /// <summary>
        /// Switches light/dark/system. Pages color some elements when they're drawn, so the shell is
        /// rebuilt to redraw everything in the new theme; the user lands back on <paramref name="route"/>.
        /// </summary>
        public static async Task ApplyThemeAsync(AppTheme theme, string route)
        {
            try { Preferences.Default.Set(ThemeKey, theme.ToString()); } catch (Exception) { }
            if (Current is null) return;
            Current.UserAppTheme = theme;
            if (Current.Windows.FirstOrDefault() is { } window)
            {
                window.Page = new AppShell();
                await Shell.Current.GoToAsync(route);
            }
        }
    }
}
