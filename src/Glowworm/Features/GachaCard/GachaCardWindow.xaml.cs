using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Glowworm.Core;
using Glowworm.Core.Gacha.Genshin;
using Glowworm.Frameworks;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Glowworm.Features.GachaCard;

[INotifyPropertyChanged]
public sealed partial class GachaCardWindow : WindowEx
{
    private readonly GameBiz _gameBiz;
    private readonly long _uid;
    private readonly bool _isBeyond;
    private readonly IGachaDataProvider _dataProvider = AppConfig.GetService<IGachaDataProvider>();
    private readonly GachaCardAssetProvider _assetProvider = AppConfig.GetService<GachaCardAssetProvider>();
    private readonly Microsoft.Extensions.Logging.ILogger<GachaCardWindow> _logger = AppConfig.GetLogger<GachaCardWindow>();
    private readonly CancellationTokenSource _windowCancellation = new();
    private IReadOnlyList<GachaCardPull> _allPulls = Array.Empty<GachaCardPull>();

    public GachaCardWindow(GameBiz gameBiz, long uid, bool isBeyond = false)
    {
        _gameBiz = gameBiz;
        _uid = uid;
        _isBeyond = isBeyond;
        InitializeComponent();

        Title = "Gacha Card";
        AppWindow.TitleBar.ExtendsContentIntoTitleBar = true;
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsResizable = true;
            presenter.IsMaximizable = true;
        }
        CenterInScreen(1360, 800);
        RootGrid.RequestedTheme = ShouldAppsUseDarkMode() ? ElementTheme.Dark : ElementTheme.Light;
        SystemBackdrop = new DesktopAcrylicBackdrop();
        AdaptTitleBarButtonColorToActuallTheme();
        SetIcon();
        Closed += GachaCardWindow_Closed;
    }

    public ObservableCollection<GachaCardPull> FeaturedPulls { get; } = [];

    public string GameName => _isBeyond ? "Miliastra Wonderland" : _gameBiz.ToGame().ToGameName();

    public string PullSelectionLabel => _gameBiz.ToGame() == GameBiz.nap
        ? "Choose an S-rank pull"
        : "Choose a five-star pull";

    public string FeaturedPullLabel => _gameBiz.ToGame() == GameBiz.nap
        ? "FEATURED S-RANK PULL"
        : "FEATURED FIVE-STAR PULL";

    public string UidText => $"UID  {_uid}";

    public string StatusText { get; set => SetProperty(ref field, value); } = "Loading gacha records...";

    public ImageSource? SelectedImage { get; set => SetProperty(ref field, value); }

    public string SelectedPullName { get; set => SetProperty(ref field, value); } = "Select a pull";

    public string SelectedPullStars { get; set => SetProperty(ref field, value); }

    public string SelectedPullPity { get; set => SetProperty(ref field, value); }

    public string SelectedPullTime { get; set => SetProperty(ref field, value); }

    public GachaCardPull? SelectedPull
    {
        get;
        set
        {
            if (SetProperty(ref field, value))
            {
                UpdateSelectedPullAsync(value);
            }
        }
    }

    private async void RootGrid_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            var flags = await _assetProvider.GetFeatureFlagsAsync(_windowCancellation.Token);
            bool gameEnabled = _isBeyond
                ? flags.MiliastraEnabled
                : _gameBiz.ToGame().Value switch
                {
                    GameBiz.hk4e => flags.GenshinEnabled,
                    GameBiz.hkrpg => flags.StarRailEnabled,
                    GameBiz.nap => flags.ZZZEnabled,
                    _ => false,
                };
            if (!flags.GachaCardEnabled || !gameEnabled)
            {
                StatusText = GetDisabledReason(flags, _gameBiz, _isBeyond);
                return;
            }

            _allPulls = await Task.Run(
                () => _dataProvider.GetItemsAsync(_gameBiz, _uid, _isBeyond, _windowCancellation.Token),
                _windowCancellation.Token);
            int featuredRank = _gameBiz.ToGame() == GameBiz.nap && !_isBeyond ? 4 : 5;
            var featuredPulls = _allPulls.Where(pull => pull.RankType == featuredRank).ToList();
            foreach (var pull in featuredPulls)
            {
                FeaturedPulls.Add(pull);
            }

            if (FeaturedPulls.Count == 0)
            {
                StatusText = _allPulls.Count == 0
                    ? Glowworm.Language.Lang.GachaLogPage_NoGachaRecords
                    : "No featured-rank pulls found for this UID.";
                return;
            }

            StatusText = string.Empty;
            SelectedPull = FeaturedPulls[0];
        }
        catch (OperationCanceledException) when (_windowCancellation.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            StatusText = ex.Message;
            _logger.LogError(ex, "Loading Gacha Card data for UID {Uid} failed.", _uid);
        }
    }

    private async void UpdateSelectedPullAsync(GachaCardPull? pull)
    {
        SelectedImage = null;
        SelectedPullName = pull?.Name ?? "Select a pull";
        SelectedPullStars = pull is null
            ? string.Empty
            : _gameBiz.ToGame() == GameBiz.nap && !_isBeyond
                ? "S-RANK"
                : new string('★', Math.Clamp(pull.RankType, 1, 5));
        SelectedPullPity = string.Empty;
        SelectedPullTime = pull?.Time.ToString("yyyy-MM-dd HH:mm") ?? string.Empty;
        if (pull is null)
        {
            return;
        }

        try
        {
            SelectedPullPity = _isBeyond ? string.Empty : $"Pity: {GetPity(pull)}";
            var cardItem = await _assetProvider.ResolveItemAsync(
                _gameBiz,
                pull,
                _isBeyond,
                _windowCancellation.Token);
            if (SelectedPull != pull)
            {
                return;
            }
            var imageUrl = cardItem?.SplashUrl ?? cardItem?.IconUrl;
            if (imageUrl is null)
            {
                StatusText = "Artwork metadata is not available for this item yet.";
                return;
            }

            var image = new BitmapImage();
            image.ImageFailed += (_, _) =>
            {
                if (SelectedPull == pull)
                {
                    StatusText = "Unable to load artwork.";
                }
            };
            image.UriSource = new Uri(imageUrl);
            SelectedImage = image;
            StatusText = string.Empty;
        }
        catch (OperationCanceledException) when (_windowCancellation.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            StatusText = "Unable to load artwork.";
            _logger.LogError(ex, "Loading Gacha Card artwork for item {ItemId} failed.", pull.ItemId);
        }
    }

    private int GetPity(GachaCardPull pull)
    {
        var bannerPulls = _allPulls
            .Where(item => IsSamePityTrack(item.GachaType, pull.GachaType))
            .OrderBy(item => item.Id)
            .ToList();
        int index = bannerPulls.FindIndex(item => item.Id == pull.Id);
        if (index < 0)
        {
            return 0;
        }
        int featuredRank = _gameBiz.ToGame() == GameBiz.nap && !_isBeyond ? 4 : 5;
        int previousFiveStar = bannerPulls.Take(index).ToList().FindLastIndex(item => item.RankType == featuredRank);
        return index - previousFiveStar;
    }

    private bool IsSamePityTrack(int firstGachaType, int secondGachaType)
    {
        if (!_isBeyond && _gameBiz.ToGame() == GameBiz.hk4e)
        {
            bool firstIsCharacterEvent = firstGachaType is GenshinGachaType.CharacterEventWish or GenshinGachaType.CharacterEventWish_2;
            bool secondIsCharacterEvent = secondGachaType is GenshinGachaType.CharacterEventWish or GenshinGachaType.CharacterEventWish_2;
            return firstIsCharacterEvent && secondIsCharacterEvent || firstGachaType == secondGachaType;
        }
        return firstGachaType == secondGachaType;
    }

    private static string GetDisabledReason(GachaCardFeatureFlags flags, GameBiz gameBiz, bool isBeyond)
    {
        if (!flags.GachaCardEnabled)
        {
            return "Gacha Card is currently disabled.";
        }
        return isBeyond
            ? flags.MiliastraDisabledReason ?? "Gacha Card is currently disabled for this game."
            : gameBiz.ToGame().Value switch
            {
                GameBiz.hk4e => flags.GenshinDisabledReason ?? "Gacha Card is currently disabled for this game.",
                GameBiz.hkrpg => flags.StarRailDisabledReason ?? "Gacha Card is currently disabled for this game.",
                GameBiz.nap => flags.ZZZDisabledReason ?? "Gacha Card is currently disabled for this game.",
                _ => "Gacha Card is currently disabled for this game.",
            };
    }

    private void GachaCardWindow_Closed(object sender, WindowEventArgs args)
    {
        Closed -= GachaCardWindow_Closed;
        _windowCancellation.Cancel();
        _windowCancellation.Dispose();
        _allPulls = Array.Empty<GachaCardPull>();
        FeaturedPulls.Clear();
        Bindings.StopTracking();
        RemoveSubclass();
    }
}
