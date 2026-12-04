using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using Glowworm.Core;
using Glowworm.Core.Gacha;
using Glowworm.Features.Gacha.UIGF;
using Glowworm.Features.GachaCard;
using Glowworm.Features.ViewHost;
using Glowworm.Frameworks;
using Glowworm.Helpers;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Vanara.PInvoke;
using Windows.Storage;
using Windows.System;


namespace Glowworm.Features.Gacha;

public sealed partial class GachaLogPage : PageBase
{

    private readonly ILogger<GachaLogPage> _logger = AppConfig.GetLogger<GachaLogPage>();


    private GachaLogService _gachaLogService;

    private bool _gachaCardFeatureEnabled;


    public GachaLogPage()
    {
        this.InitializeComponent();
    }

    public Visibility InverseCloudGameVisibility(GameBiz gameBiz)
    {
        return gameBiz.IsCloudGame() ? Visibility.Collapsed : Visibility.Visible;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        GachaTypeText = GachaLogService.GetGachaLogText(CurrentGameBiz);
        if (CurrentGameBiz.ToGame().Value == GameBiz.hk4e)
        {
            EnableGenshinGachaItemStats = true;
            _gachaLogService = AppConfig.GetService<GenshinGachaService>();
            Image_Emoji.Source = new BitmapImage(AppConfig.EmojiPaimon);
        }
        if (CurrentGameBiz.ToGame().Value == GameBiz.hkrpg)
        {
            EnableStarRailGachaItemStats = true;
            _gachaLogService = AppConfig.GetService<StarRailGachaService>();
            Image_Emoji.Source = new BitmapImage(AppConfig.EmojiPom);
            MenuFlyoutItem_CloudGame.Visibility = Visibility.Collapsed;
        }
        if (CurrentGameBiz.ToGame().Value == GameBiz.nap)
        {
            EnableZZZGachaItemStats = true;
            IsZZZGachaStatsCardVisible = true;
            _gachaLogService = AppConfig.GetService<ZZZGachaService>();
            Image_Emoji.Source = new BitmapImage(AppConfig.EmojiBangboo);
            MenuFlyoutItem_CloudGameWeb.Visibility = Visibility.Collapsed;
            Button_Import.Visibility = Visibility.Collapsed;
        }

        if (CurrentGameBiz.IsBilibiliServer)
        {
            MenuFlyoutItem_CloudGameWeb.Visibility = Visibility.Collapsed;
        }

        if (CurrentGameBiz.IsCloudGame())
        {
            MenuFlyoutItem_WebCache1.Visibility = Visibility.Collapsed;
            MenuFlyoutItem_WebCache2.Visibility = Visibility.Collapsed;
            if (!GameRegistryHelper.IsCloudGameInstalled(CurrentGameBiz))
            {
                MenuFlyoutItem_CloudGame.Visibility = Visibility.Collapsed;
            }
        }
        else if (CurrentGameBiz.IsGlobalServer())
        {
            MenuFlyoutItem_CloudGameWeb.Visibility = Visibility.Collapsed;
        }
    }


    public bool IsZZZGachaStatsCardVisible { get; set => SetProperty(ref field, value); }


    public string GachaTypeText { get; set => SetProperty(ref field, value); }


    public ObservableCollection<long> UidList { get; set => SetProperty(ref field, value); }


    [ObservableProperty]
    public partial long? SelectUid { get; set; }
    partial void OnSelectUidChanged(long? value)
    {
        AppConfig.SetLastUidInGachaLogPage(CurrentGameBiz.Game, value ?? 0);
        UpdateGachaTypeStats(value);
        UpdateGachaCardButtonState();
    }




    protected override async void OnLoaded()
    {
        await Task.Delay(16);
        WeakReferenceMessenger.Default.Register<UpdateGachaLogMessage>(this, (s, m) =>
        {
            if (m.GameBiz == CurrentGameBiz)
            {
                User32.SetForegroundWindow((nint)this.XamlRoot.ContentIslandEnvironment.AppWindowId.Value);
                _ = UpdateGachaLogInternalAsync(m.Url);
            }
        });
        Grid_GachaStats.PointerWheelChanged += Grid_GachaStats_PointerWheelChanged;
        Initialize();
        _ = LoadGachaCardFeatureFlagsAsync();
        await UpdateWikiDataAsync();
    }


    public bool IsGachaCardButtonEnabled { get; set => SetProperty(ref field, value); }


    private async Task LoadGachaCardFeatureFlagsAsync()
    {
        try
        {
            var flags = await AppConfig.GetService<GachaCardAssetProvider>().GetFeatureFlagsAsync();
            _gachaCardFeatureEnabled = flags.GachaCardEnabled && CurrentGameBiz.ToGame().Value switch
            {
                GameBiz.hk4e => flags.GenshinEnabled,
                GameBiz.hkrpg => flags.StarRailEnabled,
                GameBiz.nap => flags.ZZZEnabled,
                _ => false,
            };
            UpdateGachaCardButtonState();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Loading Gacha Card feature flags failed.");
        }
    }


    private void UpdateGachaCardButtonState()
    {
        IsGachaCardButtonEnabled = _gachaCardFeatureEnabled && SelectUid is > 0;
    }


    private void Button_GachaCard_Click(object sender, RoutedEventArgs e)
    {
        if (SelectUid is > 0)
        {
            new GachaCardWindow(CurrentGameBiz, SelectUid.Value).Activate();
        }
    }



    protected override void OnUnloaded()
    {
        WeakReferenceMessenger.Default.UnregisterAll(this);
        Grid_GachaStats.PointerWheelChanged -= Grid_GachaStats_PointerWheelChanged;
        if (DisplayGachaTypeStatsCollection is not null)
        {
            DisplayGachaTypeStatsCollection.Clear();
            DisplayGachaTypeStatsCollection = null!;
        }
        if (GachaItemStats is not null)
        {
            GachaItemStats.Clear();
            GachaItemStats = null;
        }
        ListView_GachaBanners.SelectionChanged -= ListView_GachaBanners_SelectionChanged;
        if (GachaBanners is not null)
        {
            GachaBanners.Clear();
            GachaBanners = null!;
        }
    }



    private void Initialize()
    {
        try
        {
            InitializeGachaBanners();
            SelectUid = null;
            UidList = new(_gachaLogService.GetUids());
            var lastUid = AppConfig.GetLastUidInGachaLogPage(CurrentGameBiz.Game);
            if (UidList.Contains(lastUid))
            {
                SelectUid = lastUid;
            }
            else
            {
                SelectUid = UidList.FirstOrDefault();
            }
            if (UidList.Count == 0)
            {
                StackPanel_Emoji.Visibility = Visibility.Visible;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Initialize");
        }
    }



    private void Grid_GachaStats_PointerWheelChanged(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        var properties = e.GetCurrentPoint(Grid_GachaStats).Properties;
        if (properties.IsHorizontalMouseWheel || InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down))
        {
            var delta = properties.MouseWheelDelta;
            ScrollViewer_GachaStats.ChangeView(ScrollViewer_GachaStats.HorizontalOffset - delta, null, null);
            e.Handled = true;
        }
    }



    private async Task UpdateWikiDataAsync()
    {
        try
        {
            string lang = string.IsNullOrWhiteSpace(GachaLanguage) ? System.Globalization.CultureInfo.CurrentUICulture.Name : GachaLanguage;
            await _gachaLogService.UpdateGachaInfoAsync(CurrentGameBiz, lang);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Update wiki data {gameBiz}", CurrentGameBiz);
        }
    }




    [RelayCommand]
    private void OpenItemStatsPane()
    {
        SplitView_Content.IsPaneOpen = true;
    }




    #region Gacha Stats



    public bool EnableGenshinGachaItemStats { get; set => SetProperty(ref field, value); }

    public bool EnableStarRailGachaItemStats { get; set => SetProperty(ref field, value); }

    public bool EnableZZZGachaItemStats { get; set => SetProperty(ref field, value); }

    public List<GachaBanner> GachaBanners { get; set => SetProperty(ref field, value); }


    public ObservableCollection<GachaTypeStats> DisplayGachaTypeStatsCollection { get; set => SetProperty(ref field, value); }


    public List<GachaLogItemEx>? GachaItemStats { get; set => SetProperty(ref field, value); }


    private List<GachaTypeStats>? gachaTypeStats;


    private int errorCount = 0;


    private void InitializeGachaBanners()
    {
        GachaBanners = _gachaLogService.QueryGachaTypes.Select(x => new GachaBanner(x)).ToList();
        string? banner = AppConfig.GetDisplayGachaBanners(CurrentGameBiz.Game);
        if (!string.IsNullOrWhiteSpace(banner))
        {
            foreach (var item in banner.Split(','))
            {
                if (int.TryParse(item, out int type))
                {
                    if (GachaBanners.FirstOrDefault(x => x.Value == type) is GachaBanner gachaType)
                    {
                        ListView_GachaBanners.SelectedItems.Add(gachaType);
                    }
                }
            }
        }
        if (ListView_GachaBanners.SelectedItems.Count == 0)
        {
            foreach (var item in GachaBanners)
            {
                ListView_GachaBanners.SelectedItems.Add(item);
            }
        }
        if (CurrentGameBiz.Game is GameBiz.hkrpg && !AppConfig.GetValue(false, "SavedStarRailBannersAfterCollaborationStarting"))
        {
            if (ListView_GachaBanners.SelectedItems.Cast<GachaBanner>().FirstOrDefault(x => x.Value == 21) is null)
            {
                ListView_GachaBanners.SelectedItems.Add(GachaBanners.FirstOrDefault(x => x.Value == 21));
            }
            if (ListView_GachaBanners.SelectedItems.Cast<GachaBanner>().FirstOrDefault(x => x.Value == 22) is null)
            {
                ListView_GachaBanners.SelectedItems.Add(GachaBanners.FirstOrDefault(x => x.Value == 22));
            }
        }
        if (CurrentGameBiz.Game is GameBiz.nap && !AppConfig.GetValue(false, "SavedZZZBannersSinceVersion2"))
        {
            if (ListView_GachaBanners.SelectedItems.Cast<GachaBanner>().FirstOrDefault(x => x.Value == 102) is null)
            {
                ListView_GachaBanners.SelectedItems.Add(GachaBanners.FirstOrDefault(x => x.Value == 102));
            }
            if (ListView_GachaBanners.SelectedItems.Cast<GachaBanner>().FirstOrDefault(x => x.Value == 103) is null)
            {
                ListView_GachaBanners.SelectedItems.Add(GachaBanners.FirstOrDefault(x => x.Value == 103));
            }
        }
        ListView_GachaBanners.SelectionChanged -= ListView_GachaBanners_SelectionChanged;
        ListView_GachaBanners.SelectionChanged += ListView_GachaBanners_SelectionChanged;
    }


    private void ListView_GachaBanners_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        try
        {
            string value = string.Join(',', ListView_GachaBanners.SelectedItems.Cast<GachaBanner>().Select(x => x.Value));
            AppConfig.SetDisplayGachaBanners(CurrentGameBiz.Game, value);
            if (CurrentGameBiz.Game is GameBiz.hkrpg)
            {
                AppConfig.SetValue(true, "SavedStarRailBannersAfterCollaborationStarting");
            }
            if (CurrentGameBiz.Game is GameBiz.nap)
            {
                AppConfig.SetValue(true, "SavedZZZBannersSinceVersion2.5");
            }
            UpdateDisplayGachaTypeStats();
        }
        catch { }
    }



    private void UpdateGachaTypeStats(long? uid)
    {
        try
        {
            if (uid is null or 0)
            {
                gachaTypeStats = null;
                DisplayGachaTypeStatsCollection = [];
                GachaItemStats = null;
                StackPanel_Emoji.Visibility = Visibility.Visible;
            }
            else
            {
                (gachaTypeStats, GachaItemStats) = _gachaLogService.GetGachaTypeStats(uid.Value);
                UpdateDisplayGachaTypeStats();
                StackPanel_Emoji.Visibility = Visibility.Collapsed;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "UpdateGachaTypeStats");
        }
    }


    private void UpdateDisplayGachaTypeStats()
    {
        if (gachaTypeStats is null)
        {
            return;
        }
        DisplayGachaTypeStatsCollection ??= [];
        DisplayGachaTypeStatsCollection.Clear();
        var list = ListView_GachaBanners.SelectedItems.Cast<GachaBanner>().ToList();
        if (list.Count == 0)
        {
            // GachaBanners can be null during OnUnloaded teardown; bail out safely
            if (GachaBanners is null)
            {
                return;
            }
            list = GachaBanners;
        }
        foreach (var item in list)
        {
            if (gachaTypeStats.FirstOrDefault(x => x.GachaType == item.Value) is GachaTypeStats stats)
            {
                DisplayGachaTypeStatsCollection.Add(stats);
            }
        }
    }


    private void UpdateGachaStatsCardLayout()
    {
        try
        {
            if (ItemsControl_GachaStats != null)
            {
                int count = ItemsControl_GachaStats.Items.Count;
                if (count > 0)
                {
                    double width = (ScrollViewer_GachaStats.ActualWidth - 40 - (count - 1) * 12) / count;
                    width = Math.Clamp(width, 262, double.MaxValue);
                    for (int i = 0; i < count; i++)
                    {
                        var a = ItemsControl_GachaStats.ContainerFromIndex(i);
                        if (ItemsControl_GachaStats.ContainerFromIndex(i) is ContentPresenter presenter)
                        {
                            presenter.Width = width;
                        }
                    }
                }
            }
            if (ItemsControl_ZZZGachaStats != null)
            {
                int count = ItemsControl_ZZZGachaStats.Items.Count;
                if (count > 0)
                {
                    double width = (ScrollViewer_GachaStats.ActualWidth - 40 - (count - 1) * 12) / count;
                    width = Math.Clamp(width, 262, double.MaxValue);
                    for (int i = 0; i < count; i++)
                    {
                        if (ItemsControl_ZZZGachaStats.ContainerFromIndex(i) is ContentPresenter presenter)
                        {
                            presenter.Width = width;
                        }
                    }
                }
            }
        }
        catch { }
    }


    private void GachaStatsCard_Loaded(object sender, RoutedEventArgs e)
    {
        UpdateGachaStatsCardLayout();
    }


    private void GachaStatsCard_Unloaded(object sender, RoutedEventArgs e)
    {
        UpdateGachaStatsCardLayout();
    }



    #endregion



    #region Get Gacha



    [RelayCommand]
    private async Task UpdateGachaLogAsync(string? param = null)
    {
        try
        {
            if (param == null || param == "all")
            {
                if (CurrentGameBiz.IsCloudGame())
                {
                    if (CurrentGameBiz.ToGame().Value == GameBiz.hkrpg)
                    {
                        OpenCloudGameWindow();
                        return;
                    }
                    else if (CurrentGameBiz.ToGame().Value == GameBiz.nap)
                    {
                        await UpdateGachaLogFromCloudGameAsync(param);
                        return;
                    }
                    else if (CurrentGameBiz.ToGame().Value == GameBiz.hk4e)
                    {
                        if (GameRegistryHelper.IsCloudGameInstalled(CurrentGameBiz))
                        {
                            await UpdateGachaLogFromCloudGameAsync(param);
                            return;
                        }
                        else
                        {
                            if (!CurrentGameBiz.IsGlobalServer())
                            {
                                OpenCloudGameWindow();
                            }
                            else
                            {
                                InAppToast.MainWindow?.Warning(null, Lang.GachaLogPage_GameNotInstalled);
                            }
                            return;
                        }
                    }
                }
            }

            string? url = null;
            if (param is "cache")
            {
                if (SelectUid is null or 0)
                {
                    return;
                }
                url = _gachaLogService.GetGachaLogUrlByUid(SelectUid.Value);
                if (string.IsNullOrWhiteSpace(url))
                {
                    // ???? uid {uid} ???? URL
                    InAppToast.MainWindow?.Warning(null, string.Format(Lang.GachaLogPage_CannotFindSavedURLOfUid, SelectUid));
                    return;
                }
            }
            else
            {
                var path = AppConfig.GetGameInstallPathRemovable(CurrentGameBiz) ?? GameRegistryHelper.GetGameInstallPath(CurrentGameBiz);
                if (!Directory.Exists(path))
                {
                    // ?????
                    InAppToast.MainWindow?.Warning(null, Lang.GachaLogPage_GameNotInstalled);
                    return;
                }
                url = _gachaLogService.GetGachaLogUrlFromWebCache(CurrentGameBiz, path);
                if (string.IsNullOrWhiteSpace(url))
                {
                    // ???? URL,?????????????
                    errorCount++;
                    if (errorCount > 2 && IsGachaCacheFileExists())
                    {
                        errorCount = 0;
                        InAppToast.MainWindow?.ShowWithButton(InfoBarSeverity.Warning,
                                                                     Lang.GachaLogPage_AuthkeyTimeoutAlwaysOccurs,
                                                                     null,
                                                                     Lang.GachaLogPage_ClearURLCacheFiles,
                                                                     () => _ = DeleteGachaCacheFileAsync());
                    }
                    else
                    {
                        InAppToast.MainWindow?.Warning(Lang.GachaLogPage_CannotFindURL, Lang.GachaLogPage_PleaseOpenTheGachaRecordsPageInGameAndTryAgain);
                    }
                    return;
                }
            }
            await UpdateGachaLogInternalAsync(url, param is "all");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Update gacha log");
            InAppToast.MainWindow?.Error(ex);
        }
    }




    private async Task UpdateGachaLogInternalAsync(string url, bool all = false)
    {
        try
        {
            var uid = await _gachaLogService.GetUidFromGachaLogUrl(url);
            var cancelSource = new CancellationTokenSource();
            var button = new Button
            {
                // ??
                Content = Lang.Common_Cancel,
                HorizontalAlignment = HorizontalAlignment.Right,
            };
            var infoBar = new InfoBar
            {
                Severity = InfoBarSeverity.Informational,
                Background = Application.Current.Resources["CustomAcrylicBrush"] as Brush,
                ActionButton = button,
            };
            button.Click += (_, _) =>
            {
                cancelSource.Cancel();
                // ?????
                infoBar.Message = Lang.GachaLogPage_OperationCanceled;
                infoBar.ActionButton = null;
            };
            InAppToast.MainWindow?.Show(infoBar);
            var progress = new Progress<string>((str) => infoBar.Message = str);
            var newUid = await _gachaLogService.GetGachaLogAsync(url, all, GachaLanguage, progress, cancelSource.Token);
            infoBar.Title = $"Uid {newUid}";
            infoBar.Severity = InfoBarSeverity.Success;
            infoBar.ActionButton = null;
            if (SelectUid == uid)
            {
                UpdateGachaTypeStats(uid);
            }
            else
            {
                if (!UidList.Contains(uid))
                {
                    UidList.Add(uid);
                }
                SelectUid = uid;
            }
        }
        catch (TaskCanceledException)
        {
            _logger.LogInformation("Get gacha log canceled");
        }
        catch (miHoYoApiException ex)
        {
            _logger.LogWarning("Request mihoyo api error: {error}", ex.Message);
            // ?? -101 ? -1
            if (ex.ReturnCode is -101 or -1)
            {
                // authkey timeout
                // ?????????????????
                errorCount++;
                if (errorCount > 1 && IsGachaCacheFileExists())
                {
                    errorCount = 0;
                    InAppToast.MainWindow?.ShowWithButton(InfoBarSeverity.Warning,
                                                                 Lang.GachaLogPage_AuthkeyTimeoutAlwaysOccurs,
                                                                 null,
                                                                 Lang.GachaLogPage_ClearURLCacheFiles,
                                                                 () => _ = DeleteGachaCacheFileAsync());
                }
                else
                {
                    InAppToast.MainWindow?.Warning("Authkey Timeout", Lang.GachaLogPage_CannotFindURL);
                }
            }
            else
            {
                InAppToast.MainWindow?.Warning(null, ex.Message);
            }
        }
    }



    [RelayCommand]
    private async Task InputUrlAsync()
    {
        try
        {
            var textbox = new TextBox();
            var dialog = new ContentDialog
            {
                // ?? URL
                Title = Lang.GachaLogPage_InputURL,
                Content = textbox,
                // ??
                PrimaryButtonText = Lang.Common_Confirm,                // ??
                SecondaryButtonText = Lang.Common_Cancel,
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = this.XamlRoot,
            };
            var result = await dialog.ShowAsync();
            if (result == ContentDialogResult.Primary)
            {
                var url = textbox.Text;
                if (!string.IsNullOrWhiteSpace(url))
                {
                    await UpdateGachaLogInternalAsync(url);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Input url");
            InAppToast.MainWindow?.Error(ex);
        }
    }


    [RelayCommand]
    private async Task UpdateGachaLogFromCloudGameAsync(string? param = null)
    {
        try
        {
            string? url = null;
            if (CurrentGameBiz.ToGame().Value == GameBiz.hk4e)
            {
                string company = CurrentGameBiz.IsGlobalServer() ? "HoYoverse" : "miHoYo";
                string logPath = Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), company, "GenshinImpactCloudGame", "config", "logs", "MiHoYoSDK.log");
                string pattern = CurrentGameBiz.IsGlobalServer() ? "\"url\":\"https://gs.hoyoverse.com/" : "\"url\":\"https://webstatic.mihoyo.com/hk4e/event/e20190909gacha-v3/";
                url = GetLastMatchingUrl(logPath, pattern);
            }
            else if (CurrentGameBiz.ToGame().Value == GameBiz.nap)
            {
                string company = CurrentGameBiz.IsGlobalServer() ? "HoYoverse" : "miHoYo";
                string logPath = Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), company, "ZenlessZoneZeroCloud", "config", "logs", "MiHoYoSDK.log");
                string pattern = CurrentGameBiz.IsGlobalServer() ? "\"url\":\"https://gs.hoyoverse.com/nap/" : "\"url\":\"https://webstatic.mihoyo.com/nap/";
                url = GetLastMatchingUrl(logPath, pattern);

            }

            if (string.IsNullOrWhiteSpace(url))
            {
                InAppToast.MainWindow?.Warning(null, Lang.GachaLogPage_CannotFindURL);
                return;
            }

            await UpdateGachaLogInternalAsync(url, param == "all");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Update gacha log from cloud game");
            InAppToast.MainWindow?.Error(ex);
        }
    }

    private string? GetLastMatchingUrl(string logPath, string pattern)
    {
        if (!File.Exists(logPath))
        {
            return null;
        }

        string? matchingUrl = null;
        foreach (var line in File.ReadLines(logPath))
        {
            if (line.Contains(pattern))
            {
                matchingUrl = line;
            }
        }

        if (matchingUrl != null)
        {
            int startIndex = matchingUrl.IndexOf("\"url\":\"");
            if (startIndex >= 0)
            {
                startIndex += 7;
                int endIndex = matchingUrl.IndexOf("\"", startIndex);
                if (endIndex > startIndex)
                {
                    return matchingUrl.Substring(startIndex, endIndex - startIndex);
                }
            }
        }
        return null;
    }


    [RelayCommand]
    private void OpenCloudGameWindow()
    {
        try
        {
            new CloudGameGachaWindow { GameBiz = CurrentGameBiz }.Activate();
        }
        catch { }
    }



    #endregion



    #region Gacha Setting Panel


    public string? GachaLanguage
    {
        get;
        set
        {
            if (SetProperty(ref field, value))
            {
                AppConfig.GachaLanguage = value;
            }
        }
    } = AppConfig.GachaLanguage;



    [RelayCommand]
    private async Task CopyUrlAsync()
    {
        try
        {
            if (SelectUid is null or 0)
            {
                return;
            }
            var url = _gachaLogService.GetGachaLogUrlByUid(SelectUid.Value);
            if (!string.IsNullOrWhiteSpace(url))
            {
                ClipboardHelper.SetText(url);
                FontIcon_CopyUrl.Glyph = "\uE8FB"; // accept
                await Task.Delay(1000);
                FontIcon_CopyUrl.Glyph = "\uE8C8";  // copy
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Copy url");
        }
    }



    [RelayCommand]
    private async Task ChangeGachaItemNameAsync()
    {
        try
        {
            string lang = string.IsNullOrWhiteSpace(GachaLanguage) ? System.Globalization.CultureInfo.CurrentUICulture.Name : GachaLanguage;
            (lang, int count) = await _gachaLogService.ChangeGachaItemNameAsync(CurrentGameBiz, lang);
            InAppToast.MainWindow?.Success(null, string.Format(Lang.GachaLogPage_0GachaItemsHaveBeenChangedToLanguage1, count, lang), 5000);
            UpdateGachaTypeStats(SelectUid);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Change gacha item name");
        }
    }



    [RelayCommand]
    private async Task DeleteUidAsync()
    {
        try
        {
            var uid = SelectUid;
            if (uid is null or 0)
            {
                return;
            }
            var dialog = new ContentDialog
            {
                // Delete
                Title = Lang.Common_Delete,
                // All gacha records of UID {0} will be deleted, and you won't able to undo this operation.
                Content = string.Format(Lang.GachaLogPage_DeleteGachaRecordsWarning, uid),
                // Confirm
                PrimaryButtonText = Lang.Common_Confirm,
                // Cancel
                SecondaryButtonText = Lang.Common_Cancel,
                DefaultButton = ContentDialogButton.Secondary,
                XamlRoot = this.XamlRoot,
            };
            var result = await dialog.ShowAsync();
            if (result == ContentDialogResult.Primary)
            {
                var count = _gachaLogService.DeleteUid(uid.Value);
                // Deleted {0} gacha record(s) of UID {1}.
                InAppToast.MainWindow?.Success(null, string.Format(Lang.GachaLogPage_DeletedGachaRecordsOfUid, count, uid));
                Initialize();
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Delete uid");
            InAppToast.MainWindow?.Error(ex);
        }
    }



    [RelayCommand]
    private async Task DeleteUidByTimeAsync()
    {
        try
        {
            var dialog = new DeleteGachaLogDialog
            {
                CurrentGameBiz = this.CurrentGameBiz,
                DefaultUid = this.SelectUid,
                XamlRoot = this.XamlRoot,
            };
            var result = await dialog.ShowAsync();
            if (dialog.Deleted)
            {
                UpdateGachaTypeStats(dialog.SelectUid);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Delete uid");
        }
    }



    [RelayCommand]
    private async Task DeleteGachaCacheFileAsync()
    {
        try
        {
            var installPath = AppConfig.GetGameInstallPathRemovable(CurrentGameBiz) ?? GameRegistryHelper.GetGameInstallPath(CurrentGameBiz);
            if (Directory.Exists(installPath))
            {
                var webCachesDir = GachaLogClient.GetWebCachesDirectory(CurrentGameBiz, installPath);
                if (Directory.Exists(webCachesDir))
                {
                    var folder = await StorageFolder.GetFolderFromPathAsync(webCachesDir);
                    if (folder != null)
                    {
                        var option = new FolderLauncherOptions();
                        option.ItemsToSelect.Add(folder);
                        await Launcher.LaunchFolderAsync(await folder.GetParentAsync(), option);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Delete gacha cache file");
        }
    }



    private bool IsGachaCacheFileExists()
    {
        try
        {
            var installPath = AppConfig.GetGameInstallPathRemovable(CurrentGameBiz) ?? GameRegistryHelper.GetGameInstallPath(CurrentGameBiz);
            if (Directory.Exists(installPath))
            {
                var path = GachaLogClient.GetGachaCacheFilePath(CurrentGameBiz, installPath);
                return File.Exists(path);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Check gacha cache file exists");
        }
        return false;
    }



    #endregion



    #region Import & Export



    [RelayCommand]
    private async Task ExportGachaLogAsync(string format)
    {
        try
        {
            if (SelectUid is null or 0)
            {
                return;
            }
            long uid = SelectUid.Value;
            var ext = "json";
            var suggestName = $"Glowworm_Export_{CurrentGameBiz.Game}_{uid}_{DateTime.Now:yyyyMMddHHmmss}.{ext}";
            var file = await FileDialogHelper.OpenSaveFileDialogAsync(this.XamlRoot, suggestName, (ext, $".{ext}"));
            if (file is not null)
            {
                await _gachaLogService.ExportGachaLogAsync(uid, file, format);
                var storageFile = await StorageFile.GetFileFromPathAsync(file);
                var options = new FolderLauncherOptions();
                options.ItemsToSelect.Add(storageFile);
                await Launcher.LaunchFolderAsync(await storageFile.GetParentAsync(), options);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Export gacha log");
            InAppToast.MainWindow?.Error(ex);
        }
    }




    [RelayCommand]
    private async Task ImportGachaLogAsync()
    {
        try
        {
            var file = await FileDialogHelper.PickSingleFileAsync(this.XamlRoot, ("Json", ".json"));
            if (File.Exists(file))
            {
                var uid = _gachaLogService.ImportGachaLog(file);
                if (uid == SelectUid)
                {
                    UpdateGachaTypeStats(uid);
                }
                else if (UidList.Contains(uid))
                {
                    SelectUid = uid;
                }
                else
                {
                    UidList.Add(uid);
                    SelectUid = uid;
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Import gacha log");
            InAppToast.MainWindow?.Error(ex);
        }
    }



    [RelayCommand]
    private void OpenUIGF4Window()
    {
        new UIGF4GachaWindow().Activate();
    }







    #endregion


}




