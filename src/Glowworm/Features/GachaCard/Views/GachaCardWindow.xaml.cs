using Glowworm.Features.GachaCard.Models;
using Glowworm.Features.GachaCard.Services;
using Glowworm.Frameworks;
using Glowworm.Helpers;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage.Streams;
using Windows.UI;

namespace Glowworm.Features.GachaCard.Views;

public sealed partial class GachaCardWindow : WindowEx
{
    private readonly ILogger<GachaCardWindow> _logger = AppConfig.GetLogger<GachaCardWindow>();
    private readonly IGachaDataProvider _dataProvider = AppConfig.GetService<IGachaDataProvider>();
    private readonly GachaCardService _cardService = AppConfig.GetService<GachaCardService>();
    private readonly GachaCardRendererService _rendererService = AppConfig.GetService<GachaCardRendererService>();
    private readonly ProfileAvatarService _profileAvatarService = AppConfig.GetService<ProfileAvatarService>();

    private readonly GachaCardGame _initialGame;
    private readonly long? _initialUid;

    private bool _isInitializing = true;
    private CancellationTokenSource? _renderCts;
    private CancellationTokenSource? _debounceCts;
    private GachaCardData? _currentCardData;

    private IReadOnlyList<ProfileAvatarTabDescriptor> _avatarTabs = [];
    private string? _selectedAvatarSource;

    private string _color1Hex = "#0F1464";
    private string _color2Hex = "#151A38";
    private string _color3Hex = "#566ECE";

    public GachaCardWindow(GachaCardGame initialGame = GachaCardGame.Genshin, long? initialUid = null)
    {
        _initialGame = initialGame;
        _initialUid = initialUid;
        InitializeComponent();
        InitializeWindow();
    }

    private void InitializeWindow()
    {
        AppWindow.TitleBar.ExtendsContentIntoTitleBar = true;
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsResizable = true;
            presenter.IsMaximizable = true;
        }

        Title = "Gacha Card Generator";
        RootGrid.RequestedTheme = ShouldAppsUseDarkMode() ? ElementTheme.Dark : ElementTheme.Light;
        SystemBackdrop = new MicaBackdrop();
        AdaptTitleBarButtonColorToActuallTheme();
        SetIcon();
        CenterInScreen(1120, 650);
    }

    private async void RootGrid_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            _isInitializing = true;

            var games = new List<GameChoice>
            {
                new(GachaCardGame.Genshin, GachaCardGame.Genshin.GetDisplayName()),
                new(GachaCardGame.StarRail, GachaCardGame.StarRail.GetDisplayName()),
                new(GachaCardGame.ZZZ, GachaCardGame.ZZZ.GetDisplayName()),
                new(GachaCardGame.GenshinBeyond, GachaCardGame.GenshinBeyond.GetDisplayName()),
            };
            ComboBox_Game.ItemsSource = games;
            ComboBox_Game.SelectedItem = games.FirstOrDefault(x => x.Game == _initialGame) ?? games[0];

            var fonts = new List<string> { "Default (Card Fonts)" };
            fonts.AddRange(_profileAvatarService.GetInstalledFontFamilies());
            ComboBox_Font.ItemsSource = fonts;
            ComboBox_Font.SelectedIndex = 0;

            ComboBox_BeyondSource.SelectedIndex = 0;
            UpdateSwatchStates();

            LoadAccountsForSelectedGame(_initialUid);
            await RefreshProfileTabsAsync().ConfigureAwait(true);

            _isInitializing = false;
            await SchedulePreviewRenderAsync(immediate: true).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed initializing GachaCardWindow");
            SetStatus($"Initialization error: {ex.Message}", isBusy: false);
        }
    }

    private void RootGrid_Unloaded(object sender, RoutedEventArgs e)
    {
        _debounceCts?.Cancel();
        _debounceCts?.Dispose();
        _renderCts?.Cancel();
        _renderCts?.Dispose();
    }

    private GachaCardGame SelectedGame =>
        (ComboBox_Game.SelectedItem as GameChoice)?.Game ?? GachaCardGame.Genshin;

    private long SelectedUid =>
        ComboBox_Account.SelectedItem is long uid ? uid : 0;

    private int SelectedBannerType =>
        (ComboBox_Banner.SelectedItem as GachaCardBannerInfo)?.GachaType ?? 0;

    private void LoadAccountsForSelectedGame(long? preferredUid = null)
    {
        var game = SelectedGame;
        Panel_BeyondSource.Visibility = game == GachaCardGame.GenshinBeyond ? Visibility.Visible : Visibility.Collapsed;

        var uids = _dataProvider.GetAvailableUids(game).ToList();
        ComboBox_Account.ItemsSource = uids;

        if (preferredUid is > 0 && uids.Contains(preferredUid.Value))
        {
            ComboBox_Account.SelectedItem = preferredUid.Value;
        }
        else if (uids.Count > 0)
        {
            ComboBox_Account.SelectedIndex = 0;
        }
        else
        {
            ComboBox_Account.SelectedItem = null;
        }

        LoadBannersForSelectedAccount();
    }

    private void LoadBannersForSelectedAccount()
    {
        long uid = SelectedUid;
        if (uid <= 0)
        {
            ComboBox_Banner.ItemsSource = Array.Empty<GachaCardBannerInfo>();
            ComboBox_Banner.SelectedItem = null;
            return;
        }

        var banners = _dataProvider.GetBannerTypes(SelectedGame, uid).ToList();
        ComboBox_Banner.ItemsSource = banners;
        if (banners.Count > 0)
        {
            ComboBox_Banner.SelectedIndex = 0;
        }
        else
        {
            ComboBox_Banner.SelectedItem = null;
        }
    }

    private async Task RefreshProfileTabsAsync()
    {
        try
        {
            SetStatus("Loading profile catalogs...", isBusy: true);
            var previousKind = (ComboBox_ProfileSource.SelectedItem as ProfileAvatarTabDescriptor)?.SourceKind;
            var tabs = await _profileAvatarService.GetSelectorTabsAsync(SelectedGame, _dataProvider).ConfigureAwait(true);
            _avatarTabs = tabs.Where(t => t.IsVisible).ToList();

            ComboBox_ProfileSource.ItemsSource = _avatarTabs;
            if (_avatarTabs.Count > 0)
            {
                var match = previousKind is not null
                    ? _avatarTabs.FirstOrDefault(t => t.SourceKind == previousKind.Value)
                    : null;
                ComboBox_ProfileSource.SelectedItem = match ?? _avatarTabs[0];
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed loading profile selector tabs");
        }
        finally
        {
            SetStatus("Ready", isBusy: false);
        }
    }

    private async void ComboBox_Game_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing) return;

        bool wasInit = _isInitializing;
        _isInitializing = true;
        try
        {
            LoadAccountsForSelectedGame();
            await RefreshProfileTabsAsync().ConfigureAwait(true);
        }
        finally
        {
            _isInitializing = wasInit;
        }

        await SchedulePreviewRenderAsync(immediate: true).ConfigureAwait(true);
    }

    private async void ComboBox_Account_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing) return;

        bool wasInit = _isInitializing;
        _isInitializing = true;
        try
        {
            LoadBannersForSelectedAccount();
        }
        finally
        {
            _isInitializing = wasInit;
        }

        await SchedulePreviewRenderAsync(immediate: true).ConfigureAwait(true);
    }

    private async void ComboBox_Banner_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing) return;
        await SchedulePreviewRenderAsync(immediate: true).ConfigureAwait(true);
    }

    private async void ComboBox_BeyondSource_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing) return;
        await SchedulePreviewRenderAsync(immediate: true).ConfigureAwait(true);
    }

    private async void Toggle_ShowProfilePicture_Toggled(object sender, RoutedEventArgs e)
    {
        if (Panel_ProfileOptions != null)
        {
            Panel_ProfileOptions.Visibility = Toggle_ShowProfilePicture.IsOn ? Visibility.Visible : Visibility.Collapsed;
        }
        if (_isInitializing) return;
        await SchedulePreviewRenderAsync(immediate: true).ConfigureAwait(true);
    }

    private async void TextBox_Username_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isInitializing) return;
        await SchedulePreviewRenderAsync(immediate: false).ConfigureAwait(true);
    }

    private void ComboBox_ProfileSource_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing) return;
        if (ComboBox_ProfileSource.SelectedItem is ProfileAvatarTabDescriptor tab &&
            tab.SourceKind == ProfileAvatarSourceKind.UidLookup)
        {
            _ = SchedulePreviewRenderAsync(immediate: true);
        }
    }

    private async void Button_PickAvatar_Click(object sender, RoutedEventArgs e)
    {
        if (ComboBox_ProfileSource.SelectedItem is not ProfileAvatarTabDescriptor tab)
        {
            return;
        }

        if (tab.SourceKind == ProfileAvatarSourceKind.CustomFile)
        {
            string? file = await FileDialogHelper.PickSingleFileAsync(
                WindowHandle,
                ("Image", ".png"),
                ("JPEG", ".jpg"),
                ("JPEG", ".jpeg"),
                ("WebP", ".webp")).ConfigureAwait(true);

            if (!string.IsNullOrWhiteSpace(file))
            {
                _selectedAvatarSource = file;
                await SchedulePreviewRenderAsync(immediate: true).ConfigureAwait(true);
            }
            return;
        }

        if (tab.SourceKind == ProfileAvatarSourceKind.UidLookup)
        {
            _selectedAvatarSource = null;
            await SchedulePreviewRenderAsync(immediate: true).ConfigureAwait(true);
            return;
        }

        ShowAvatarPickerFlyout(tab);
    }

    private void ShowAvatarPickerFlyout(ProfileAvatarTabDescriptor tab)
    {
        var flyout = new Flyout { Placement = FlyoutPlacementMode.Right };
        var root = new StackPanel
        {
            Width = 380,
            MaxHeight = 460,
            Spacing = 12,
        };

        var gridView = new GridView
        {
            Height = 360,
            SelectionMode = ListViewSelectionMode.Single,
            IsItemClickEnabled = true,
        };

        gridView.ItemTemplate = BuildAvatarItemTemplate();
        gridView.ItemClick += async (_, args) =>
        {
            if (args.ClickedItem is ProfileAvatarEntry entry)
            {
                _selectedAvatarSource = entry.Source;
                flyout.Hide();
                await SchedulePreviewRenderAsync(immediate: true).ConfigureAwait(true);
            }
        };

        if (tab.Categories.Count > 1)
        {
            var categoryCombo = new ComboBox
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                ItemsSource = tab.Categories,
                DisplayMemberPath = nameof(ProfileAvatarCategoryGroup.Name),
                SelectedIndex = 0,
            };
            categoryCombo.SelectionChanged += (_, _) =>
            {
                if (categoryCombo.SelectedItem is ProfileAvatarCategoryGroup grp)
                {
                    gridView.ItemsSource = grp.Items;
                }
            };
            root.Children.Add(categoryCombo);
            gridView.ItemsSource = tab.Categories[0].Items;
        }
        else if (tab.Categories.Count == 1)
        {
            gridView.ItemsSource = tab.Categories[0].Items;
        }

        root.Children.Add(gridView);
        flyout.Content = root;
        flyout.ShowAt(Button_PickAvatar);
    }

    private static DataTemplate BuildAvatarItemTemplate()
    {
        const string xaml = """
            <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
                <Grid Width="62" Height="62" Margin="2" ToolTipService.ToolTip="{Binding Name}">
                    <Ellipse Width="58" Height="58" Stroke="#40FFFFFF" StrokeThickness="1">
                        <Ellipse.Fill>
                            <ImageBrush ImageSource="{Binding Source}" Stretch="UniformToFill" />
                        </Ellipse.Fill>
                    </Ellipse>
                </Grid>
            </DataTemplate>
            """;
        return (DataTemplate)Microsoft.UI.Xaml.Markup.XamlReader.Load(xaml);
    }

    private async void ComboBox_Font_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing) return;
        await SchedulePreviewRenderAsync(immediate: true).ConfigureAwait(true);
    }

    private async void ComboBox_BackgroundMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateSwatchStates();
        if (_isInitializing) return;
        await SchedulePreviewRenderAsync(immediate: true).ConfigureAwait(true);
    }

    private async void Toggle_UseSystemColor_Toggled(object sender, RoutedEventArgs e)
    {
        UpdateSwatchStates();
        if (_isInitializing) return;
        await SchedulePreviewRenderAsync(immediate: true).ConfigureAwait(true);
    }

    private async void AnyOption_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        await SchedulePreviewRenderAsync(immediate: true).ConfigureAwait(true);
    }

    private void Picker_Color1_ColorChanged(ColorPicker sender, ColorChangedEventArgs args)
    {
        _color1Hex = ToHex(args.NewColor);
        Swatch_Color1.Background = new SolidColorBrush(args.NewColor);
        if (!_isInitializing) _ = SchedulePreviewRenderAsync(immediate: false);
    }

    private void Picker_Color2_ColorChanged(ColorPicker sender, ColorChangedEventArgs args)
    {
        _color2Hex = ToHex(args.NewColor);
        Swatch_Color2.Background = new SolidColorBrush(args.NewColor);
        if (!_isInitializing) _ = SchedulePreviewRenderAsync(immediate: false);
    }

    private void Picker_Color3_ColorChanged(ColorPicker sender, ColorChangedEventArgs args)
    {
        _color3Hex = ToHex(args.NewColor);
        Swatch_Color3.Background = new SolidColorBrush(args.NewColor);
        if (!_isInitializing) _ = SchedulePreviewRenderAsync(immediate: false);
    }

    private void UpdateSwatchStates()
    {
        // Controls may not be initialized during InitializeComponent(), so check for null
        if (Toggle_UseSystemColor == null || ComboBox_BackgroundMode == null || Button_Color1 == null)
            return;

        bool useSystem = Toggle_UseSystemColor.IsOn;
        bool isSolid = ComboBox_BackgroundMode.SelectedIndex == 1;

        Button_Color1.IsEnabled = !useSystem;
        Button_Color2.IsEnabled = !useSystem && !isSolid;
        Button_Color3.IsEnabled = !useSystem && !isSolid;

        Button_Color2.Visibility = isSolid ? Visibility.Collapsed : Visibility.Visible;
        Button_Color3.Visibility = isSolid ? Visibility.Collapsed : Visibility.Visible;
    }

    private GachaCardOptions BuildCurrentOptions()
    {
        string? customFont = ComboBox_Font.SelectedIndex > 0
            ? ComboBox_Font.SelectedItem as string
            : null;

        var selectedProfileTab = ComboBox_ProfileSource.SelectedItem as ProfileAvatarTabDescriptor;
        bool useUidLookup = selectedProfileTab?.SourceKind == ProfileAvatarSourceKind.UidLookup;

        return new GachaCardOptions
        {
            Game = SelectedGame,
            Uid = SelectedUid,
            GachaType = SelectedBannerType,
            Language = AppConfig.Language,
            ShowUid = Toggle_ShowUid.IsOn,
            ShowProfilePicture = Toggle_ShowProfilePicture.IsOn,
            Username = string.IsNullOrWhiteSpace(TextBox_Username.Text) ? null : TextBox_Username.Text.Trim(),
            ProfileAvatarSource = _selectedAvatarSource,
            UseUidProfileLookup = useUidLookup,
            CustomFontFamily = customFont,
            BeyondMetadataSource = ComboBox_BeyondSource.SelectedIndex == 1
                ? BeyondMetadataSource.GitCode
                : BeyondMetadataSource.GitHub,
            BackgroundMode = ComboBox_BackgroundMode.SelectedIndex == 1
                ? GachaCardBackgroundMode.Solid
                : GachaCardBackgroundMode.Gradient,
            UseSystemColor = Toggle_UseSystemColor.IsOn,
            BackgroundColor1 = _color1Hex,
            BackgroundColor2 = _color2Hex,
            BackgroundColor3 = _color3Hex,
        };
    }

    private async Task SchedulePreviewRenderAsync(bool immediate)
    {
        _debounceCts?.Cancel();
        _debounceCts?.Dispose();
        var debounceCts = new CancellationTokenSource();
        _debounceCts = debounceCts;

        try
        {
            if (!immediate)
            {
                await Task.Delay(150, debounceCts.Token).ConfigureAwait(true);
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }

        _renderCts?.Cancel();
        _renderCts?.Dispose();
        var cts = new CancellationTokenSource();
        _renderCts = cts;

        long uid = SelectedUid;
        int banner = SelectedBannerType;
        if (uid <= 0 || banner <= 0)
        {
            _currentCardData = null;
            Image_Preview.Source = null;
            TextBlock_EmptyPreview.Visibility = Visibility.Visible;
            Button_Copy.IsEnabled = false;
            Button_SaveAs.IsEnabled = false;
            InfoBar_Notice.IsOpen = false;
            SetStatus("No records available", isBusy: false);
            return;
        }

        TextBlock_EmptyPreview.Visibility = Visibility.Collapsed;

        try
        {
            var options = BuildCurrentOptions();
            var progress = new Progress<string>(msg => SetStatus(msg, isBusy: true));

            SetStatus("Building card data...", isBusy: true);
            var data = await _cardService.BuildCardDataAsync(_dataProvider, options, progress, cts.Token).ConfigureAwait(true);
            _currentCardData = data;

            UpdateNoticeBanner(data);

            SetStatus("Rendering preview...", isBusy: true);
            byte[] previewPng = await _rendererService.RenderToPngBytesAsync(
                data,
                GachaCardRendererService.PreviewWidth,
                GachaCardRendererService.PreviewHeight,
                cts.Token).ConfigureAwait(true);

            var bmp = new BitmapImage();
            using (var ms = new InMemoryRandomAccessStream())
            {
                await ms.WriteAsync(previewPng.AsBuffer()).AsTask(cts.Token).ConfigureAwait(true);
                ms.Seek(0);
                await bmp.SetSourceAsync(ms).AsTask(cts.Token).ConfigureAwait(true);
            }

            Image_Preview.Source = bmp;
            bool allowExport = !data.FlagStatus.IsDisabled;
            Button_Copy.IsEnabled = allowExport;
            Button_SaveAs.IsEnabled = allowExport;
            SetStatus("Ready", isBusy: false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed generating Gacha Card preview");
            SetStatus($"Render failed: {ex.Message}", isBusy: false);
        }
    }

    private void UpdateNoticeBanner(GachaCardData data)
    {
        if (data.FlagStatus.IsDisabled)
        {
            InfoBar_Notice.Severity = InfoBarSeverity.Error;
            InfoBar_Notice.Title = "Card Generation Disabled";
            InfoBar_Notice.Message = string.IsNullOrWhiteSpace(data.FlagStatus.Reason)
                ? "This game's card generator is temporarily disabled."
                : data.FlagStatus.Reason;
            InfoBar_Notice.IsOpen = true;
            return;
        }

        if (!data.IsMetadataComplete)
        {
            InfoBar_Notice.Severity = InfoBarSeverity.Warning;
            InfoBar_Notice.Title = "Incomplete Upstream Metadata";
            InfoBar_Notice.Message = $"Metadata is pending for {data.MissingMetadataItemIds.Count} item(s) (IDs: {string.Join(", ", data.MissingMetadataItemIds.Take(5))}). Some names or artwork may use fallback placeholders.";
            InfoBar_Notice.IsOpen = true;
            return;
        }

        InfoBar_Notice.IsOpen = false;
    }

    private GachaCardResolution SelectedResolution
    {
        get
        {
            string? tag = (ComboBox_Resolution.SelectedItem as ComboBoxItem)?.Tag as string;
            return tag switch
            {
                "P1080" => GachaCardResolution.P1080,
                "P720" => GachaCardResolution.P720,
                _ => GachaCardResolution.P1440,
            };
        }
    }

    private async void Button_Copy_Click(object sender, RoutedEventArgs e)
    {
        if (_currentCardData is null) return;

        try
        {
            SetStatus("Copying to clipboard...", isBusy: true);
            await _rendererService.CopyToClipboardAsync(_currentCardData, SelectedResolution).ConfigureAwait(true);
            SetStatus("Copied to clipboard!", isBusy: false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed copying Gacha Card to clipboard");
            SetStatus($"Copy failed: {ex.Message}", isBusy: false);
        }
    }

    private async void SaveAs_Click(object sender, RoutedEventArgs e)
    {
        if (_currentCardData is null || sender is not MenuFlyoutItem item) return;

        GachaCardExportFormat format = (item.Tag as string) switch
        {
            "Jpeg" => GachaCardExportFormat.Jpeg,
            "Webp" => GachaCardExportFormat.Webp,
            _ => GachaCardExportFormat.Png,
        };

        (string filterName, string ext) = format switch
        {
            GachaCardExportFormat.Jpeg => ("JPEG Image", ".jpg"),
            GachaCardExportFormat.Webp => ("WebP Image", ".webp"),
            _ => ("PNG Image", ".png"),
        };

        string suggestedName = $"Glowworm_{_currentCardData.Game}_{_currentCardData.Uid}_{_currentCardData.BannerType}{ext}";
        string? outputPath = await FileDialogHelper.OpenSaveFileDialogAsync(
            WindowHandle,
            suggestedName,
            (filterName, ext)).ConfigureAwait(true);

        if (string.IsNullOrWhiteSpace(outputPath))
        {
            return;
        }

        try
        {
            SetStatus($"Saving {ext.TrimStart('.').ToUpperInvariant()}...", isBusy: true);
            await _rendererService.SaveToFileAsync(_currentCardData, SelectedResolution, format, outputPath).ConfigureAwait(true);
            SetStatus($"Saved to {System.IO.Path.GetFileName(outputPath)}", isBusy: false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed saving Gacha Card to {OutputPath}", outputPath);
            SetStatus($"Save failed: {ex.Message}", isBusy: false);
        }
    }

    private void SetStatus(string text, bool isBusy)
    {
        TextBlock_Status.Text = text;
        Progress_Status.IsActive = isBusy;
        Progress_Status.Visibility = isBusy ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string ToHex(Color color)
        => string.Format(CultureInfo.InvariantCulture, "#{0:X2}{1:X2}{2:X2}", color.R, color.G, color.B);

    private sealed record GameChoice(GachaCardGame Game, string Name);
}
