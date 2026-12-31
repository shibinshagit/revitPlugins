using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using Color = System.Windows.Media.Color;

namespace UQ.Revit.UI;

/// <summary>The UNIQUBE dark theme: colours, text helpers and control styles (buttons, text boxes, combo boxes, scroll bars).</summary>
public static class Theme
{
    static SolidColorBrush B(byte r, byte g, byte b, byte a = 255)
    {
        var x = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        x.Freeze();
        return x;
    }

    public static readonly SolidColorBrush Bg = B(0x0E, 0x16, 0x20);
    public static readonly SolidColorBrush Card = B(0x15, 0x1F, 0x2B);
    public static readonly SolidColorBrush CardBorder = B(0x23, 0x30, 0x40);
    public static readonly SolidColorBrush Field = B(0x1B, 0x27, 0x35);
    public static readonly SolidColorBrush Ink = B(0xE6, 0xEC, 0xF3);
    public static readonly SolidColorBrush Muted = B(0x80, 0x8F, 0xA1);
    public static readonly SolidColorBrush Dim = B(0x4A, 0x58, 0x6A);
    public static readonly SolidColorBrush Accent = B(0x3A, 0xB4, 0xEE);
    public static readonly SolidColorBrush AccentSoft = B(0x3A, 0xB4, 0xEE, 0x30);
    public static readonly SolidColorBrush Amber = B(0xF2, 0xB6, 0x3C);
    public static readonly SolidColorBrush AmberSoft = B(0xF2, 0xB6, 0x3C, 0x38);
    public static readonly SolidColorBrush Green = B(0x3D, 0xD6, 0x8C);
    public static readonly SolidColorBrush Red = B(0xF0, 0x5A, 0x5A);
    public static readonly SolidColorBrush Steel = B(0x3F, 0x86, 0xC4);
    public static readonly SolidColorBrush SteelLight = B(0x9C, 0xAE, 0xC2);
    public static readonly SolidColorBrush Rod = B(0xF5, 0xC8, 0x7A);
    public static readonly SolidColorBrush Paper = B(0xF2, 0xF5, 0xF8);
    public static readonly SolidColorBrush PaperInk = B(0x1F, 0x29, 0x37);
    public static readonly SolidColorBrush PaperMuted = B(0x8A, 0x95, 0xA3);
    public static readonly FontFamily Ui = new("Segoe UI");
    public static readonly FontFamily Mono = new("Consolas");

    /// <summary>Utilisation colour: green to 0.85, amber to 1.00, red above.</summary>
    public static Brush U(double u) => u > 1 + 1e-9 ? Red : u > 0.85 ? Amber : Green;

    public static TextBlock T(string text, double size = 13, Brush? fg = null, FontWeight? weight = null, Thickness? margin = null) => new()
    {
        Text = text, FontSize = size, Foreground = fg ?? Ink, FontWeight = weight ?? FontWeights.Normal,
        Margin = margin ?? new Thickness(0), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>Small spaced capitals: card captions such as BUILD LOG.</summary>
    public static TextBlock Caps(string text, Brush? fg = null, Thickness? margin = null)
    {
        var t = T(text.ToUpperInvariant(), 10.5, fg ?? Muted, FontWeights.SemiBold, margin);
        TextOptions.SetTextFormattingMode(t, TextFormattingMode.Display);
        t.TextWrapping = TextWrapping.NoWrap;
        return t;
    }

    public static Border CardOf(UIElement child, double pad = 18) => new()
    {
        Background = Card, BorderBrush = CardBorder, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
        Padding = new Thickness(pad), Child = child,
    };

    public static Button Btn(string text, bool primary = false)
    {
        var b = new Button { Content = text };
        if (primary) b.Style = (Style)Resources["Primary"];
        return b;
    }

    /// <summary>A utilisation bar: track, fill to min(u, 1) and the value.</summary>
    public static Grid Bar(double u, double width = 170)
    {
        var g = new Grid { Width = width, Height = 7, VerticalAlignment = VerticalAlignment.Center };
        g.Children.Add(new Border { Background = Field, CornerRadius = new CornerRadius(3.5) });
        g.Children.Add(new Border
        {
            Background = U(u), CornerRadius = new CornerRadius(3.5), HorizontalAlignment = HorizontalAlignment.Left,
            Width = Math.Max(3, width * Math.Clamp(u, 0, 1)),
        });
        return g;
    }

    static ResourceDictionary? _res;

    /// <summary>Implicit styles for every control of a themed window.</summary>
    public static ResourceDictionary Resources => _res ??= (ResourceDictionary)XamlReader.Parse(Xaml);

    const string Xaml = """
<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <SolidColorBrush x:Key="Ink" Color="#E6ECF3"/>
  <SolidColorBrush x:Key="Field" Color="#1B2735"/>
  <SolidColorBrush x:Key="FieldHover" Color="#223142"/>
  <SolidColorBrush x:Key="Line" Color="#2A3A4D"/>
  <SolidColorBrush x:Key="Accent" Color="#3AB4EE"/>

  <Style TargetType="Button">
    <Setter Property="Foreground" Value="{StaticResource Ink}"/>
    <Setter Property="Background" Value="{StaticResource Field}"/>
    <Setter Property="BorderBrush" Value="{StaticResource Line}"/>
    <Setter Property="Padding" Value="14,7"/>
    <Setter Property="FontSize" Value="13"/>
    <Setter Property="Cursor" Value="Hand"/>
    <Setter Property="Template">
      <Setter.Value>
        <ControlTemplate TargetType="Button">
          <Border x:Name="b" Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}"
                  BorderThickness="1" CornerRadius="6" Padding="{TemplateBinding Padding}">
            <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="b" Property="BorderBrush" Value="#3AB4EE"/></Trigger>
            <Trigger Property="IsPressed" Value="True"><Setter TargetName="b" Property="Opacity" Value="0.8"/></Trigger>
            <Trigger Property="IsEnabled" Value="False"><Setter TargetName="b" Property="Opacity" Value="0.4"/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style x:Key="Primary" TargetType="Button" BasedOn="{StaticResource {x:Type Button}}">
    <Setter Property="Background" Value="#1C6E9E"/>
    <Setter Property="BorderBrush" Value="#2A8BC4"/>
    <Setter Property="Foreground" Value="White"/>
    <Setter Property="FontWeight" Value="SemiBold"/>
    <Setter Property="Padding" Value="18,8"/>
  </Style>
  <Style x:Key="Tab" TargetType="Button" BasedOn="{StaticResource {x:Type Button}}">
    <Setter Property="Padding" Value="12,5"/>
    <Setter Property="FontSize" Value="12"/>
  </Style>

  <Style TargetType="TextBox">
    <Setter Property="Foreground" Value="{StaticResource Ink}"/>
    <Setter Property="Background" Value="{StaticResource Field}"/>
    <Setter Property="BorderBrush" Value="{StaticResource Line}"/>
    <Setter Property="CaretBrush" Value="{StaticResource Ink}"/>
    <Setter Property="SelectionBrush" Value="#3AB4EE"/>
    <Setter Property="Padding" Value="8,5"/>
    <Setter Property="FontSize" Value="13"/>
    <Setter Property="Template">
      <Setter.Value>
        <ControlTemplate TargetType="TextBox">
          <Border x:Name="b" Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}" BorderThickness="1" CornerRadius="5">
            <ScrollViewer x:Name="PART_ContentHost" Margin="{TemplateBinding Padding}" VerticalAlignment="Center"/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="b" Property="BorderBrush" Value="#3AB4EE"/></Trigger>
            <Trigger Property="IsReadOnly" Value="True"><Setter Property="Foreground" Value="#808FA1"/></Trigger>
            <Trigger Property="IsEnabled" Value="False"><Setter TargetName="b" Property="Opacity" Value="0.5"/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <ControlTemplate x:Key="ComboToggle" TargetType="ToggleButton">
    <Border x:Name="b" Background="#1B2735" BorderBrush="#2A3A4D" BorderThickness="1" CornerRadius="5">
      <Path HorizontalAlignment="Right" VerticalAlignment="Center" Margin="0,0,10,0" Data="M0,0 L4,4 L8,0" Stroke="#808FA1" StrokeThickness="1.5"/>
    </Border>
    <ControlTemplate.Triggers>
      <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="b" Property="BorderBrush" Value="#3AB4EE"/></Trigger>
    </ControlTemplate.Triggers>
  </ControlTemplate>
  <Style TargetType="ComboBox">
    <Setter Property="Foreground" Value="{StaticResource Ink}"/>
    <Setter Property="FontSize" Value="13"/>
    <Setter Property="Height" Value="30"/>
    <Setter Property="Template">
      <Setter.Value>
        <ControlTemplate TargetType="ComboBox">
          <Grid>
            <ToggleButton Template="{StaticResource ComboToggle}" Focusable="False"
                          IsChecked="{Binding IsDropDownOpen, Mode=TwoWay, RelativeSource={RelativeSource TemplatedParent}}" ClickMode="Press"/>
            <ContentPresenter Margin="9,0,26,0" VerticalAlignment="Center" IsHitTestVisible="False"
                              Content="{TemplateBinding SelectionBoxItem}" ContentTemplate="{TemplateBinding SelectionBoxItemTemplate}"/>
            <Popup IsOpen="{TemplateBinding IsDropDownOpen}" Placement="Bottom" AllowsTransparency="True" Focusable="False" PopupAnimation="Fade">
              <Border Background="#18232F" BorderBrush="#2A3A4D" BorderThickness="1" CornerRadius="5" Margin="0,2,0,0"
                      MinWidth="{Binding ActualWidth, RelativeSource={RelativeSource TemplatedParent}}" MaxHeight="320">
                <ScrollViewer><ItemsPresenter/></ScrollViewer>
              </Border>
            </Popup>
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property="IsEnabled" Value="False"><Setter Property="Opacity" Value="0.5"/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style TargetType="ComboBoxItem">
    <Setter Property="Foreground" Value="{StaticResource Ink}"/>
    <Setter Property="Padding" Value="9,5"/>
    <Setter Property="Template">
      <Setter.Value>
        <ControlTemplate TargetType="ComboBoxItem">
          <Border x:Name="b" Background="Transparent" Padding="{TemplateBinding Padding}"><ContentPresenter/></Border>
          <ControlTemplate.Triggers>
            <Trigger Property="IsHighlighted" Value="True"><Setter TargetName="b" Property="Background" Value="#223142"/></Trigger>
            <Trigger Property="IsSelected" Value="True"><Setter TargetName="b" Property="Background" Value="#1C4E6E"/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style TargetType="CheckBox">
    <Setter Property="Foreground" Value="{StaticResource Ink}"/>
  </Style>

  <Style TargetType="ScrollBar">
    <Setter Property="Width" Value="8"/>
    <Setter Property="MinWidth" Value="8"/>
    <Setter Property="Template">
      <Setter.Value>
        <ControlTemplate TargetType="ScrollBar">
          <Track x:Name="PART_Track" IsDirectionReversed="True">
            <Track.Thumb>
              <Thumb>
                <Thumb.Template>
                  <ControlTemplate TargetType="Thumb"><Border Background="#2E3D50" CornerRadius="4" Margin="1"/></ControlTemplate>
                </Thumb.Template>
              </Thumb>
            </Track.Thumb>
          </Track>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
    <Style.Triggers>
      <Trigger Property="Orientation" Value="Horizontal">
        <Setter Property="Width" Value="Auto"/>
        <Setter Property="Height" Value="8"/>
        <Setter Property="MinHeight" Value="8"/>
        <Setter Property="Template">
          <Setter.Value>
            <ControlTemplate TargetType="ScrollBar">
              <Track x:Name="PART_Track">
                <Track.Thumb>
                  <Thumb>
                    <Thumb.Template>
                      <ControlTemplate TargetType="Thumb"><Border Background="#2E3D50" CornerRadius="4" Margin="1"/></ControlTemplate>
                    </Thumb.Template>
                  </Thumb>
                </Track.Thumb>
              </Track>
            </ControlTemplate>
          </Setter.Value>
        </Setter>
      </Trigger>
    </Style.Triggers>
  </Style>

  <Style TargetType="ToolTip">
    <Setter Property="Background" Value="#18232F"/>
    <Setter Property="Foreground" Value="{StaticResource Ink}"/>
    <Setter Property="BorderBrush" Value="#2A3A4D"/>
  </Style>
</ResourceDictionary>
""";
}
