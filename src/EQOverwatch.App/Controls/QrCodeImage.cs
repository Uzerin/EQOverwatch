using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QRCoder;

namespace EQOverwatch.App.Controls;

/// <summary>Shows <see cref="Text"/> as a QR code (dark on white, so phone cameras read it on the dark theme too).</summary>
public sealed class QrCodeImage : Image
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(QrCodeImage), new PropertyMetadata(null, (d, _) => ((QrCodeImage)d).Draw()));

    public QrCodeImage()
    {
        Stretch = Stretch.Uniform;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.NearestNeighbor);
    }

    public string? Text
    {
        get => (string?)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    private void Draw() => Source = Render(Text);

    /// <summary>The QR code of <paramref name="text"/> as a frozen bitmap, or null for no text.</summary>
    public static BitmapSource? Render(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        using var generator = new QRCodeGenerator();
        using QRCodeData data = generator.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
        byte[] png = new PngByteQRCode(data).GetGraphic(8);
        var image = new BitmapImage();
        using (var stream = new MemoryStream(png))
        {
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = stream;
            image.EndInit();
        }

        image.Freeze();
        return image;
    }
}
