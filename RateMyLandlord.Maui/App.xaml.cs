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
            return new Window(new AppShell());
        }

        /// <summary>The Appearance choice from the About tab: Unspecified follows the system setting.</summary>
        public static AppTheme SavedTheme
        {
            get
            {
                try { return Enum.TryParse<AppTheme>(Preferences.Default.Get(ThemeKey, ""), out var t) ? t : AppTheme.Unspecified; }
                catch (Exception) { return AppTheme.Unspecified; }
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
