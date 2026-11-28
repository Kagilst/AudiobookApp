using System;
using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Storage;
using Windows.UI;
using WinRT.Interop;

namespace AudiobookApp.Services
{
    /// <summary>
    /// App-wide light/dark theme. Null override follows Windows settings.
    /// </summary>
    public static class AppThemeService
    {
        private const string SettingKey = "AppColorTheme";

        // Win32 / DWM — helps caption button glyphs / window chrome on Win11.
        // Win10 ignores caption color attrs; the app uses an extended title bar instead.
        private const int DwmwaUseImmersiveDarkMode = 20;
        private const int DwmwaBorderColor = 34;
        private const int DwmwaCaptionColor = 35;
        private const int DwmwaTextColor = 36;

        private const uint DarkCaptionColorref = 0x00202020;
        private const uint LightCaptionColorref = 0x00F3F3F3;

        private const uint SwpNosize = 0x0001;
        private const uint SwpNomove = 0x0002;
        private const uint SwpNozorder = 0x0004;
        private const uint SwpNoactivate = 0x0010;
        private const uint SwpFramechanged = 0x0020;

        public static event Action? ThemeChanged;

        /// <summary>Null means follow Windows light/dark.</summary>
        public static bool? Override { get; private set; }

        public static void Initialize(Window window)
        {
            Override = ReadOverride();
            Apply(window);
        }

        public static void Toggle(Window window)
        {
            var nextDark = !IsEffectivelyDark(window);
            Override = nextDark;
            SaveOverride(nextDark);
            Apply(window);
            ThemeChanged?.Invoke();
        }

        public static void Apply(Window window)
        {
            if (window.Content is FrameworkElement root)
            {
                root.RequestedTheme = Override switch
                {
                    true => ElementTheme.Dark,
                    false => ElementTheme.Light,
                    _ => ElementTheme.Default
                };
            }

            var isDark = IsEffectivelyDark(window);
            ApplyTitleBar(window, isDark);

            // Caption button colors can lag one frame behind RequestedTheme.
            var queue = window.DispatcherQueue;
            if (queue != null)
            {
                queue.TryEnqueue(DispatcherQueuePriority.Low, () =>
                {
                    ApplyTitleBar(window, IsEffectivelyDark(window));
                });
            }
        }

        public static string ToggleButtonLabel(Window? window = null) =>
            IsEffectivelyDark(window) ? "Light mode" : "Dark mode";

        public static bool IsEffectivelyDark(Window? window = null)
        {
            if (Override is bool forced)
                return forced;

            if (window?.Content is FrameworkElement root
                && root.ActualTheme == ElementTheme.Dark)
            {
                return true;
            }

            try
            {
                return Application.Current.RequestedTheme == ApplicationTheme.Dark;
            }
            catch
            {
                return false;
            }
        }

        private static void ApplyTitleBar(Window window, bool isDark)
        {
            try
            {
                var hwnd = WindowNative.GetWindowHandle(window);
                if (hwnd == IntPtr.Zero)
                    return;

                var windowId = Win32Interop.GetWindowIdFromWindow(hwnd);
                var appWindow = AppWindow.GetFromWindowId(windowId);
                var titleBar = appWindow?.TitleBar;
                if (titleBar == null)
                    return;

                try
                {
                    titleBar.PreferredTheme = isDark ? TitleBarTheme.Dark : TitleBarTheme.Light;
                }
                catch
                {
                    // Older runtimes without PreferredTheme.
                }

                var fg = isDark ? Colors.White : Colors.Black;
                var inactiveFg = isDark
                    ? Color.FromArgb(255, 160, 160, 160)
                    : Color.FromArgb(255, 96, 96, 96);
                var hover = isDark
                    ? Color.FromArgb(255, 45, 45, 45)
                    : Color.FromArgb(255, 226, 226, 226);
                var pressed = isDark
                    ? Color.FromArgb(255, 55, 55, 55)
                    : Color.FromArgb(255, 210, 210, 210);

                // Extended title bar: page background paints the caption strip. Keep
                // button chrome transparent so active/inactive never flash system black.
                titleBar.BackgroundColor = Colors.Transparent;
                titleBar.InactiveBackgroundColor = Colors.Transparent;
                titleBar.ForegroundColor = fg;
                titleBar.InactiveForegroundColor = inactiveFg;
                titleBar.ButtonBackgroundColor = Colors.Transparent;
                titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
                titleBar.ButtonForegroundColor = fg;
                titleBar.ButtonInactiveForegroundColor = inactiveFg;
                titleBar.ButtonHoverBackgroundColor = hover;
                titleBar.ButtonHoverForegroundColor = fg;
                titleBar.ButtonPressedBackgroundColor = pressed;
                titleBar.ButtonPressedForegroundColor = fg;

                var dark = isDark ? 1 : 0;
                _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int));

                // Win11-only; harmless no-ops / ignored on Win10.
                var caption = isDark ? DarkCaptionColorref : LightCaptionColorref;
                var text = isDark ? 0x00FFFFFFu : 0x00000000u;
                var border = caption;
                _ = DwmSetWindowAttribute(hwnd, DwmwaCaptionColor, ref caption, sizeof(uint));
                _ = DwmSetWindowAttribute(hwnd, DwmwaTextColor, ref text, sizeof(uint));
                _ = DwmSetWindowAttribute(hwnd, DwmwaBorderColor, ref border, sizeof(uint));

                _ = SetWindowPos(
                    hwnd,
                    IntPtr.Zero,
                    0,
                    0,
                    0,
                    0,
                    SwpNomove | SwpNosize | SwpNozorder | SwpNoactivate | SwpFramechanged);
            }
            catch
            {
                // Title bar coloring is best-effort.
            }
        }

        [DllImport("dwmapi.dll", PreserveSig = true)]
        private static extern int DwmSetWindowAttribute(
            IntPtr hwnd,
            int attribute,
            ref int value,
            int size);

        [DllImport("dwmapi.dll", PreserveSig = true)]
        private static extern int DwmSetWindowAttribute(
            IntPtr hwnd,
            int attribute,
            ref uint value,
            int size);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(
            IntPtr hWnd,
            IntPtr hWndInsertAfter,
            int x,
            int y,
            int cx,
            int cy,
            uint uFlags);

        private static bool? ReadOverride()
        {
            try
            {
                var values = ApplicationData.Current.LocalSettings.Values;
                if (values.TryGetValue(SettingKey, out var value) && value is bool dark)
                    return dark;
            }
            catch
            {
                // Follow system.
            }

            return null;
        }

        private static void SaveOverride(bool isDark)
        {
            try
            {
                ApplicationData.Current.LocalSettings.Values[SettingKey] = isDark;
            }
            catch
            {
                // Ignore persistence failures.
            }
        }
    }
}
