using Avalonia.Platform.Storage;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using System;
using System.Linq;

namespace SukiUI.Extensions;

public static class WindowExtensions
{
    extension(Window window)
    {
        /// <summary>
        /// Gets the screen that contains the largest area of the window.
        /// </summary>
        /// <param name="window"></param>
        /// <returns></returns>
        public Screen? GetHostScreen()
        {
            if (window.Screens.ScreenCount == 0) return null;

            return window.Screens.ScreenFromWindow(window) ?? window.Screens.Primary ?? window.GetPrimaryScreen();
        }

        /// <summary>
        /// 获取主屏幕
        /// </summary>
        public Screen? GetPrimaryScreen()
        {
            foreach (var screen in window.Screens.All)
            {
                if (screen.IsPrimary)
                {
                    return screen;
                }
            }
            return window.Screens.All.FirstOrDefault();
        }

        /// <summary>
        /// Centers the window on the screen that contains the largest area of the window.
        /// </summary>
        /// <param name="window"></param>
        public void CenterOnScreen()
        {
            window.CenterOnScreen(window.GetHostScreen());
        }

        /// <summary>
        /// Centers the window on the specified screen.
        /// </summary>
        /// <param name="window"></param>
        /// <param name="screen"></param>
        public void CenterOnScreen(Screen? screen)
        {
            if (screen is null || window.WindowState != WindowState.Normal) return;

            window.Position = new PixelPoint((int)(screen.Bounds.X + screen.WorkingArea.Width / 2.0 - window.Bounds.Width / (2.0 / window.RenderScaling)),
                (int)(screen.Bounds.Y + screen.WorkingArea.Height / 2.0 - window.Bounds.Height / (2.0 / window.RenderScaling)));
        }


        /// <summary>
        /// Constrain the maximum size of the window to a ratio of the screen size.
        /// </summary>
        /// <param name="window"></param>
        /// <param name="maxWidthScreenRatio">The max width ratio from [0.0 to 1.0].</param>
        /// <param name="maxHeightScreenRatio">The max height ratio from [0.0 to 1.0].</param>
        /// <remarks><p>A ratio &lt;= 0 or a window state of [<see cref="WindowState.FullScreen"/> / <see cref="WindowState.Maximized"/>] will remove the max limit.</p>
        /// <p>A ratio of <see cref="double.NaN"/> will cause that setter size to be ignored.</p>
        /// <p>The resulting size can never be smaller than the MinWidth/MinHeight properties.</p></remarks>
        public void ConstrainMaxSizeToScreenRatio(double maxWidthScreenRatio, double maxHeightScreenRatio)
        {
            Screen? screen = null;
            WindowState? windowState = null;

            if (!double.IsNaN(maxWidthScreenRatio))
            {
                windowState = window.WindowState;
                if (maxWidthScreenRatio <= 0 || windowState is WindowState.FullScreen or WindowState.Maximized)
                {
                    window.MaxWidth = double.PositiveInfinity;
                }
                else
                {
                    screen = window.GetHostScreen();
                    if (screen is null) return;

                    var desiredMaxWidth = screen.WorkingArea.Width / window.RenderScaling * maxWidthScreenRatio;
                    window.MaxWidth = Math.Max(window.MinWidth, desiredMaxWidth);
                }
            }

            if (!double.IsNaN(maxHeightScreenRatio))
            {
                windowState ??= window.WindowState;
                if (maxHeightScreenRatio <= 0 || windowState is WindowState.FullScreen or WindowState.Maximized)
                {
                    window.MaxHeight = double.PositiveInfinity;
                }
                else
                {
                    screen ??= window.GetHostScreen();
                    if (screen is null) return;

                    var desiredMaxHeight = screen.WorkingArea.Height / window.RenderScaling * maxHeightScreenRatio;
                    window.MaxHeight = Math.Max(window.MinHeight, desiredMaxHeight);
                }
            }
        }
    }
    /// <summary>
    /// Attempts to launch the specified link as a file, directory, or URI using the associated launcher for the given
    /// window.
    /// </summary>
    /// <remarks>The method determines the type of the link and attempts to launch it accordingly. If the link
    /// does not correspond to an existing file, directory, or a valid URI, the method returns <see langword="false"/>
    /// without performing any action.</remarks>
    /// <param name="window">The window instance whose launcher is used to open the link.</param>
    /// <param name="link">The path or URI to launch. Can be a file path, directory path, or a URI. If null, empty, or whitespace, the
    /// method does nothing.</param>
    /// <returns>A task that represents the asynchronous operation. The task result is <see langword="true"/> if the link was
    /// successfully launched; otherwise, <see langword="false"/>.</returns>
    public static Task<bool> LaunchLinkAsync(this Window window, string? link)
    {
        if (string.IsNullOrWhiteSpace(link))
            return Task.FromResult(false);

        var launcher = window.Launcher;

        if (File.Exists(link))
        {
            return launcher.LaunchFileInfoAsync(new FileInfo(link!));
        }

        if (Directory.Exists(link))
        {
            return launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(link!));
        }

        if (Uri.TryCreate(link, UriKind.Absolute, out var uri))
        {
            return launcher.LaunchUriAsync(uri);
        }

        return Task.FromResult(false);
    }
}
