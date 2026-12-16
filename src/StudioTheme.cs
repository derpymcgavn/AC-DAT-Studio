using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Interop;
using System.Runtime.InteropServices;

namespace ACAssetTool;

/// <summary>Shared native-WPF theme. No external UI/runtime dependency.</summary>
public static class StudioTheme
{
    private static readonly Dictionary<string,string> Colors=new()
    {
        ["WindowBg"]="#10151F",["Panel"]="#171F2D",["PanelRaised"]="#202B3B",
        ["Text"]="#EDF3FA",["Muted"]="#A4B2C6",["Border"]="#334256",
        ["Accent"]="#56D9C4",["AccentText"]="#102E2A"
    };
    private static readonly Dictionary<string,SolidColorBrush> Brushes=Colors.ToDictionary(p=>p.Key,p=>
    {
        var brush=new SolidColorBrush((Color)ColorConverter.ConvertFromString(p.Value));brush.Freeze();return brush;
    });
    private static ResourceDictionary? resources;
    private static ResourceDictionary Resources=>resources??=(ResourceDictionary)XamlReader.Parse(Xaml);
    public static Brush Brush(string name)=>Brushes.TryGetValue(name,out var brush)?brush:throw new ArgumentException("Unknown studio color: "+name);
    public static Style PrimaryButton=>(Style)Resources["StudioPrimaryButton"];
    public static void Apply(Window window)
    {
        ApplyTo(window);window.Background=Brush("WindowBg");window.Foreground=Brush("Text");
        window.FontFamily=new FontFamily("Segoe UI");window.FontSize=13;
        window.SourceInitialized+=(_,_)=>{try{int enabled=1;DwmSetWindowAttribute(new WindowInteropHelper(window).Handle,20,ref enabled,sizeof(int));}catch(DllNotFoundException){}catch(EntryPointNotFoundException){}};
    }
    [DllImport("dwmapi.dll")]private static extern int DwmSetWindowAttribute(nint window,int attribute,ref int value,int size);
    public static void ApplyTo(FrameworkElement element)
    {
        if(!element.Resources.MergedDictionaries.Contains(Resources))element.Resources.MergedDictionaries.Add(Resources);
        element.UseLayoutRounding=true;element.SnapsToDevicePixels=true;
        element.SetValue(TextElement.ForegroundProperty,Brush("Text"));
        element.SetValue(TextElement.FontFamilyProperty,new FontFamily("Segoe UI"));
        element.SetValue(TextElement.FontSizeProperty,13d);
        TextOptions.SetTextFormattingMode(element,TextFormattingMode.Display);
    }
    private const string Xaml="""
    <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
      <SolidColorBrush x:Key="StudioWindow" Color="#10151F"/>
      <SolidColorBrush x:Key="StudioPanel" Color="#171F2D"/>
      <SolidColorBrush x:Key="StudioRaised" Color="#202B3B"/>
      <SolidColorBrush x:Key="StudioText" Color="#EDF3FA"/>
      <SolidColorBrush x:Key="StudioMuted" Color="#A4B2C6"/>
      <SolidColorBrush x:Key="StudioBorder" Color="#334256"/>
      <SolidColorBrush x:Key="StudioAccent" Color="#56D9C4"/>
      <Style TargetType="Button">
        <Setter Property="MinHeight" Value="32"/>
        <Setter Property="Foreground" Value="{StaticResource StudioText}"/>
        <Setter Property="Background" Value="{StaticResource StudioRaised}"/>
        <Setter Property="BorderBrush" Value="{StaticResource StudioBorder}"/>
        <Setter Property="BorderThickness" Value="1"/>
        <Setter Property="Padding" Value="12,8"/>
        <Setter Property="FontSize" Value="13"/>
        <Setter Property="Cursor" Value="Hand"/>
        <Setter Property="HorizontalContentAlignment" Value="Center"/>
        <Setter Property="VerticalContentAlignment" Value="Center"/>
        <Setter Property="Template">
          <Setter.Value>
            <ControlTemplate TargetType="Button">
              <Border x:Name="Face" CornerRadius="7" Background="{TemplateBinding Background}"
                      BorderBrush="{TemplateBinding BorderBrush}" BorderThickness="{TemplateBinding BorderThickness}"
                      Padding="{TemplateBinding Padding}">
                <ContentPresenter HorizontalAlignment="{TemplateBinding HorizontalContentAlignment}"
                                  VerticalAlignment="{TemplateBinding VerticalContentAlignment}" RecognizesAccessKey="True"/>
              </Border>
              <ControlTemplate.Triggers>
                <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Face" Property="BorderBrush" Value="{StaticResource StudioAccent}"/></Trigger>
                <Trigger Property="IsPressed" Value="True"><Setter TargetName="Face" Property="Opacity" Value="0.75"/></Trigger>
                <Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="Face" Property="BorderBrush" Value="{StaticResource StudioAccent}"/></Trigger>
                <Trigger Property="IsEnabled" Value="False"><Setter TargetName="Face" Property="Opacity" Value="0.38"/></Trigger>
              </ControlTemplate.Triggers>
            </ControlTemplate>
          </Setter.Value>
        </Setter>
      </Style>
      <Style x:Key="StudioPrimaryButton" TargetType="Button" BasedOn="{StaticResource {x:Type Button}}">
        <Setter Property="Background" Value="{StaticResource StudioAccent}"/>
        <Setter Property="Foreground" Value="#102E2A"/>
        <Setter Property="BorderBrush" Value="{StaticResource StudioAccent}"/>
        <Setter Property="FontWeight" Value="SemiBold"/>
      </Style>
      <Style TargetType="TextBox">
        <Setter Property="MinHeight" Value="32"/>
        <Setter Property="Foreground" Value="{StaticResource StudioText}"/>
        <Setter Property="Background" Value="{StaticResource StudioWindow}"/>
        <Setter Property="BorderBrush" Value="{StaticResource StudioBorder}"/>
        <Setter Property="BorderThickness" Value="1"/>
        <Setter Property="Padding" Value="9,7"/>
        <Setter Property="CaretBrush" Value="{StaticResource StudioText}"/>
        <Setter Property="SelectionBrush" Value="#387A78"/>
        <Setter Property="VerticalContentAlignment" Value="Center"/>
        <Setter Property="Template">
          <Setter.Value>
            <ControlTemplate TargetType="TextBox">
              <Border x:Name="Field" CornerRadius="6" Background="{TemplateBinding Background}"
                      BorderBrush="{TemplateBinding BorderBrush}" BorderThickness="{TemplateBinding BorderThickness}">
                <ScrollViewer x:Name="PART_ContentHost" Margin="{TemplateBinding Padding}"/>
              </Border>
              <ControlTemplate.Triggers>
                <Trigger Property="IsKeyboardFocusWithin" Value="True"><Setter TargetName="Field" Property="BorderBrush" Value="{StaticResource StudioAccent}"/></Trigger>
                <Trigger Property="IsEnabled" Value="False"><Setter TargetName="Field" Property="Opacity" Value="0.45"/></Trigger>
              </ControlTemplate.Triggers>
            </ControlTemplate>
          </Setter.Value>
        </Setter>
      </Style>
      <Style TargetType="ComboBoxItem">
        <Setter Property="Foreground" Value="{StaticResource StudioText}"/>
        <Setter Property="Padding" Value="10,7"/>
        <Setter Property="HorizontalContentAlignment" Value="Stretch"/>
        <Setter Property="Template">
          <Setter.Value>
            <ControlTemplate TargetType="ComboBoxItem">
              <Border x:Name="Item" CornerRadius="4" Padding="{TemplateBinding Padding}" Background="Transparent">
                <ContentPresenter/>
              </Border>
              <ControlTemplate.Triggers>
                <Trigger Property="IsHighlighted" Value="True"><Setter TargetName="Item" Property="Background" Value="#2C3B4D"/></Trigger>
                <Trigger Property="IsSelected" Value="True"><Setter TargetName="Item" Property="Background" Value="#254C4B"/></Trigger>
              </ControlTemplate.Triggers>
            </ControlTemplate>
          </Setter.Value>
        </Setter>
      </Style>
      <Style TargetType="ComboBox">
        <Setter Property="Foreground" Value="{StaticResource StudioText}"/>
        <Setter Property="Background" Value="{StaticResource StudioRaised}"/>
        <Setter Property="BorderBrush" Value="{StaticResource StudioBorder}"/>
        <Setter Property="Padding" Value="10,7"/>
        <Setter Property="MinHeight" Value="32"/>
        <Setter Property="ScrollViewer.CanContentScroll" Value="True"/>
        <Setter Property="VirtualizingPanel.IsVirtualizing" Value="True"/>
        <Setter Property="VirtualizingPanel.VirtualizationMode" Value="Recycling"/>
        <Setter Property="ItemsPanel"><Setter.Value><ItemsPanelTemplate><VirtualizingStackPanel/></ItemsPanelTemplate></Setter.Value></Setter>
        <Setter Property="Template">
          <Setter.Value>
            <ControlTemplate TargetType="ComboBox">
              <Grid>
                <ToggleButton x:Name="Toggle" Focusable="False" ClickMode="Press"
                              IsChecked="{Binding IsDropDownOpen, RelativeSource={RelativeSource TemplatedParent}, Mode=TwoWay}">
                  <ToggleButton.Template>
                    <ControlTemplate TargetType="ToggleButton">
                      <Border x:Name="Face" CornerRadius="6" Background="{StaticResource StudioRaised}" BorderBrush="{StaticResource StudioBorder}" BorderThickness="1"/>
                      <ControlTemplate.Triggers>
                        <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Face" Property="BorderBrush" Value="{StaticResource StudioAccent}"/></Trigger>
                      </ControlTemplate.Triggers>
                    </ControlTemplate>
                  </ToggleButton.Template>
                </ToggleButton>
                <ContentPresenter Margin="10,7,28,7" VerticalAlignment="Center" IsHitTestVisible="False"
                                  Content="{TemplateBinding SelectionBoxItem}"
                                  ContentTemplate="{TemplateBinding SelectionBoxItemTemplate}"
                                  ContentTemplateSelector="{TemplateBinding ItemTemplateSelector}"
                                  ContentStringFormat="{TemplateBinding SelectionBoxItemStringFormat}"/>
                <Path Data="M 0 0 L 4 4 L 8 0" Stroke="{StaticResource StudioMuted}" StrokeThickness="1.5"
                      HorizontalAlignment="Right" VerticalAlignment="Center" Margin="0,0,11,0" IsHitTestVisible="False"/>
                <Popup x:Name="PART_Popup" Placement="Bottom" AllowsTransparency="True" Focusable="False"
                       IsOpen="{TemplateBinding IsDropDownOpen}" PopupAnimation="Fade">
                  <Border Background="{StaticResource StudioRaised}" BorderBrush="{StaticResource StudioBorder}" BorderThickness="1"
                          CornerRadius="7" Padding="4" MinWidth="{Binding ActualWidth, RelativeSource={RelativeSource TemplatedParent}}" MaxHeight="350">
                    <ScrollViewer CanContentScroll="True" VerticalScrollBarVisibility="Auto"><ItemsPresenter/></ScrollViewer>
                  </Border>
                </Popup>
              </Grid>
              <ControlTemplate.Triggers>
                <Trigger Property="IsEnabled" Value="False"><Setter Property="Opacity" Value="0.4"/></Trigger>
              </ControlTemplate.Triggers>
            </ControlTemplate>
          </Setter.Value>
        </Setter>
      </Style>
      <Style TargetType="ListBox">
        <Setter Property="Foreground" Value="{StaticResource StudioText}"/>
        <Setter Property="Background" Value="{StaticResource StudioPanel}"/>
        <Setter Property="BorderThickness" Value="0"/>
        <Setter Property="ScrollViewer.CanContentScroll" Value="True"/>
        <Setter Property="VirtualizingPanel.IsVirtualizing" Value="True"/>
        <Setter Property="VirtualizingPanel.VirtualizationMode" Value="Recycling"/>
      </Style>
      <Style TargetType="ListBoxItem">
        <Setter Property="Padding" Value="10,8"/>
        <Setter Property="Margin" Value="3,2"/>
        <Setter Property="Foreground" Value="{StaticResource StudioText}"/>
        <Setter Property="HorizontalContentAlignment" Value="Stretch"/>
        <Setter Property="Template">
          <Setter.Value>
            <ControlTemplate TargetType="ListBoxItem">
              <Border x:Name="Item" CornerRadius="6" Background="Transparent" Padding="{TemplateBinding Padding}">
                <ContentPresenter/>
              </Border>
              <ControlTemplate.Triggers>
                <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Item" Property="Background" Value="{StaticResource StudioRaised}"/></Trigger>
                <Trigger Property="IsSelected" Value="True"><Setter TargetName="Item" Property="Background" Value="#254C4B"/><Setter Property="Foreground" Value="{StaticResource StudioAccent}"/></Trigger>
              </ControlTemplate.Triggers>
            </ControlTemplate>
          </Setter.Value>
        </Setter>
      </Style>
      <Style TargetType="TabControl">
        <Setter Property="Background" Value="{StaticResource StudioPanel}"/>
        <Setter Property="Foreground" Value="{StaticResource StudioText}"/>
        <Setter Property="BorderThickness" Value="0"/>
        <Setter Property="Template">
          <Setter.Value>
            <ControlTemplate TargetType="TabControl">
              <Grid>
                <Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="*"/></Grid.RowDefinitions>
                <TabPanel IsItemsHost="True" Margin="0,0,0,9"/>
                <Border Grid.Row="1" Background="{TemplateBinding Background}" CornerRadius="9" Padding="5" TextElement.Foreground="{StaticResource StudioText}">
                  <ContentPresenter x:Name="PART_SelectedContentHost" ContentSource="SelectedContent"/>
                </Border>
              </Grid>
            </ControlTemplate>
          </Setter.Value>
        </Setter>
      </Style>
      <Style TargetType="TabItem">
        <Setter Property="Foreground" Value="{StaticResource StudioText}"/>
        <Setter Property="Padding" Value="10,7"/>
        <Setter Property="Template">
          <Setter.Value>
            <ControlTemplate TargetType="TabItem">
              <Border x:Name="Tab" CornerRadius="6" Padding="{TemplateBinding Padding}" Margin="2" Background="Transparent">
                <ContentPresenter x:Name="Header" ContentSource="Header" RecognizesAccessKey="True" TextElement.Foreground="{StaticResource StudioMuted}"/>
              </Border>
              <ControlTemplate.Triggers>
                <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Tab" Property="Background" Value="{StaticResource StudioRaised}"/></Trigger>
                <Trigger Property="IsSelected" Value="True"><Setter TargetName="Tab" Property="Background" Value="#254C4B"/><Setter TargetName="Header" Property="TextElement.Foreground" Value="{StaticResource StudioAccent}"/></Trigger>
              </ControlTemplate.Triggers>
            </ControlTemplate>
          </Setter.Value>
        </Setter>
      </Style>
      <Style TargetType="CheckBox">
        <Setter Property="Foreground" Value="{StaticResource StudioText}"/><Setter Property="Margin" Value="2,4"/>
        <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="CheckBox">
          <Grid><Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
            <Border x:Name="Box" Width="17" Height="17" VerticalAlignment="Center" CornerRadius="4" Background="{StaticResource StudioWindow}" BorderBrush="{StaticResource StudioBorder}" BorderThickness="1">
              <Path x:Name="Check" Data="M 3 8 L 6 11 L 12 4" Stroke="{StaticResource StudioAccent}" StrokeThickness="2" Visibility="Collapsed"/>
            </Border>
            <ContentPresenter Grid.Column="1" Margin="7,0,0,0" VerticalAlignment="Center" RecognizesAccessKey="True"/>
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property="IsChecked" Value="True"><Setter TargetName="Check" Property="Visibility" Value="Visible"/><Setter TargetName="Box" Property="Background" Value="#254C4B"/></Trigger>
            <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Box" Property="BorderBrush" Value="{StaticResource StudioAccent}"/></Trigger>
            <Trigger Property="IsEnabled" Value="False"><Setter Property="Opacity" Value="0.4"/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate></Setter.Value></Setter>
      </Style>
      <Style TargetType="Expander"><Setter Property="Foreground" Value="{StaticResource StudioText}"/><Setter Property="Background" Value="{StaticResource StudioPanel}"/></Style>
      <Style TargetType="ToolTip"><Setter Property="Foreground" Value="{StaticResource StudioText}"/><Setter Property="Background" Value="{StaticResource StudioRaised}"/><Setter Property="BorderBrush" Value="{StaticResource StudioBorder}"/><Setter Property="Padding" Value="10"/></Style>
      <Style TargetType="Slider">
        <Setter Property="MinHeight" Value="24"/>
        <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="Slider">
          <Grid Background="Transparent" Margin="5,0">
            <Track x:Name="PART_Track" Orientation="{TemplateBinding Orientation}" Minimum="{TemplateBinding Minimum}" Maximum="{TemplateBinding Maximum}"
                   IsDirectionReversed="{TemplateBinding IsDirectionReversed}" Value="{Binding Value, RelativeSource={RelativeSource TemplatedParent}, Mode=TwoWay}">
              <Track.DecreaseRepeatButton><RepeatButton Command="Slider.DecreaseLarge" Focusable="False">
                <RepeatButton.Template><ControlTemplate TargetType="RepeatButton"><Border Background="{StaticResource StudioAccent}" Height="3" CornerRadius="1.5" VerticalAlignment="Center"/></ControlTemplate></RepeatButton.Template>
              </RepeatButton></Track.DecreaseRepeatButton>
              <Track.Thumb><Thumb Width="12" Height="12">
                <Thumb.Template><ControlTemplate TargetType="Thumb">
                  <Border x:Name="Dot" Background="{StaticResource StudioAccent}" CornerRadius="6"/>
                  <ControlTemplate.Triggers><Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Dot" Property="Background" Value="{StaticResource StudioText}"/></Trigger></ControlTemplate.Triggers>
                </ControlTemplate></Thumb.Template>
              </Thumb></Track.Thumb>
              <Track.IncreaseRepeatButton><RepeatButton Command="Slider.IncreaseLarge" Focusable="False">
                <RepeatButton.Template><ControlTemplate TargetType="RepeatButton"><Border Background="{StaticResource StudioBorder}" Height="3" CornerRadius="1.5" VerticalAlignment="Center"/></ControlTemplate></RepeatButton.Template>
              </RepeatButton></Track.IncreaseRepeatButton>
            </Track>
          </Grid>
        </ControlTemplate></Setter.Value></Setter>
      </Style>
      <Style TargetType="ScrollBar">
        <Setter Property="Height" Value="11"/><Setter Property="Background" Value="{StaticResource StudioPanel}"/>
        <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="ScrollBar">
          <Grid Background="{TemplateBinding Background}">
            <Track x:Name="PART_Track" Orientation="{TemplateBinding Orientation}" IsDirectionReversed="True"
                   Minimum="{TemplateBinding Minimum}" Maximum="{TemplateBinding Maximum}" ViewportSize="{TemplateBinding ViewportSize}"
                   Value="{Binding Value, RelativeSource={RelativeSource TemplatedParent}, Mode=TwoWay}">
              <Track.DecreaseRepeatButton><RepeatButton x:Name="Back" Command="ScrollBar.PageUpCommand" Focusable="False">
                <RepeatButton.Template><ControlTemplate TargetType="RepeatButton"><Border Background="Transparent"/></ControlTemplate></RepeatButton.Template>
              </RepeatButton></Track.DecreaseRepeatButton>
              <Track.Thumb><Thumb>
                <Thumb.Template><ControlTemplate TargetType="Thumb">
                  <Border x:Name="Grip" Background="#43536A" CornerRadius="5" Margin="2"/>
                  <ControlTemplate.Triggers>
                    <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Grip" Property="Background" Value="{StaticResource StudioMuted}"/></Trigger>
                    <Trigger Property="IsDragging" Value="True"><Setter TargetName="Grip" Property="Background" Value="{StaticResource StudioAccent}"/></Trigger>
                  </ControlTemplate.Triggers>
                </ControlTemplate></Thumb.Template>
              </Thumb></Track.Thumb>
              <Track.IncreaseRepeatButton><RepeatButton x:Name="Forward" Command="ScrollBar.PageDownCommand" Focusable="False">
                <RepeatButton.Template><ControlTemplate TargetType="RepeatButton"><Border Background="Transparent"/></ControlTemplate></RepeatButton.Template>
              </RepeatButton></Track.IncreaseRepeatButton>
            </Track>
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property="Orientation" Value="Horizontal">
              <Setter TargetName="PART_Track" Property="IsDirectionReversed" Value="False"/>
              <Setter TargetName="Back" Property="Command" Value="ScrollBar.PageLeftCommand"/>
              <Setter TargetName="Forward" Property="Command" Value="ScrollBar.PageRightCommand"/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate></Setter.Value></Setter>
        <Style.Triggers><Trigger Property="Orientation" Value="Vertical"><Setter Property="Width" Value="11"/><Setter Property="Height" Value="Auto"/></Trigger></Style.Triggers>
      </Style>
    </ResourceDictionary>
    """;
}
