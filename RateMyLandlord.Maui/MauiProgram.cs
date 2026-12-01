using Microsoft.Extensions.Logging;
using Microsoft.Maui.Handlers;

namespace RateMyLandlord.Maui
{
    public static class MauiProgram
    {
        public static MauiApp CreateMauiApp()
        {
            var builder = MauiApp.CreateBuilder();
            builder
                .UseMauiApp<App>()
                .ConfigureFonts(fonts =>
                {
                    fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
                    fonts.AddFont("OpenSans-Semibold.ttf", "OpenSansSemibold");
                });

            RemoveNativeInputChrome();

#if DEBUG
            builder.Logging.AddDebug();
#endif

            return builder.Build();
        }

        /// <summary>
        /// Inputs sit inside our own rounded "InputFrame" borders, so strip the platform's
        /// default underline (Android) and box/focus border (Windows).
        /// </summary>
        private static void RemoveNativeInputChrome()
        {
            EntryHandler.Mapper.AppendToMapping("Borderless", (handler, _) =>
            {
#if ANDROID
                handler.PlatformView.BackgroundTintList =
                    Android.Content.Res.ColorStateList.ValueOf(Android.Graphics.Color.Transparent);
#elif WINDOWS
                StripWindowsTextBox(handler.PlatformView);
#endif
            });

            EditorHandler.Mapper.AppendToMapping("Borderless", (handler, _) =>
            {
#if ANDROID
                handler.PlatformView.BackgroundTintList =
                    Android.Content.Res.ColorStateList.ValueOf(Android.Graphics.Color.Transparent);
#elif WINDOWS
                StripWindowsTextBox(handler.PlatformView);
#endif
            });

            PickerHandler.Mapper.AppendToMapping("Borderless", (handler, _) =>
            {
#if ANDROID
                handler.PlatformView.BackgroundTintList =
                    Android.Content.Res.ColorStateList.ValueOf(Android.Graphics.Color.Transparent);
#elif WINDOWS
                handler.PlatformView.BorderThickness = new Microsoft.UI.Xaml.Thickness(0);
                handler.PlatformView.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
                handler.PlatformView.HorizontalAlignment = Microsoft.UI.Xaml.HorizontalAlignment.Stretch;
#endif
            });
        }

#if WINDOWS
        private static void StripWindowsTextBox(Microsoft.UI.Xaml.Controls.TextBox textBox)
        {
            textBox.BorderThickness = new Microsoft.UI.Xaml.Thickness(0);

            // The mapper can run more than once per control; WinUI throws if a resource key is re-inserted.
            foreach (var key in new[] { "TextControlBackgroundFocused", "TextControlBackgroundPointerOver",
                                        "TextControlBorderBrushFocused", "TextControlBorderBrushPointerOver" })
            {
                if (!textBox.Resources.ContainsKey(key))
                    textBox.Resources.Add(key, new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent));
            }
        }
#endif
    }
}
