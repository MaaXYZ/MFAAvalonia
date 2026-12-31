using System;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Svg.Skia;
using FluentIcons.Avalonia.Fluent;
using FluentIcons.Common;
using MFAAvalonia.Helper;
using SkiaSharp;

namespace MFAAvalonia.Extensions.MfaUI;

internal static class PageIconFactory
{
    public static Control Create(string? value, ExtensionPage page)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                if (value.StartsWith("fluent:", StringComparison.OrdinalIgnoreCase))
                {
                    var parts = value.Split(':');
                    if (!Enum.TryParse<Icon>(parts[1], true, out var icon) || !Enum.IsDefined(icon))
                        throw new InvalidDataException(value);
                    return new FluentIcon { Icon = icon, IconVariant = parts.Length > 2 && parts[2] == "Filled"
                        ? IconVariant.Filled : IconVariant.Regular };
                }
                if (value.StartsWith("emoji:")) return new Viewbox { Child = new TextBlock { Text = value[6..] } };
                if (value.StartsWith("path:")) return new PathIcon { Data = Geometry.Parse(value[5..]) };
                var file = page.ResolveFile(AppPaths.DataRoot, value, LanguageHelper.CurrentLanguage);
                using var stream = File.OpenRead(file);
                if (stream.Length > 4 * 1024 * 1024) throw new InvalidDataException("Icon exceeds 4 MiB");
                var image = Path.GetExtension(file).Equals(".svg", StringComparison.OrdinalIgnoreCase)
                    ? LoadSvg(stream) : LoadBitmap(stream);
                if (page.Icon.Tint == true)
                {
                    var mask = new Image { Source = image, Width = 48, Height = 48 };
                    return new MaskIcon { OpacityMask = new VisualBrush(mask) { Stretch = Stretch.Uniform } };
                }
                return new Image { Source = image, Stretch = Stretch.Uniform };
            }
        }
        catch (Exception ex) { LoggerHelper.Warning($"mfa.json icon {value}: {ex.Message}"); }
        return new FluentIcon { Icon = Icon.Apps };
    }

    // Inherit the menu foreground, including its selected and disabled states.
    private sealed class MaskIcon : TemplatedControl
    {
        static MaskIcon() => AffectsRender<MaskIcon>(ForegroundProperty);

        public override void Render(DrawingContext context)
        {
            if (Foreground != null) context.FillRectangle(Foreground, new(Bounds.Size));
        }
    }

    private static IImage LoadBitmap(Stream stream)
    {
        using var codec = SKCodec.Create(stream);
        if (codec == null || codec.Info.Width > 2048 || codec.Info.Height > 2048)
            throw new InvalidDataException("Invalid or oversized icon");
        using var pixels = SKBitmap.Decode(codec);
        using var png = pixels.Encode(SKEncodedImageFormat.Png, 100);
        using var encoded = png.AsStream();
        if (pixels.Width > 128 && pixels.Width >= pixels.Height) return Bitmap.DecodeToWidth(encoded, 128);
        if (pixels.Height > 128) return Bitmap.DecodeToHeight(encoded, 128);
        return new Bitmap(encoded);
    }

    private static IImage LoadSvg(Stream stream)
    {
        using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
        var svg = XElement.Load(reader);
        // Sidebar icons are static vectors, not documents with external dependencies.
        if (svg.Name.LocalName != "svg" || svg.DescendantsAndSelf().Any(e =>
                e.Name.LocalName is "image" or "script" or "foreignObject" or "feImage" or "style" ||
                e.Attributes().Any(a => a.Name.LocalName == "href" && !a.Value.StartsWith('#') ||
                    a.Value.Contains("url(", StringComparison.OrdinalIgnoreCase) && !a.Value.Contains("url(#"))))
            throw new InvalidDataException("Unsupported SVG content");
        using var clean = new MemoryStream();
        svg.Save(clean);
        clean.Position = 0;
        return new SvgImage { Source = SvgSource.LoadFromStream(clean) };
    }
}
