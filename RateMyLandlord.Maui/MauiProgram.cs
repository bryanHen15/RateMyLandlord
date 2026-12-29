using Microsoft.Extensions.Logging;
using Microsoft.Maui.Handlers;

namespace RateMyLandlord.Maui
{
    public static class MauiProgram
    {

        public static MauiApp CreateMauiApp()
        {
            // Address matching runs a couple of dozen patterns for every building on each search keystroke. The
            // default cache holds 15, so they would be rebuilt every time, which is about 20 times slower.
            System.Text.RegularExpressions.Regex.CacheSize = 100;

            var builder = MauiApp.CreateBuilder();
            builder
                .UseMauiApp<App>()
                .ConfigureFonts(fonts =>
                {
                    fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
                    fonts.AddFont("OpenSans-Semibold.ttf", "OpenSansSemibold");
                });

            RemoveNativeInputChrome();
            AddKeyboardAccessibility();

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

#if WINDOWS
            // Pages fill in asynchronously (public records, warnings). Without this, WinUI's ScrollViewer
            // sometimes jumps down the page on its own: it scrolls to whatever control receives initial
            // keyboard focus, and "anchors" to content as cards above it change size.
            ScrollViewHandler.Mapper.AppendToMapping("NoAutoScroll", (handler, _) =>
            {
                handler.PlatformView.VerticalAnchorRatio = double.NaN;
                Microsoft.UI.Xaml.Controls.ScrollViewer.SetBringIntoViewOnFocusChange(handler.PlatformView, false);
            });
#endif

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

        /// <summary>
        /// 1. Cards/pills/links registered with <see cref="A11y.MakeActivatable{T}"/> become Tab stops on
        ///    Windows that Enter or Space activates, with the system focus rectangle.
        /// 2. Text fields lost their native focus outline (see above), so their rounded frame turns
        ///    indigo while they have keyboard focus, on every platform.
        /// </summary>
        private static void AddKeyboardAccessibility()
        {
            ViewHandler.ViewMapper.AppendToMapping("KeyboardActivate", (handler, view) =>
            {
#if WINDOWS
                if (view is View v && A11y.TryGetAction(v, out var action) && action is not null &&
                    handler.PlatformView is Microsoft.UI.Xaml.UIElement element && WiredForKeys.Add(element))
                {
                    element.IsTabStop = true;
                    element.UseSystemFocusVisuals = true;
                    element.KeyDown += (_, e) =>
                    {
                        if (e.Key is Windows.System.VirtualKey.Enter or Windows.System.VirtualKey.Space)
                        {
                            e.Handled = true;
                            _ = action();
                        }
                    };
                }
#endif
            });

            EntryHandler.Mapper.AppendToMapping("FocusFrame", (_, view) => HighlightFrameOnFocus(view as VisualElement));
            EditorHandler.Mapper.AppendToMapping("FocusFrame", (_, view) => HighlightFrameOnFocus(view as VisualElement));
            PickerHandler.Mapper.AppendToMapping("FocusFrame", (_, view) => HighlightFrameOnFocus(view as VisualElement));
        }

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, object> FocusWired = new();

        private static void HighlightFrameOnFocus(VisualElement? input)
        {
            if (input is null || FocusWired.TryGetValue(input, out _))
                return;
            FocusWired.Add(input, new object());

            input.Focused += (_, _) =>
            {
                if (input.Parent is Border frame)
                {
                    frame.StrokeThickness = 2;
                    frame.ThemedBrush(Border.StrokeProperty, "Primary", "PrimaryDark");
                }
            };
            input.Unfocused += (_, _) =>
            {
                if (input.Parent is Border frame)
                    frame.StrokeThickness = 0;
            };
        }

#if WINDOWS
        private static readonly HashSet<Microsoft.UI.Xaml.UIElement> WiredForKeys = new(ReferenceEqualityComparer.Instance);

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
