using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace HOYORedirectX.App.Services;

public static class ExeIconLoader
{
    public static ImageSource? LoadForGame(string? iconAsset, string? exePath)
    {
        if (!string.IsNullOrWhiteSpace(iconAsset))
        {
            try
            {
                var bmp = new BitmapImage(new Uri($"pack://application:,,,/{iconAsset}", UriKind.Absolute));
                bmp.Freeze();
                return bmp;
            }
            catch { }
        }

        if (!string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath))
        {
            try
            {
                using System.Drawing.Icon? icon = System.Drawing.Icon.ExtractAssociatedIcon(exePath);
                if (icon is not null)
                {
                    ImageSource src = Imaging.CreateBitmapSourceFromHIcon(
                        icon.Handle,
                        Int32Rect.Empty,
                        BitmapSizeOptions.FromWidthAndHeight(64, 64));
                    src.Freeze();
                    return src;
                }
            }
            catch { }
        }

        try
        {
            var fallback = new BitmapImage(new Uri("pack://application:,,,/Assets/icon.ico", UriKind.Absolute));
            fallback.Freeze();
            return fallback;
        }
        catch { return null; }
    }
}
