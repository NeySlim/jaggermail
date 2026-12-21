using System;
using Microsoft.UI.Xaml;

namespace Wino.Mail.WinUI.Controls;

/// <summary>
/// Icon of a place in a navigation list. Its FontFamily is WinoTileIconFontFamily or WinoTileTintIconFontFamily
/// from Styles/WinoIcons.xaml: with the colorful icon style these draw a raised tile around the pictogram, which
/// is two thirds of the glyph.
/// </summary>
public sealed partial class WinoTileFontIcon : WinoFontIcon
{
    private const string TileFontMarker = "WinoIconsTile";

    public WinoTileFontIcon()
    {
        RegisterPropertyChangedCallback(FontFamilyProperty, FontChanged);
        RegisterPropertyChangedCallback(FontSizeProperty, FontChanged);
    }

    // NavigationViewItem scales its icon into a fixed box. The negative margin makes a tile measure two thirds
    // of its size, so the box holds the pictogram and the tile overflows it by half.
    private void FontChanged(DependencyObject sender, DependencyProperty property)
    {
        if (FontFamily?.Source?.Contains(TileFontMarker, StringComparison.Ordinal) == true)
            Margin = new Thickness(-FontSize / 6);
        else
            ClearValue(MarginProperty);
    }
}
